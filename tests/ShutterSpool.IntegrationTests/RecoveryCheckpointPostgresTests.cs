using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ShutterSpool.Application.Retention;
using ShutterSpool.Application.Security;
using ShutterSpool.Application.Sources;
using ShutterSpool.Application.Workspaces;
using ShutterSpool.Infrastructure.Composition;
using ShutterSpool.Infrastructure.Persistence;
using ShutterSpool.Infrastructure.Workspaces;
using Npgsql;

namespace ShutterSpool.IntegrationTests;

public sealed partial class ConfigurationApiTests
{
    [Theory]
    [InlineData("current")]
    [InlineData("stale capture")]
    [InlineData("revoked actor")]
    public async Task Recovery_checkpoint_replays_the_exact_prepared_erasure_after_a_lost_receipt(string condition)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var checkpoint = new InterruptibleRecoveryCheckpoint();
        await using var fixture = await ConfigurationApiFixture.CreateAsync(configureServices: services =>
            services.AddSingleton<RecoveryCheckpoint>(checkpoint));
        var request = await PrepareCheckpointCaptureAsync(fixture, token);
        checkpoint.Active = true;
        checkpoint.InterruptReservation = true;
        await using (var scope = fixture.Scope())
        {
            await BindCheckpointOwnerAsync(scope.ServiceProvider, token);
            await Assert.ThrowsAsync<IOException>(() => scope.ServiceProvider.GetRequiredService<PrivacyErasureService>()
                .EraseAsync(request, token));
        }
        await using var db = new ShutterSpoolDbContext(fixture.Database.Options);
        Assert.Equal("Prepared", (await db.Set<RecoveryErasureIntent>().AsNoTracking().SingleAsync(token)).State);
        Assert.Empty(await db.PrivacyErasureAssets.ToArrayAsync(token));
        if (condition == "stale capture")
            await db.Captures.ExecuteUpdateAsync(set => set.SetProperty(c => c.Revision, c => c.Revision + 1), token);
        if (condition == "revoked actor")
            await db.AuthorizationGrants.ExecuteUpdateAsync(set => set.SetProperty(g => g.IsActive, false), token);
        checkpoint.InterruptReservation = false;
        await using (var recovery = fixture.Scope())
        {
            await Assert.ThrowsAsync<ShutterSpool.Infrastructure.Composition.WorkspaceOperator.RefusedException>(() =>
                WorkspaceCheckpointReconciliation.RequireSettledAsync(recovery.ServiceProvider, token));
            await RecoverErasuresAsync(recovery.ServiceProvider, token);
            await WorkspaceCheckpointReconciliation.RequireSettledAsync(recovery.ServiceProvider, token);
        }
        bool applied = condition == "current";
        Assert.Equal((request.OperationId, applied), Assert.Single(checkpoint.Completed));
        var intent = await db.Set<RecoveryErasureIntent>().AsNoTracking().SingleAsync(token);
        Assert.True(intent.Confirmed);
        Assert.Equal(applied ? "Applied" : "NotApplied", intent.State);
        Assert.Equal(applied ? 1 : 0, (await db.Set<WorkspaceRecoveryStateEntity>().SingleAsync(token)).ErasureGeneration);
        Assert.Equal(applied ? "1" : "0", await File.ReadAllTextAsync(Path.Combine(fixture.Database.SpoolRoot, ErasureCheckpointJournal.Marker), token));
        var asset = await db.Assets.SingleAsync(x => x.Id == request.Selections[0].AssetIds[0], token);
        Assert.Equal(!applied, File.Exists(Path.Combine(fixture.Database.SpoolRoot, asset.SpoolKey)));
    }

    [Fact]
    public async Task Recovery_checkpoint_blocks_unadopted_worker_and_failed_import_then_replays_both_under_fence()
    {
        var token = TestContext.Current.CancellationToken;
        var checkpoint = new InterruptibleRecoveryCheckpoint();
        await using var fixture = await ConfigurationApiFixture.CreateAsync(configureServices: services =>
            services.AddSingleton<RecoveryCheckpoint>(checkpoint));
        var request = await PrepareCheckpointCaptureAsync(fixture, token);
        await using (var scope = fixture.Scope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IPrivacyErasureStore>();
            Assert.Equal(PrivacyErasureStatus.Pending, (await store.BeginAsync(request, DateTimeOffset.UtcNow, token)).Status);
            checkpoint.Active = true;
            await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<PrivacyErasureService>().ProcessPendingAsync(1, token));
        }
        await using (var scope = fixture.Scope()) await RecoverErasuresAsync(scope.ServiceProvider, token);
        await using (var scope = fixture.Scope())
        {
            var service = scope.ServiceProvider.GetRequiredService<PrivacyErasureSuppressionService>();
            var manifest = await service.CreateExportAsync(token);
            await service.BeginReconciliationAsync(manifest.Payload, manifest.SnapshotId, token);
            var page = await service.GetExportPageAsync(manifest.SnapshotId, 0, token);
            await service.ReconcilePageAsync(page!.Payload, token);
            checkpoint.InterruptReservation = true;
            await Assert.ThrowsAsync<IOException>(() => service.CompleteReconciliationAsync(manifest.SnapshotId, token));
            var replacement = await service.CreateExportAsync(token);
            Assert.Equal("SUPPRESSION_IMPORT_PENDING",
                (await service.BeginReconciliationAsync(replacement.Payload, replacement.SnapshotId, token)).ErrorCode);
        }
        await using var db = new ShutterSpoolDbContext(fixture.Database.Options);
        Assert.Equal("Completed", (await db.PrivacyErasureOperations.AsNoTracking().SingleAsync(token)).State);
        checkpoint.InterruptReservation = false;
        var saved = await db.PrivacyErasureImports.AsNoTracking().SingleAsync(token);
        await db.PrivacyErasureImports.ExecuteUpdateAsync(set => set.SetProperty(x => x.ManifestHash, new string('0', 64)), token);
        await using (var scope = fixture.Scope())
            await Assert.ThrowsAsync<InvalidOperationException>(() => RecoverErasuresAsync(scope.ServiceProvider, token));
        Assert.Equal("Prepared", (await db.Set<RecoveryErasureIntent>().AsNoTracking().SingleAsync(x => !x.Confirmed, token)).State);
        await db.PrivacyErasureImports.ExecuteUpdateAsync(set => set.SetProperty(x => x.ManifestHash, saved.ManifestHash), token);
        checkpoint.InterruptCompletion = true;
        await using (var scope = fixture.Scope()) await Assert.ThrowsAsync<IOException>(() => RecoverErasuresAsync(scope.ServiceProvider, token));
        var unresolved = await db.Set<RecoveryErasureIntent>().AsNoTracking().SingleAsync(x => !x.Confirmed, token);
        Assert.Equal("Applied", unresolved.State);
        Assert.NotEqual(request.OperationId, unresolved.Id);
        checkpoint.InterruptCompletion = false;
        await using (var scope = fixture.Scope()) await RecoverErasuresAsync(scope.ServiceProvider, token);
        Assert.Equal(2, (await db.Set<WorkspaceRecoveryStateEntity>().SingleAsync(token)).ErasureGeneration);
        Assert.Equal("2", await File.ReadAllTextAsync(Path.Combine(fixture.Database.SpoolRoot, ErasureCheckpointJournal.Marker), token));
        Assert.Equal(2, checkpoint.Completed.Distinct().Count());
    }

    [Fact]
    public async Task Recovery_checkpoint_failure_blocks_an_already_authorized_continuation()
    {
        var token = TestContext.Current.CancellationToken;
        var checkpoint = new InterruptibleRecoveryCheckpoint();
        await using var fixture = await ConfigurationApiFixture.CreateAsync(configureServices: services =>
            services.AddSingleton<RecoveryCheckpoint>(checkpoint));
        var scenario = await SeedHeldErasureScenarioAsync(fixture, token);
        Guid operation = Guid.NewGuid();
        checkpoint.Active = true;
        await using (var scope = fixture.Scope())
        {
            await BindCheckpointOwnerAsync(scope.ServiceProvider, token);
            var service = scope.ServiceProvider.GetRequiredService<PrivacyErasureService>();
            var pending = await service.EraseAsync(new(operation, [new(scenario.CaptureId, scenario.Revision, [scenario.AssetId])], true), token);
            Assert.Equal(PrivacyErasureStatus.Pending, pending.Status);
        }
        await using var db = new ShutterSpoolDbContext(fixture.Database.Options);
        await db.PreservationHolds.ExecuteUpdateAsync(set => set.SetProperty(x => x.ResolvedAt, DateTimeOffset.UtcNow), token);
        checkpoint.InterruptReservation = true;
        await using (var scope = fixture.Scope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IPrivacyErasureStore>();
            await Assert.ThrowsAsync<IOException>(() => store.GetPendingAsync(operation, 100, token));
            await Assert.ThrowsAsync<IOException>(() => store.MarkRemovingAsync(operation, scenario.AssetId, token));
        }
        Assert.Null((await db.PrivacyErasureAssets.SingleAsync(token)).MetadataRedactedAt);
        Assert.True(File.Exists(Path.Combine(fixture.Database.SpoolRoot, scenario.SpoolKey)));
        Assert.Empty(checkpoint.Completed);
    }

    [Fact]
    public async Task Recovery_checkpoint_journal_persists_intent_with_the_only_tenant_connection_in_use()
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await ConfigurationApiFixture.CreateAsync();
        var request = await PrepareCheckpointCaptureAsync(fixture, token);
        var services = fixture.Services;
        await BindCheckpointOwnerAsync(services, token);
        var connection = new NpgsqlConnectionStringBuilder(services.GetRequiredService<IConfiguration>().GetConnectionString("Workspaces:studio0:Runtime"))
            { MaxPoolSize = 1, Timeout = 1 };
        await using var pool = NpgsqlDataSource.Create(connection.ConnectionString);
        await using var db = new ShutterSpoolDbContext(new DbContextOptionsBuilder<ShutterSpoolDbContext>().UseNpgsql(pool).Options);
        var checkpoint = new InterruptibleRecoveryCheckpoint { Active = true };
        var journal = new ErasureCheckpointJournal(db, checkpoint, services.GetRequiredService<WorkspaceContext>(),
            services.GetRequiredService<WorkspaceAccessContext>());
        await using (var transaction = await db.Database.BeginTransactionAsync(token))
        {
            Assert.True(await journal.PrepareBeginAsync(request, token));
            await transaction.RollbackAsync(token);
        }
        Assert.Equal("Prepared", (await db.Set<RecoveryErasureIntent>().SingleAsync(token)).State);
    }

    [Fact]
    public async Task Recovery_checkpoint_rejects_source_collisions_without_reserving_access_or_losing_the_handle()
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await WorkspaceTenancyPostgresTests.WorkspaceFixture.CreateAsync();
        await fixture.ProvisionAsync();
        var checkpoint = new InterruptibleRecoveryCheckpoint { Active = true };
        await using var provider = new ServiceCollection().AddLogging().AddShutterSpoolInfrastructure(fixture.Configuration)
            .AddSingleton<RecoveryCheckpoint>(checkpoint).BuildServiceProvider();
        var workspaces = await fixture.RegistryAsync();
        await using var first = WorkspaceTenancyPostgresTests.WorkspaceFixture.Scope(provider, workspaces[0]);
        await using var second = WorkspaceTenancyPostgresTests.WorkspaceFixture.Scope(provider, workspaces[1]);
        foreach (var (tenant, index) in new[] { (first.ServiceProvider, 0), (second.ServiceProvider, 1) })
            tenant.GetRequiredService<WorkspaceAccessContext>().Membership = await tenant.GetRequiredService<IAccessGrantStore>()
                .GetAsync("https://identity.example", $"studio{index}", token);
        var a = first.ServiceProvider.GetRequiredService<SourceManagementService>();
        var b = second.ServiceProvider.GetRequiredService<SourceManagementService>();
        var owner = await a.CreateAsync(new("Camera", "Immediate", null), requestedUsername: "occupied", cancellationToken: token);
        await Assert.ThrowsAsync<ConfigurationConflictException>(() =>
            a.CreateAsync(new("Camera", "Immediate", null), requestedUsername: "available", cancellationToken: token));
        await Assert.ThrowsAsync<SourceUsernameConflictException>(() =>
            b.CreateAsync(new("Neighbor", "Immediate", null), requestedUsername: "occupied", cancellationToken: token));
        var neighbor = await b.CreateAsync(new("Neighbor", "Immediate", null), requestedUsername: "available", cancellationToken: token);
        Assert.Equal(2, checkpoint.Completed.Count);
        var registry = first.ServiceProvider.GetRequiredService<IWorkspaceRegistry>();
        Assert.Equal(owner.Id, (await registry.FindIngressAsync(WorkspaceIngressHandle.Username("occupied"), token))!.SourceId);
        Assert.Equal(neighbor.Id, (await registry.FindIngressAsync(WorkspaceIngressHandle.Username("available"), token))!.SourceId);

        await using var db = fixture.MigrationDatabase(0);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION refuse_test_commit() RETURNS trigger LANGUAGE plpgsql AS
            'BEGIN RAISE EXCEPTION ''synthetic tenant commit failure''; END';
            CREATE CONSTRAINT TRIGGER refuse_test_commit AFTER UPDATE ON workspace_recovery_state
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION refuse_test_commit();
            """, token);
        await Assert.ThrowsAsync<PostgresException>(() =>
            a.RegenerateAsync(owner.Id, 0, "uncommitted", token: token));
        Assert.Equal(owner.Id, (await registry.FindIngressAsync(WorkspaceIngressHandle.Username("uncommitted"), token))!.SourceId);
        await db.AuthorizationGrants.ExecuteUpdateAsync(set => set.SetProperty(x => x.IsActive, false), token);
        await using var sealedControl = fixture.ControlMigrationDatabase();
        var store = (EfSourceConfigurationStore)first.ServiceProvider.GetRequiredService<ISourceConfigurationStore>();
        await first.ServiceProvider.GetRequiredService<WorkspaceAccessCheckpoint>().ReconcileAsync((id, kind, payload, ct) =>
            store.ResumeCredentialAsync(id, payload, ct, sealedControl), token);
        Assert.Null(await registry.FindIngressAsync(WorkspaceIngressHandle.Username("uncommitted"), token));
        Assert.Equal(owner.Id, (await registry.FindIngressAsync(WorkspaceIngressHandle.Username("occupied"), token))!.SourceId);
        Assert.False(checkpoint.Completed[^1].Item2);
    }

    [Fact]
    public async Task Recovery_checkpoint_replays_credential_rotation_at_the_same_access_revision()
    {
        var token = TestContext.Current.CancellationToken;
        var checkpoint = new InterruptibleRecoveryCheckpoint();
        await using var fixture = await ConfigurationApiFixture.CreateAsync(configureServices: services =>
            services.AddSingleton<RecoveryCheckpoint>(checkpoint));
        Guid sourceId;
        await using (var scope = fixture.Scope())
        {
            var service = scope.ServiceProvider.GetRequiredService<SourceManagementService>();
            sourceId = (await service.CreateAsync(new("Synthetic", "Immediate", null), cancellationToken: token)).Id;
            await BindCheckpointOwnerAsync(scope.ServiceProvider, token);
            checkpoint.Active = true;
            checkpoint.InterruptReservation = true;
            await Assert.ThrowsAsync<IOException>(() => service.RegenerateAsync(sourceId, 0, token: token));
        }
        await using var db = new ShutterSpoolDbContext(fixture.Database.Options);
        Assert.Equal(1, (await db.SourceCredentials.AsNoTracking().SingleAsync(x => x.SourceId == sourceId, token)).CredentialGeneration);
        checkpoint.InterruptReservation = false;
        await using (var scope = fixture.Scope())
        {
            var services = scope.ServiceProvider;
            var store = (EfSourceConfigurationStore)services.GetRequiredService<ISourceConfigurationStore>();
            await services.GetRequiredService<WorkspaceAccessCheckpoint>().ReconcileAsync((id, kind, payload, ct) =>
                store.ResumeCredentialAsync(id, payload, ct), token);
        }
        Assert.Equal(2, (await db.SourceCredentials.AsNoTracking().SingleAsync(x => x.SourceId == sourceId, token)).CredentialGeneration);
        Assert.Equal(1, (await db.Set<WorkspaceRecoveryStateEntity>().SingleAsync(token)).AccessRevision);
        Assert.True((await db.Set<RecoveryAccessIntent>().SingleAsync(token)).Confirmed);
    }

    private static async Task<PrivacyErasureRequest> PrepareCheckpointCaptureAsync(ConfigurationApiFixture fixture, CancellationToken token)
    {
        Guid capture = await SeedRetentionCaptureAsync(fixture, token);
        await File.WriteAllTextAsync(Path.Combine(fixture.Database.SpoolRoot, ErasureCheckpointJournal.Marker), "0", token);
        await using var db = new ShutterSpoolDbContext(fixture.Database.Options);
        Guid[] assets = await db.CaptureAssets.Where(x => x.CaptureId == capture).Select(x => x.AssetId).ToArrayAsync(token);
        int revision = await db.Captures.Where(x => x.Id == capture).Select(x => x.Revision).SingleAsync(token);
        return new(Guid.NewGuid(), [new(capture, revision, assets)], true);
    }

    private static async Task BindCheckpointOwnerAsync(IServiceProvider tenant, CancellationToken token)
    {
        tenant.GetRequiredService<WorkspaceAccessContext>().Membership = await tenant.GetRequiredService<IAccessGrantStore>()
            .GetAsync("https://issuer.test", "operator", token);
    }

    private static async Task RecoverErasuresAsync(IServiceProvider tenant, CancellationToken token)
    {
        var journal = tenant.GetRequiredService<ErasureCheckpointJournal>();
        journal.SealedRecovery = true;
        await journal.ReconcileAsync(tenant.GetRequiredService<PrivacyErasureService>(),
            tenant.GetRequiredService<PrivacyErasureSuppressionPersistence>(), token);
    }

    private sealed class InterruptibleRecoveryCheckpoint() : RecoveryCheckpoint(new ConfigurationBuilder().Build(), new WorkspaceContext())
    {
        internal bool Active { get; set; }
        internal bool InterruptReservation { get; set; }
        internal bool InterruptCompletion { get; set; }
        internal List<(Guid, bool)> Completed { get; } = [];
        internal override bool Enabled => Active;
        internal override Task<long> ReserveAsync(Guid operationId, string kind, long expectedRevision, CancellationToken token) =>
            InterruptReservation ? throw new IOException("Synthetic lost reservation reply.") : Task.FromResult(expectedRevision + 1);
        internal override Task CompleteAsync(Guid operationId, string kind, long expectedRevision, bool applied, CancellationToken token)
        {
            Completed.Add((operationId, applied));
            if (InterruptCompletion) throw new IOException("Synthetic lost completion reply.");
            return Task.CompletedTask;
        }
    }
}
