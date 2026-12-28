using ShutterSpool.Infrastructure.Composition;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ShutterSpool.Application.Workspaces;
using ShutterSpool.Infrastructure.Persistence;
using ShutterSpool.Infrastructure.Preview;
using ShutterSpool.Application.Retention;
using System.Text.Json;

namespace ShutterSpool.Infrastructure.Workspaces;

internal static class WorkspaceRuntime
{
    internal const string Marker = ".shutterspool-workspace.json";
    internal sealed record StorageMarker(Guid WorkspaceId, string StorageIdentity, Guid ProvisionOperation);

    internal static IConfiguration Configure(IConfiguration deployment, WorkspaceContext context)
    {
        WorkspaceDefinition workspace = context.Required;
        string connection = deployment.GetConnectionString($"Workspaces:{workspace.Name}:Runtime")
            ?? throw new WorkspaceOperator.RefusedException("The workspace runtime secret reference is unavailable.");
        var parsed = new NpgsqlConnectionStringBuilder(connection)
        {
            MinPoolSize = 0, MaxPoolSize = 8, Timeout = 3, CommandTimeout = 30,
            ApplicationName = "ShutterSpool workspace", IncludeErrorDetail = false,
        };
        return new ConfigurationBuilder().AddConfiguration(deployment).AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:shutterspool"] = parsed.ConnectionString,
            ["ShutterSpool:Spool:RootPath"] = workspace.StorageRoot,
            ["ShutterSpool:Preview:CacheRootPath"] = Path.Combine(workspace.StorageRoot, "previews"),
            ["ShutterSpool:Workspaces:AllocationBytes"] = workspace.AllocatedBytes.ToString(System.Globalization.CultureInfo.InvariantCulture),
        }).Build();
    }

    internal static StorageMarker ValidateRoot(WorkspaceDefinition workspace)
    {
        string root = Path.GetFullPath(workspace.StorageRoot);
        if (workspace.AllocatedBytes <= 0 || !Path.IsPathFullyQualified(workspace.StorageRoot) || !Directory.Exists(root))
            throw new WorkspaceOperator.RefusedException("The assigned workspace storage is unavailable.");
        for (DirectoryInfo? directory = new(root); directory is not null; directory = directory.Parent)
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new WorkspaceOperator.RefusedException("The workspace storage root contains a symbolic link or reparse point.");
        string path = Path.Combine(root, Marker);
        if (!File.Exists(path) || new FileInfo(path).Length > 4096 || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new WorkspaceOperator.RefusedException("The workspace storage marker is unavailable.");
        StorageMarker marker = JsonSerializer.Deserialize<StorageMarker>(File.ReadAllText(path))
            ?? throw new WorkspaceOperator.RefusedException("The workspace storage marker is invalid.");
        if (marker.WorkspaceId != workspace.Id || marker.StorageIdentity != workspace.StorageIdentity)
            throw new WorkspaceOperator.RefusedException("The workspace storage identity does not match its registry entry.");
        return marker;
    }

    private static async Task ValidateIdentityAsync(ShutterSpoolDbContext database, WorkspaceDefinition workspace, CancellationToken token)
    {
        string[] applied = [.. await database.Database.GetAppliedMigrationsAsync(token)];
        if (!database.Database.GetMigrations().SequenceEqual(applied, StringComparer.Ordinal))
            throw new WorkspaceOperator.RefusedException("The workspace schema is incompatible; run explicit stopped-writer maintenance.");
        await ValidateTenantIdentityAsync(database, workspace, token);
    }

    internal static async Task ValidateTenantIdentityAsync(ShutterSpoolDbContext database, WorkspaceDefinition workspace, CancellationToken token)
    {
        WorkspaceIdentityEntity? identity = await database.WorkspaceIdentities.AsNoTracking().SingleOrDefaultAsync(token);
        StorageMarker marker = ValidateRoot(workspace);
        if (identity is null || identity.Id != workspace.Id || identity.StorageIdentity != workspace.StorageIdentity
            || identity.OperationId != marker.ProvisionOperation || !identity.BootstrapComplete)
            throw new WorkspaceOperator.RefusedException("The tenant database identity does not match its selected storage.");
    }

    internal static async Task ValidateDatabaseAsync(ShutterSpoolDbContext database, WorkspaceDefinition? workspace = null, CancellationToken token = default)
    {
        if (workspace is not null) await ValidateIdentityAsync(database, workspace, token);
        else if (!database.Database.GetMigrations().SequenceEqual(await database.Database.GetAppliedMigrationsAsync(token), StringComparer.Ordinal))
            throw new WorkspaceOperator.RefusedException("The workspace schema is incompatible; run explicit stopped-writer maintenance.");
        bool privileged = await database.Database.SqlQuery<bool>($"""
            SELECT (rolsuper OR rolcreatedb OR rolcreaterole OR rolreplication OR rolbypassrls
                OR EXISTS (SELECT 1 FROM pg_auth_members WHERE member=pg_roles.oid)) AS "Value"
            FROM pg_roles WHERE rolname=current_user
            """).SingleAsync(token);
        if (privileged) throw new WorkspaceOperator.RefusedException("Workspace runtime credentials must be restricted and cannot inherit other roles.");
        bool schemaOwner = await database.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM pg_namespace WHERE nspname='public'
                AND pg_get_userbyid(nspowner)=current_user) AS "Value"
            """).SingleAsync(token);
        if (schemaOwner) throw new WorkspaceOperator.RefusedException("Workspace runtime credentials cannot own the application schema.");
        bool databaseOwner = await database.Database.SqlQuery<bool>($"SELECT pg_get_userbyid(datdba)=current_user AS \"Value\" FROM pg_database WHERE datname=current_database()").SingleAsync(token);
        if (databaseOwner) throw new WorkspaceOperator.RefusedException("Workspace runtime credentials cannot own the application database.");
        bool canCreate = await database.Database.SqlQuery<bool>($"SELECT has_schema_privilege(current_user,'public','CREATE') AS \"Value\"").SingleAsync(token);
        if (canCreate) throw new WorkspaceOperator.RefusedException("Workspace runtime credentials cannot create schema objects.");
        bool canRewriteIdentity = await database.Database.SqlQuery<bool>($"""
            SELECT has_table_privilege(current_user,'workspace_identity','INSERT,UPDATE,DELETE')
                OR has_table_privilege(current_user,'"__EFMigrationsHistory"','INSERT,UPDATE,DELETE')
                OR has_table_privilege(current_user,'workspace_invitation_terms','INSERT,UPDATE,DELETE')
                OR has_table_privilege(current_user,'deployment_key_checks','INSERT,UPDATE,DELETE') AS "Value"
            """).SingleAsync(token);
        if (canRewriteIdentity) throw new WorkspaceOperator.RefusedException("Workspace runtime credentials cannot modify identity, migration history or key custody.");
    }

    internal static async Task RecoverTemporaryAsync(IServiceProvider services, CancellationToken token)
    {
        WorkspaceDefinition workspace = services.GetRequiredService<WorkspaceContext>().Required;
        ShutterSpoolDbContext database = services.GetRequiredService<ShutterSpoolDbContext>();
        var reservations = await database.SpoolQuotaReservations.AsNoTracking()
            .Where(item => item.AssetId == null && item.Category == nameof(SpoolQuotaReservationCategory.Spool)
                || item.State == "Active" && item.Category == nameof(SpoolQuotaReservationCategory.DiskPreview))
            .OrderBy(item => item.OperationId)
            .Take(100_001).ToArrayAsync(token);
        if (reservations.Length > 100_000) throw new WorkspaceOperator.RefusedException("Temporary media recovery reached its reservation bound.");
        var removed = new List<Guid>();
        foreach (var reservation in reservations)
        {
            if (reservation.Category == nameof(SpoolQuotaReservationCategory.DiskPreview))
            {
                if (services.GetRequiredService<FileSystemPreviewCache>().RemoveInterruptedStage(
                        reservation.OperationId, reservation.AssetId, reservation.SpoolKeys))
                    removed.Add(reservation.OperationId);
                continue;
            }
            string key = $"incoming/media-temporary/{reservation.OperationId:N}.tmp";
            if (reservation.SpoolKeys.Length != 1 || reservation.SpoolKeys[0] != key) continue;
            string directory = Path.Combine(workspace.StorageRoot, "incoming", "media-temporary");
            if (Directory.Exists(directory) && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Temporary media recovery found a linked directory.");
            string path = Path.Combine(directory, $"{reservation.OperationId:N}.tmp");
            if (File.Exists(path))
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Temporary media recovery found a linked file.");
                File.Delete(path);
            }
            if (!File.Exists(path)) removed.Add(reservation.OperationId);
        }
        foreach (Guid operation in removed)
            await services.GetRequiredService<ISpoolQuotaStore>().ReleaseReservationAsync(operation, token);
    }
}

// Preview quota operations create independent contexts, but keep the parent's immutable tenant selection.
internal sealed class WorkspaceBoundScopeFactory(IServiceScopeFactory scopes, WorkspaceDefinition workspace) : IServiceScopeFactory
{
    public IServiceScope CreateScope()
    {
        IServiceScope scope = scopes.CreateScope();
        scope.ServiceProvider.GetRequiredService<WorkspaceContext>().Bind(workspace);
        return scope;
    }
}
