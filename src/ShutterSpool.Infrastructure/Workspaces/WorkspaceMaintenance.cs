using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;
using ShutterSpool.Application.Workspaces;
using ShutterSpool.Infrastructure.Composition;
using ShutterSpool.Infrastructure.Persistence;
using ShutterSpool.Infrastructure.Security;
using System.Text.Json;

namespace ShutterSpool.Infrastructure.Workspaces;

internal sealed partial class WorkspaceMaintenance(IConfiguration configuration)
{
    private string ControlMigration => WorkspaceManifest.ValidateMigrationConnection(
        configuration.GetConnectionString("shutterspool-control-migration"), WorkspaceControlDbContext.RuntimeConnection(configuration));

    internal async Task RunAsync(string[] args, CancellationToken token)
    {
        // Serialize aggregate allocation decisions and resumable provisioning across operator processes.
        await using var serial = new NpgsqlConnection(ControlMigration);
        await serial.OpenAsync(token);
        await using var transaction = await serial.BeginTransactionAsync(token);
        await using (var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock(721034250721)", serial, transaction))
            await command.ExecuteNonQueryAsync(token);
        await using WorkspaceControlDbContext control = WorkspaceControlDbContext.Create(ControlMigration);
        if (args is ["--workspace-control-init"])
        {
            await InitializeControlAsync(control, token);
            return;
        }
        using var writers = new WorkspaceWriterLease();
        WorkspaceDefinition[] ready = await ListReadyAsync(token);
        foreach (WorkspaceDefinition workspace in ready) writers.Acquire(workspace);
        Task commandTask = args switch
        {
            ["--workspace-provision", var name] => ProvisionAsync(control, name, upgradeExisting: false, token),
            ["--workspace-provision", var name, "--upgrade-existing"] => ProvisionAsync(control, name, upgradeExisting: true, token),
            ["--workspace-upgrade"] => UpgradeAsync(ready, token),
            ["--workspace-reconcile-checkpoints"] => WorkspaceCheckpointReconciliation.RunAsync(configuration, control, ready, token),
            [var action, var name, var id, var storage, var database, var root]
                when action is "--workspace-retire" or "--workspace-retire-check"
                    && Guid.TryParseExact(id, "D", out Guid workspaceId) && workspaceId != Guid.Empty =>
                new WorkspaceRetirement(name, workspaceId, storage, database, root, CheckOnly: action == "--workspace-retire-check")
                    .RunAsync(configuration, control, writers, token),
            ["--workspace-terms", var name, var id, var version] when Guid.TryParse(id, out Guid workspaceId) =>
                PublishTermsAsync(SelectWorkspace(ready, name, workspaceId), version, token),
            ["--workspace-retention-defaults", var name, var id, var high, var target, var hours]
                when Guid.TryParse(id, out Guid workspaceId) && long.TryParse(high, out long highBytes)
                    && long.TryParse(target, out long targetBytes) && int.TryParse(hours, out int trashHours) =>
                ConfigureEmptyRetentionAsync(SelectWorkspace(ready, name, workspaceId), highBytes, targetBytes, trashHours, token),
            ["--workspace-allocation", var name, var expectedText, var nextText]
                when long.TryParse(expectedText, out long expected) && long.TryParse(nextText, out long next) && next >= 10 =>
                ChangeAllocationAsync(control, name, expected, next, token),
            _ => throw new ArgumentException("Invalid workspace maintenance command or targets. See the operator maintenance guide."),
        };
        await commandTask;
    }

    private async Task<WorkspaceDefinition[]> ListReadyAsync(CancellationToken token)
    {
        await using var control = WorkspaceControlDbContext.Create(WorkspaceControlDbContext.RuntimeConnection(configuration));
        return await EfWorkspaceRegistry.ReadReadyAsync(control, configuration, token);
    }

    private async Task InitializeControlAsync(WorkspaceControlDbContext control, CancellationToken token)
    {
        string[] applied = [.. await control.Database.GetAppliedMigrationsAsync(token)];
        if (!applied.SequenceEqual(control.Database.GetMigrations().Take(applied.Length), StringComparer.Ordinal))
            throw new WorkspaceOperator.RefusedException("The existing control schema is incompatible; select a fresh control database without changing existing state.");
        if (applied.Length == 0 && await HasObjectsAsync(control, token))
            throw new WorkspaceOperator.RefusedException("Control initialization requires an empty database. Existing state is preserved.");
        await control.Database.MigrateAsync(token);
        string role = new NpgsqlConnectionStringBuilder(WorkspaceControlDbContext.RuntimeConnection(configuration)).Username!;
        string privileges = $"REVOKE CREATE ON SCHEMA public FROM PUBLIC; REVOKE ALL ON ALL TABLES IN SCHEMA public FROM PUBLIC; GRANT USAGE ON SCHEMA public TO {Quote(role)}; GRANT SELECT ON ALL TABLES IN SCHEMA public TO {Quote(role)}; GRANT INSERT ON ingress_routes TO {Quote(role)}";
        await control.Database.ExecuteSqlRawAsync(privileges, token);
    }

    private async Task ProvisionAsync(WorkspaceControlDbContext control, string name, bool upgradeExisting, CancellationToken token)
    {
        name = WorkspaceManifest.CanonicalName(configuration, name);
        WorkspaceManifest manifest = WorkspaceManifest.Read(configuration, name);
        if (manifest.OwnerSubject == "")
            throw new WorkspaceOperator.RefusedException("Use the operations dashboard to assign the initial Owner.");
        string migration = manifest.MigrationConnection;
        WorkspaceRecord record = await ClaimWorkspaceAsync(control, name, manifest, migration, token);
        if (record.Ready)
        {
            if (upgradeExisting) await UpgradeWorkspaceAsync(record.Definition, manifest, token);
            await ValidateProvisionedTargetsAsync(record.Definition, manifest.ConnectionString, token);
            return;
        }

        await BootstrapTenantAsync(record, name, manifest, migration, token);
        await PublishWorkspaceAsync(control, record, manifest.ConnectionString, token);
    }

    private async Task<WorkspaceRecord> ClaimWorkspaceAsync(WorkspaceControlDbContext control, string name,
        WorkspaceManifest manifest, string migration, CancellationToken token)
    {
        WorkspaceRecord? record = await control.Workspaces.SingleOrDefaultAsync(item => item.Name == name, token);
        if (record is not null)
        {
            if (!manifest.MatchesProof(record.Provisioning))
                throw new WorkspaceOperator.RefusedException("The named workspace conflicts with its recorded targets, allocation or initial Owner. Existing state is preserved.");
            return record;
        }

        if (!Directory.Exists(manifest.StorageRoot) || Directory.EnumerateFileSystemEntries(manifest.StorageRoot).Any())
            throw new WorkspaceOperator.RefusedException("Provisioning requires an existing empty allocated storage root.");
        await using var empty = CreateDatabase(migration);
        if (await HasObjectsAsync(empty, token)) throw new WorkspaceOperator.RefusedException("Provisioning requires an empty tenant database.");
        int count = await control.Workspaces.CountAsync(token);
        long allocated = await control.Workspaces.SumAsync(item => item.AllocatedBytes, token);
        if (count >= EfWorkspaceRegistry.MaximumWorkspaces || checked(allocated + manifest.AllocatedBytes)
            > configuration.GetValue<long>("ShutterSpool:Workspaces:UsableCapacityBytes"))
            throw new WorkspaceOperator.RefusedException("The workspace count or total allocation exceeds the deployment budget.");
        record = new WorkspaceRecord
        {
            Id = Guid.NewGuid(), Name = name, StorageIdentity = Guid.NewGuid().ToString("N"), OperationId = Guid.NewGuid(),
            StorageRoot = manifest.StorageRoot, AllocatedBytes = manifest.AllocatedBytes,
            RuntimeTarget = WorkspaceManifest.Target(manifest.ConnectionString), Provisioning = manifest.Proof,
        };
        control.Workspaces.Add(record);
        await control.SaveChangesAsync(token);
        return record;
    }

    private async Task BootstrapTenantAsync(WorkspaceRecord record, string name, WorkspaceManifest manifest, string migration,
        CancellationToken token)
    {
        await using ShutterSpoolDbContext database = CreateDatabase(migration);
        var initializer = new DatabaseInitializer(database);
        await initializer.InitializeAsync(record.StorageRoot, cancellationToken: token);
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        WorkspaceIdentityEntity? identity = await database.WorkspaceIdentities.SingleOrDefaultAsync(token);
        if (identity is null)
        {
            identity = new WorkspaceIdentityEntity { Id = record.Id, StorageIdentity = record.StorageIdentity, OperationId = record.OperationId };
            database.WorkspaceIdentities.Add(identity);
        }
        if (identity.Id != record.Id || identity.StorageIdentity != record.StorageIdentity || identity.OperationId != record.OperationId)
            throw new WorkspaceOperator.RefusedException("The tenant database belongs to another workspace or provisioning operation.");
        if (!identity.BootstrapComplete)
        {
            await new EfAccessGrantStore(database).PrepareInitialOwnerAsync(record.OperationId, manifest.OwnerIssuer, manifest.OwnerSubject,
                configuration[$"ShutterSpool:Workspaces:Definitions:{name}:SetupOperatorIdentity"], token);
            SpoolQuotaSettingsEntity quota = await database.SpoolQuotaSettings.SingleAsync(item => item.Id == 1, token);
            quota.IsActive = true;
            quota.QuotaBytes = record.AllocatedBytes;
            quota.HighWatermarkBytes = Math.Max(1, record.AllocatedBytes * 9 / 10);
            quota.RecoveryTargetBytes = record.AllocatedBytes * 8 / 10;
            quota.StorageMarkerAdoptionAuthorized = true;
            if (manifest.RequireInvitationTerms)
            {
                var terms = new WorkspaceInvitationTermsEntity { WorkspaceId = record.Id };
                terms.Publish(manifest.InvitationTermsText);
                database.Add(terms);
            }
            identity.BootstrapComplete = true;
            await database.SaveChangesAsync(token);
        }
        await transaction.CommitAsync(token);
        var protector = SecretProtector.ForWorkspace(configuration, name);
        await initializer.ValidateSecretKeyAsync(protector, enroll: true, token);
        await GrantRuntimeAsync(database, manifest.ConnectionString, token);
    }

    private async Task PublishWorkspaceAsync(WorkspaceControlDbContext control, WorkspaceRecord record, string runtimeConnection,
        CancellationToken token)
    {
        WorkspaceDefinition definition = record.Definition;
        string markerPath = Path.Combine(definition.StorageRoot, WorkspaceRuntime.Marker);
        if (!File.Exists(markerPath))
        {
            await using var marker = new FileStream(markerPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await JsonSerializer.SerializeAsync(marker, new WorkspaceRuntime.StorageMarker(record.Id, record.StorageIdentity, record.OperationId), cancellationToken: token);
            marker.Flush(flushToDisk: true);
        }
        await ValidateProvisionedTargetsAsync(definition, runtimeConnection, token);
        WorkspaceDefinition[] established = await ListReadyAsync(token);
        await WorkspaceInventoryValidator.ValidateAsync(configuration, [.. established, definition], token);
        record.Ready = true;
        await control.SaveChangesAsync(token);
    }

    private static async Task ValidateProvisionedTargetsAsync(WorkspaceDefinition definition, string runtimeConnection,
        CancellationToken token)
    {
        WorkspaceRuntime.ValidateRoot(definition);
        await using var runtime = CreateDatabase(runtimeConnection);
        await WorkspaceRuntime.ValidateDatabaseAsync(runtime, definition, token);
    }

    private async Task UpgradeAsync(WorkspaceDefinition[] ready, CancellationToken token)
    {
        foreach (WorkspaceDefinition workspace in ready)
            await UpgradeWorkspaceAsync(workspace, WorkspaceManifest.Read(configuration, workspace.Name), token);
    }

    private static async Task UpgradeWorkspaceAsync(WorkspaceDefinition workspace, WorkspaceManifest manifest, CancellationToken token)
    {
        await using var database = CreateDatabase(manifest.MigrationConnection);
        string[] applied = [.. await database.Database.GetAppliedMigrationsAsync(token)];
        if (applied.Length == 0 || !applied.SequenceEqual(database.Database.GetMigrations().Take(applied.Length), StringComparer.Ordinal))
            throw new WorkspaceOperator.RefusedException("A provisioned tenant database has an unsupported migration history.");
        await WorkspaceRuntime.ValidateTenantIdentityAsync(database, workspace, token);
        await database.Database.MigrateAsync(token);
        await GrantRuntimeAsync(database, manifest.ConnectionString, token);
    }

    private static Task GrantRuntimeAsync(ShutterSpoolDbContext database, string connection, CancellationToken token)
    {
        string role = new NpgsqlConnectionStringBuilder(connection).Username!;
        string privileges = $"REVOKE CREATE ON SCHEMA public FROM PUBLIC; GRANT USAGE ON SCHEMA public TO {Quote(role)}; GRANT SELECT,INSERT,UPDATE,DELETE ON ALL TABLES IN SCHEMA public TO {Quote(role)}; GRANT USAGE,SELECT ON ALL SEQUENCES IN SCHEMA public TO {Quote(role)}; REVOKE INSERT,UPDATE,DELETE ON workspace_identity,workspace_invitation_terms,\"__EFMigrationsHistory\",deployment_key_checks FROM {Quote(role)}";
        return database.Database.ExecuteSqlRawAsync(privileges, token);
    }

    private async Task ChangeAllocationAsync(WorkspaceControlDbContext control,
        string name, long expected, long next, CancellationToken token)
    {
        name = WorkspaceManifest.CanonicalName(configuration, name);
        WorkspaceRecord record = await control.Workspaces.SingleAsync(item => item.Name == name && item.Ready, token);
        WorkspaceManifest manifest = WorkspaceManifest.Read(configuration, name).WithRecordedOwner(record.Provisioning);
        if (manifest.AllocatedBytes != next) throw new WorkspaceOperator.RefusedException("Set the canonical manifest allocation to the new qualified allocation before applying it.");
        if (record.AllocatedBytes == next) return;
        if (record.AllocatedBytes != expected) throw new WorkspaceOperator.RefusedException("The assigned allocation changed; reread operator inventory.");
        if (checked(await control.Workspaces.Where(item => item.Id != record.Id).SumAsync(item => item.AllocatedBytes, token) + next)
            > configuration.GetValue<long>("ShutterSpool:Workspaces:UsableCapacityBytes"))
            throw new WorkspaceOperator.RefusedException("The new allocation exceeds usable deployment storage.");
        WorkspaceDefinition current = record.Definition;
        var context = new WorkspaceContext(); context.Bind(current);
        IConfiguration scoped = WorkspaceRuntime.Configure(configuration, context);
        await using var database = CreateDatabase(manifest.ConnectionString);
        await WorkspaceRuntime.ValidateDatabaseAsync(database, current, token);
        var quota = new EfSpoolQuotaStore(database, new Spool.FileSystemSpoolAccounting(scoped, TimeProvider.System), TimeProvider.System, context);
        var snapshot = await quota.GetSnapshotAsync(token);
        if (!snapshot.IsKnown || checked(snapshot.UsedBytes + snapshot.ReservedBytes) > next || snapshot.Settings.QuotaBytes > next)
            throw new WorkspaceOperator.RefusedException("The new allocation cannot exclude retained bytes, reservations or the saved workspace quota.");
        if (!(manifest with { AllocatedBytes = expected }).MatchesProof(record.Provisioning))
            throw new WorkspaceOperator.RefusedException("Allocation maintenance cannot change workspace targets or initial Owner.");
        record.AllocatedBytes = next;
        record.Provisioning = manifest.Proof;
        await control.SaveChangesAsync(token);
    }

    private static async Task<bool> HasObjectsAsync(DbContext database, CancellationToken token) => await database.Database.SqlQuery<int>($"""
        SELECT 1 AS "Value" FROM pg_class r JOIN pg_namespace n ON n.oid=r.relnamespace
        WHERE left(n.nspname,3)<>'pg_' AND n.nspname<>'information_schema' AND r.relkind IN ('r','p','v','m','S','f')
        AND NOT(n.nspname='public' AND r.relname='__EFMigrationsHistory')
        """).AnyAsync(token);
    private static ShutterSpoolDbContext CreateDatabase(string connection) => new(new DbContextOptionsBuilder<ShutterSpoolDbContext>().UseNpgsql(connection).Options);
    private static string Quote(string identifier) => '"' + identifier.Replace("\"", "\"\"") + '"';
}
