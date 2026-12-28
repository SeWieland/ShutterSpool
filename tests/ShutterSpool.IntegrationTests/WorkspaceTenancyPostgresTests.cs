using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ShutterSpool.Application.Ingest;
using ShutterSpool.Application.Retention;
using ShutterSpool.Application.Security;
using ShutterSpool.Application.Sources;
using ShutterSpool.Application.Workspaces;
using ShutterSpool.Infrastructure.Composition;
using ShutterSpool.Infrastructure.Media;
using ShutterSpool.Infrastructure.Persistence;
using ShutterSpool.Infrastructure.Workspaces;
using ShutterSpool.Domain.Sources;
using ShutterSpool.Application.Preview;
using ShutterSpool.Server.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace ShutterSpool.IntegrationTests;

public sealed partial class WorkspaceTenancyPostgresTests
{
    [Fact]
    public async Task Workspace_trial_defaults_require_known_empty_incarnation_and_preserve_an_occupied_assignment()
    {
        await using var fixture = await WorkspaceFixture.CreateAsync(workspaceCount: 1);
        CancellationToken token = TestContext.Current.CancellationToken;
        string name = WorkspaceFixture.WorkspaceName(0);
        string prefix = $"ShutterSpool:Workspaces:Definitions:{name}:";
        fixture.Configuration[prefix + "RequireInvitationTerms"] = "true";
        fixture.Configuration[prefix + "InvitationTermsText"] = "Synthetic retention and loss terms.";
        fixture.Configuration[prefix + "AllocatedBytes"] = "3221225472";
        fixture.Configuration["ShutterSpool:Workspaces:UsableCapacityBytes"] = "3221225472";
        await fixture.ProvisionAsync();
        var workspace = Assert.Single(await fixture.RegistryAsync());
        string[] defaults = ["--workspace-retention-defaults", name, workspace.Id.ToString(), "2147483648", "1073741824", "24"];
        await WorkspaceOperator.RunAsync(defaults, fixture.Configuration, token);
        await WorkspaceOperator.RunAsync(defaults, fixture.Configuration, token);
        await using var database = fixture.MigrationDatabase(0);
        var quota = await database.SpoolQuotaSettings.AsNoTracking().SingleAsync(token);
        Assert.Equal(3221225472L, quota.QuotaBytes);
        Assert.Equal(2147483648L, quota.HighWatermarkBytes);
        Assert.Equal(1073741824L, quota.RecoveryTargetBytes);
        var stored = await database.RetentionPolicies.AsNoTracking().SingleAsync(token);
        var policy = System.Text.Json.JsonSerializer.Deserialize<ShutterSpool.Domain.Retention.RetentionSettings>(stored.PolicyJson,
            System.Text.Json.JsonSerializerOptions.Web)!;
        Assert.True(policy.AutomaticRemovalEnabled);
        Assert.Equal(TimeSpan.FromHours(24), policy.TrashRecoveryWindow);
        var initialTerms = await database.Set<WorkspaceInvitationTermsEntity>().AsNoTracking().SingleAsync(token);
        fixture.Configuration[prefix + "InvitationTermsText"] = "Synthetic revised loss terms.";
        await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() =>
            WorkspaceOperator.RunAsync(["--workspace-terms", name, Guid.NewGuid().ToString(), initialTerms.Version!], fixture.Configuration, token));
        await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() =>
            WorkspaceOperator.RunAsync(["--workspace-terms", name, workspace.Id.ToString(), "unpublished"], fixture.Configuration, token));
        await WorkspaceOperator.RunAsync(["--workspace-terms", name, workspace.Id.ToString(), initialTerms.Version!], fixture.Configuration, token);
        var store = new EfAccessGrantStore(database);
        var owner = Assert.Single(await store.ListRosterAsync(token)).Membership;
        var change = await store.ChangeInvitationAsync(new WorkspaceInvitationCreate(Guid.NewGuid(), owner.Issuer, owner.Subject,
            new(owner.Issuer, "pending-recipient", "Synthetic assignee")), token);
        Assert.Equal("applied", change.Status);
        Assert.NotEqual(initialTerms.Version, Assert.Single(await store.ListOwnInvitationsAsync(owner.Issuer, "pending-recipient", token)).Terms!.Version);
        await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() => WorkspaceOperator.RunAsync(defaults, fixture.Configuration, token));
        Assert.Equal(change.Offer!.Id, Assert.Single(await store.ListInvitationsAsync(token)).Id);
    }

    [Fact]
    public async Task Workspace_preview_restart_keeps_legacy_values_and_applies_size_and_operator_ceiling()
    {
        await using var fixture = await WorkspaceFixture.CreateAsync(workspaceCount: 1);
        CancellationToken token = TestContext.Current.CancellationToken;
        const long savedBudget = 768_123;
        const long lowerCeiling = 512_321;
        fixture.Configuration["ShutterSpool:Preview:GridWidth"] = "500";
        fixture.Configuration["ShutterSpool:Preview:GridHeight"] = "360";
        await fixture.ProvisionAsync();
        WorkspaceDefinition workspace = Assert.Single(await fixture.RegistryAsync());
        await using (var database = fixture.MigrationDatabase(0))
        {
            RetentionPolicyEntity policy = await database.RetentionPolicies.SingleAsync(token);
            policy.PreviewCacheJson = $$"""{"cacheMode":1,"memoryCacheBytes":{{savedBudget}}}""";
            await database.SaveChangesAsync(token);
        }

        await using (ServiceProvider provider = fixture.Services())
        {
            await provider.InitializeShutterSpoolAsync(fixture.Configuration, token);
            await using AsyncServiceScope scope = WorkspaceFixture.Scope(provider, workspace);
            var store = scope.ServiceProvider.GetRequiredService<IRetentionSettingsStore>();
            RetentionSettingsDocument legacy = await store.GetAsync(token);
            Assert.Equal(new PreviewCacheSettings(PreviewCacheMode.Memory, savedBudget), legacy.PreviewCache);
            Assert.Equal(new PreviewSize(500, 360), legacy.EffectivePreviewCache.GridSize);
            Assert.False(legacy.RestartRequired);
            PreviewCacheSettings selected = legacy.PreviewCache with { DetailSize = new(4096, 4096) };
            RetentionSettingsUpdateResult saved = await store.UpdateAsync(legacy.Settings.Revision, legacy.Quota.Revision,
                legacy.Settings, legacy.Quota, selected, false, token);
            Assert.True(saved.Succeeded);
            Assert.True(saved.Current!.RestartRequired);
            Assert.Equal(new PreviewSize(2048, 2048), saved.Current.EffectivePreviewCache.DetailSize);
        }

        fixture.Configuration["ShutterSpool:Preview:AggregateMemoryCacheBytes"] = lowerCeiling.ToString(System.Globalization.CultureInfo.InvariantCulture);
        await using ServiceProvider restarted = fixture.Services();
        await restarted.InitializeShutterSpoolAsync(fixture.Configuration, token);
        await using AsyncServiceScope running = WorkspaceFixture.Scope(restarted, workspace);
        RetentionSettingsDocument current = await running.ServiceProvider.GetRequiredService<IRetentionSettingsStore>().GetAsync(token);
        Assert.False(current.RestartRequired);
        Assert.Equal(savedBudget, current.PreviewCache.MemoryCacheBytes);
        Assert.Equal(lowerCeiling, current.ServerMemoryCacheCeilingBytes);
        Assert.Equal(new PreviewCacheSettings(PreviewCacheMode.Memory, lowerCeiling, new(500, 360), new(4096, 4096)),
            current.EffectivePreviewCache);
    }

    [Fact]
    public async Task Provisioning_is_explicit_idempotent_and_runtime_scopes_isolate_state_bytes_and_quota()
    {
        await using var fixture = await WorkspaceFixture.CreateAsync();
        CancellationToken token = TestContext.Current.CancellationToken;
        await fixture.ProvisionAsync();
        await fixture.ProvisionAsync();
        await using ServiceProvider provider = fixture.Services();
        await provider.InitializeShutterSpoolAsync(fixture.Configuration, token);
        Guid commonSource = Guid.NewGuid();
        Guid commonOperation = Guid.NewGuid();
        foreach (WorkspaceDefinition workspace in await fixture.RegistryAsync())
        {
            await using AsyncServiceScope scope = WorkspaceFixture.Scope(provider, workspace);
            ShutterSpoolDbContext database = scope.ServiceProvider.GetRequiredService<ShutterSpoolDbContext>();
            database.Sources.Add(new SourceEntity { Id = commonSource, Name = "Same name" });
            await database.SaveChangesAsync(token);
            IngestResult accepted = await scope.ServiceProvider.GetRequiredService<IngestService>().AcceptAsync(
                new(commonSource, "same.jpg", new MemoryStream([1, 2, 3]), 3, commonOperation), token);
            Assert.Equal(3, accepted.Asset.Size);
            Assert.Single(await database.Assets.ToArrayAsync(token));
            Assert.True(await scope.ServiceProvider.GetRequiredService<AccessGrantService>()
                .IsAllowedAsync("https://identity.example", workspace.Name, token));
            Assert.False(await scope.ServiceProvider.GetRequiredService<AccessGrantService>()
                .IsAllowedAsync("https://identity.example", "outsider", token));
            var builder = new NpgsqlConnectionStringBuilder(database.Database.GetConnectionString());
            Assert.Equal(8, builder.MaxPoolSize);
            Assert.Equal(0, builder.MinPoolSize);
            ISpoolQuotaStore quota = scope.ServiceProvider.GetRequiredService<ISpoolQuotaStore>();
            SpoolQuotaSettings current = await quota.GetSettingsAsync(token);
            await Assert.ThrowsAsync<ArgumentException>(() => quota.UpdateSettingsAsync(current.Revision,
                current with { QuotaBytes = workspace.AllocatedBytes + 1 }, token));
            await Assert.ThrowsAsync<ArgumentException>(() => quota.UpdateSettingsAsync(current.Revision,
                current with { IsActive = false }, token));
        }
        WorkspaceDefinition first = (await fixture.RegistryAsync())[0];
        await using (AsyncServiceScope scope = WorkspaceFixture.Scope(provider, first))
        {
            var database = scope.ServiceProvider.GetRequiredService<ShutterSpoolDbContext>();
            AuthorizationGrant owner = await database.AuthorizationGrants.SingleAsync(token);
            owner.IsActive = false;
            await database.SaveChangesAsync(token);
        }
        await provider.InitializeShutterSpoolAsync(fixture.Configuration, token);
        await using (AsyncServiceScope scope = WorkspaceFixture.Scope(provider, first))
            Assert.False(await scope.ServiceProvider.GetRequiredService<AccessGrantService>()
                .IsAllowedAsync("https://identity.example", first.Name, token));
        await using (AsyncServiceScope unselected = provider.CreateAsyncScope())
            Assert.Throws<InvalidOperationException>(() => unselected.ServiceProvider.GetRequiredService<ShutterSpoolDbContext>());
    }

    [Fact]
    public async Task Tenant_runtime_credentials_cannot_connect_to_another_database_and_wrong_root_or_schema_fails_closed()
    {
        await using var fixture = await WorkspaceFixture.CreateAsync();
        await fixture.ProvisionAsync();
        WorkspaceDefinition[] workspaces = await fixture.RegistryAsync();
        var own = new NpgsqlConnectionStringBuilder(fixture.Connection(0));
        own.Database = new NpgsqlConnectionStringBuilder(fixture.Connection(1)).Database;
        await using (var forbidden = new NpgsqlConnection(own.ConnectionString))
            await Assert.ThrowsAsync<PostgresException>(() => forbidden.OpenAsync(TestContext.Current.CancellationToken));
        await using ServiceProvider provider = fixture.Services();
        string markerPath = Path.Combine(workspaces[0].StorageRoot, WorkspaceRuntime.Marker);
        string marker = await File.ReadAllTextAsync(markerPath, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(markerPath, marker.Replace(workspaces[0].Id.ToString(), Guid.NewGuid().ToString()), TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() => provider.InitializeShutterSpoolAsync(fixture.Configuration, TestContext.Current.CancellationToken));
        await File.WriteAllTextAsync(markerPath, marker, TestContext.Current.CancellationToken);
        await using (var database = fixture.MigrationDatabase(0))
            await database.Database.ExecuteSqlRawAsync("DELETE FROM \"__EFMigrationsHistory\"", TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() => provider.InitializeShutterSpoolAsync(fixture.Configuration, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("control", "studio0", "Control runtime credentials can connect to a tenant database.")]
    [InlineData("studio0", "studio1", "Workspace runtime credentials can connect to another workspace or the control database.")]
    [InlineData("studio0", "control", "Workspace runtime credentials can connect to another workspace or the control database.")]
    public async Task Startup_refuses_cross_database_runtime_privileges(string actor, string target, string expected)
    {
        await using var fixture = await WorkspaceFixture.CreateAsync();
        CancellationToken token = TestContext.Current.CancellationToken;
        await fixture.ProvisionAsync();
        var connections = new Dictionary<string, NpgsqlConnectionStringBuilder>
        {
            ["control"] = new(fixture.Configuration.GetConnectionString("shutterspool-control")),
            ["studio0"] = new(fixture.Connection(0)),
            ["studio1"] = new(fixture.Connection(1)),
        };
        await using var control = fixture.ControlMigrationDatabase();
        await control.Database.OpenConnectionAsync(token);
        await using var grant = new NpgsqlCommand(
            $"GRANT CONNECT ON DATABASE \"{connections[target].Database}\" TO \"{connections[actor].Username}\"",
            (NpgsqlConnection)control.Database.GetDbConnection());
        await grant.ExecuteNonQueryAsync(token);

        await using ServiceProvider provider = fixture.Services();
        var refusal = await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(
            () => provider.InitializeShutterSpoolAsync(fixture.Configuration, token));
        Assert.Equal(expected, refusal.Message);
    }

    [Fact]
    public async Task Source_routing_rechecks_current_credentials_and_a_control_conflict_leaves_a_repairable_disabled_source()
    {
        await using var fixture = await WorkspaceFixture.CreateAsync();
        await fixture.ProvisionAsync();
        await using ServiceProvider provider = fixture.Services();
        WorkspaceDefinition[] workspaces = await fixture.RegistryAsync();
        Guid[] ids = [Guid.NewGuid(), Guid.NewGuid()];
        for (int index = 0; index < workspaces.Length; index++)
        {
            await using AsyncServiceScope scope = WorkspaceFixture.Scope(provider, workspaces[index]);
            var source = new SourceProvisioning(ids[index],
                new("Same name", SourceCurationMode.Delay, 60, SourceType.CameraFtpUpload,
                    SourceConnectionProfile.ModernFtps, ShutterSpool.Domain.Collections.CollectionName.BuiltInId),
                "shared-wire-login", $"sources/{ids[index]:N}", [1, 2, 3]);
            ISourceConfigurationStore store = scope.ServiceProvider.GetRequiredService<ISourceConfigurationStore>();
            if (index == 0) await store.CreateAsync(source, TestContext.Current.CancellationToken);
            else
            {
                await Assert.ThrowsAsync<SourceUsernameConflictException>(() => store.CreateAsync(source, TestContext.Current.CancellationToken));
                Assert.False((await store.GetAsync(ids[index], TestContext.Current.CancellationToken))!.IsIngressEnabled);
                Assert.True((await store.ReplaceCredentialAsync(ids[index], 0, "repaired-wire-login", [3, 2, 1], TestContext.Current.CancellationToken)).Applied);
                Assert.True((await store.SetIngressEnabledAsync(ids[index], 1, true, TestContext.Current.CancellationToken)).Applied);
            }
        }
        await using AsyncServiceScope control = provider.CreateAsyncScope();
        IWorkspaceRegistry registry = control.ServiceProvider.GetRequiredService<IWorkspaceRegistry>();
        WorkspaceIngressRoute? route = await registry.FindIngressAsync(WorkspaceIngressHandle.Username("shared-wire-login"), TestContext.Current.CancellationToken);
        Assert.Equal(workspaces[0].Id, route!.Workspace.Id);
        Assert.Equal(ids[0], route.SourceId);
    }

    [Fact]
    public async Task Nonseekable_temporary_copy_reserves_and_releases_only_the_selected_allocation()
    {
        await using var fixture = await WorkspaceFixture.CreateAsync();
        await fixture.ProvisionAsync();
        await using ServiceProvider provider = fixture.Services();
        await provider.InitializeShutterSpoolAsync(fixture.Configuration, TestContext.Current.CancellationToken);
        WorkspaceDefinition[] workspaces = await fixture.RegistryAsync();
        await using AsyncServiceScope scope = WorkspaceFixture.Scope(provider, workspaces[0]);
        var context = scope.ServiceProvider.GetRequiredService<WorkspaceContext>();
        var quota = scope.ServiceProvider.GetRequiredService<ISpoolQuotaStore>();
        await using (SeekableMedia copy = await SeekableMediaStream.OpenAsync(new Nonseekable([7, 8, 9]), 3, 3, context, quota,
            TestContext.Current.CancellationToken))
        {
            Assert.Equal(new byte[] { 7, 8, 9 }, Read(copy.Stream));
            Assert.Single(Directory.GetFiles(Path.Combine(workspaces[0].StorageRoot, "incoming", "media-temporary")));
            Assert.False(Directory.Exists(Path.Combine(workspaces[1].StorageRoot, "incoming", "media-temporary")));
            Assert.Equal(3, (await quota.GetSnapshotAsync(TestContext.Current.CancellationToken)).ReservedBytes);
        }
        Assert.Empty(Directory.GetFiles(Path.Combine(workspaces[0].StorageRoot, "incoming", "media-temporary")));
        Assert.Equal(0, (await quota.GetSnapshotAsync(TestContext.Current.CancellationToken)).ReservedBytes);
    }

    [Fact]
    public async Task Partial_provisioning_reconciles_the_same_targets_without_duplicate_grants_or_implicit_owner_changes()
    {
        await using var fixture = await WorkspaceFixture.CreateAsync(workspaceCount: 1);
        CancellationToken token = TestContext.Current.CancellationToken;
        await WorkspaceOperator.RunAsync(["--workspace-control-init"], fixture.Configuration, token);
        string original = fixture.Connection(0)!;
        fixture.Configuration[WorkspaceFixture.ConnectionKey(0)] = new NpgsqlConnectionStringBuilder(original) { Password = Guid.NewGuid().ToString("N") }.ConnectionString;
        await Assert.ThrowsAsync<PostgresException>(() => fixture.ProvisionWorkspaceAsync(0));
        Assert.Empty(await fixture.RegistryAsync());
        await using var control = fixture.ControlMigrationDatabase();
        WorkspaceRecord claim = await control.Workspaces.AsNoTracking().SingleAsync(token);
        Assert.False(claim.Ready);
        await using var database = fixture.MigrationDatabase(0);
        WorkspaceIdentityEntity identity = await database.WorkspaceIdentities.AsNoTracking().SingleAsync(token);
        Assert.True(identity.BootstrapComplete);
        Assert.Equal((claim.Id, claim.StorageIdentity, claim.OperationId), (identity.Id, identity.StorageIdentity, identity.OperationId));
        WorkspaceRuntime.StorageMarker marker = WorkspaceRuntime.ValidateRoot(claim.Definition);
        Assert.Equal(claim.OperationId, marker.ProvisionOperation);
        AuthorizationGrant owner = await database.AuthorizationGrants.AsNoTracking().SingleAsync(token);
        string ownerKey = $"ShutterSpool:Workspaces:Definitions:{WorkspaceFixture.WorkspaceName(0)}:OwnerSubject";
        fixture.Configuration[ownerKey] = "different-owner";
        await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() => fixture.ProvisionWorkspaceAsync(0));
        fixture.Configuration[ownerKey] = "studio0";
        fixture.Configuration[$"ShutterSpool:Workspaces:Definitions:{WorkspaceFixture.WorkspaceName(0)}:SetupOperatorIdentity"] = null;
        fixture.Configuration[WorkspaceFixture.ConnectionKey(0)] = original;
        await fixture.ProvisionAsync();
        await fixture.ProvisionAsync();
        WorkspaceDefinition published = Assert.Single(await fixture.RegistryAsync());
        Assert.Equal(claim.Definition, published);
        Assert.Equal(marker, WorkspaceRuntime.ValidateRoot(published));
        AuthorizationGrant confirmedOwner = await database.AuthorizationGrants.AsNoTracking().SingleAsync(token);
        Assert.Equal((owner.Id, "studio0"), (confirmedOwner.Id, confirmedOwner.Subject));
    }

    [Fact]
    public async Task Provisioning_with_upgrade_applies_pending_migration_after_validating_existing_workspace()
    {
        await using var fixture = await WorkspaceFixture.CreateAsync(workspaceCount: 1);
        CancellationToken token = TestContext.Current.CancellationToken;
        await WorkspaceOperator.RunAsync(["--workspace-control-init"], fixture.Configuration, token);
        string name = WorkspaceFixture.WorkspaceName(0);
        string[] automaticProvision = ["--workspace-provision", name, "--upgrade-existing"];
        await WorkspaceOperator.RunAsync(automaticProvision, fixture.Configuration, token);
        WorkspaceDefinition workspace = Assert.Single(await fixture.RegistryAsync());
        var marker = WorkspaceRuntime.ValidateRoot(workspace);
        await using var database = fixture.MigrationDatabase(0);
        string[] migrations = [.. database.Database.GetMigrations()];
        await database.GetService<IMigrator>().MigrateAsync(migrations[^2], token);
        await database.Database.ExecuteSqlAsync($"""
            UPDATE workspace_viewer_policy SET "IncludeUnreleased" = true, "AllowViewerJpegDownloadsAndSharing" = true, "Revision" = 7
            """, token);
        Guid pendingId = Guid.NewGuid();
        await database.Database.ExecuteSqlAsync($"""
            INSERT INTO workspace_invitations ("Id","RecipientIssuer","RecipientSubject","RecipientLabel","Role","Status","Revision","CreatedAt","ExpiresAt")
            VALUES ({pendingId}, 'https://issuer.test', 'before-upgrade', 'Synthetic pending', 'Viewer', 'pending', 3, now(), now()+interval '1 day')
            """, token);
        await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() => fixture.ProvisionWorkspaceAsync(0));

        string ownerKey = $"ShutterSpool:Workspaces:Definitions:{name}:OwnerSubject";
        fixture.Configuration[ownerKey] = "different-owner";
        await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() =>
            WorkspaceOperator.RunAsync(automaticProvision, fixture.Configuration, token));
        fixture.Configuration[ownerKey] = name;

        await database.Database.ExecuteSqlAsync($"""UPDATE workspace_identity SET "OperationId" = {Guid.NewGuid()}""", token);
        await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() =>
            WorkspaceOperator.RunAsync(automaticProvision, fixture.Configuration, token));
        Assert.Equal(migrations[..^1], await database.Database.GetAppliedMigrationsAsync(token));
        await database.Database.ExecuteSqlAsync($"""UPDATE workspace_identity SET "OperationId" = {marker.ProvisionOperation}""", token);

        await WorkspaceOperator.RunAsync(automaticProvision, fixture.Configuration, token);
        await WorkspaceOperator.RunAsync(automaticProvision, fixture.Configuration, token);
        Assert.Equal(migrations, await database.Database.GetAppliedMigrationsAsync(token));
        Assert.Equal(workspace, Assert.Single(await fixture.RegistryAsync()));
        Assert.Equal(marker, WorkspaceRuntime.ValidateRoot(workspace));
        Assert.Equal(name, (await database.AuthorizationGrants.AsNoTracking().SingleAsync(token)).Subject);
        var store = new EfAccessGrantStore(database);
        var offer = Assert.Single(await store.ListOwnInvitationsAsync("https://issuer.test", "before-upgrade", token));
        Assert.False(offer.TermsRequired);
        var joined = await store.ChangeInvitationAsync(new WorkspaceInvitationAccept(Guid.NewGuid(), offer.RecipientIssuer, offer.RecipientSubject,
            pendingId, 3, true), token);
        Assert.Equal("applied", joined.Status);
        Assert.Empty(await database.Set<WorkspaceInvitationTermsEntity>().ToArrayAsync(token));
        var state = await database.Set<WorkspaceRecoveryStateEntity>().SingleAsync(token);
        Assert.Equal((0L, 0L), (state.AccessRevision, state.ErasureGeneration));
        await using var runtime = new ShutterSpoolDbContext(new DbContextOptionsBuilder<ShutterSpoolDbContext>()
            .UseNpgsql(fixture.Connection(0)).Options);
        Assert.False(await runtime.Database.SqlQuery<bool>($"SELECT has_table_privilege(current_user,'workspace_invitation_terms','INSERT,UPDATE,DELETE') AS \"Value\"").SingleAsync(token));
        Assert.Equal(new WorkspaceViewerPolicy(true, 7, true, false), await new EfAccessGrantStore(database).GetViewerPolicyAsync(token));
    }

    [Fact]
    public async Task Provisioning_with_upgrade_refuses_a_registered_workspace_with_an_empty_database()
    {
        await using var fixture = await WorkspaceFixture.CreateAsync(workspaceCount: 1);
        CancellationToken token = TestContext.Current.CancellationToken;
        await fixture.ProvisionAsync();
        await using var database = fixture.MigrationDatabase(0);
        await database.Database.ExecuteSqlRawAsync("DROP SCHEMA public CASCADE; CREATE SCHEMA public", token);

        await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() =>
            WorkspaceOperator.RunAsync(["--workspace-provision", WorkspaceFixture.WorkspaceName(0), "--upgrade-existing"], fixture.Configuration, token));
        Assert.Empty(await database.Database.GetAppliedMigrationsAsync(token));
        Assert.Single(await fixture.RegistryAsync());
    }

    [Fact]
    public async Task Maintenance_cannot_run_with_live_writers_and_allocation_changes_preserve_quota_and_media()
    {
        await using var fixture = await WorkspaceFixture.CreateAsync();
        await fixture.ProvisionAsync();
        fixture.Configuration["ShutterSpool:Workspaces:UsableCapacityBytes"] = "3000000";
        WorkspaceDefinition workspace = (await fixture.RegistryAsync())[0];
        await using (ServiceProvider provider = fixture.Services())
        {
            await provider.InitializeShutterSpoolAsync(fixture.Configuration, TestContext.Current.CancellationToken);
            await Assert.ThrowsAsync<IOException>(() => WorkspaceOperator.RunAsync(["--workspace-upgrade"], fixture.Configuration, TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<IOException>(() => WorkspaceOperator.RunAsync(["--workspace-allocation", workspace.Name, "1000000", "1500000"], fixture.Configuration, TestContext.Current.CancellationToken));
        }
        await WorkspaceOperator.RunAsync(["--workspace-upgrade"], fixture.Configuration, TestContext.Current.CancellationToken);
        fixture.Configuration[$"ShutterSpool:Workspaces:Definitions:{workspace.Name}:AllocatedBytes"] = "900000";
        await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() => WorkspaceOperator.RunAsync(["--workspace-allocation", workspace.Name, "1000000", "900000"], fixture.Configuration, TestContext.Current.CancellationToken));
        fixture.Configuration[$"ShutterSpool:Workspaces:Definitions:{workspace.Name}:AllocatedBytes"] = "1500000";
        await WorkspaceOperator.RunAsync(["--workspace-allocation", workspace.Name, "1000000", "1500000"], fixture.Configuration, TestContext.Current.CancellationToken);
        WorkspaceDefinition changed = (await fixture.RegistryAsync()).Single(item => item.Id == workspace.Id);
        Assert.Equal(1_500_000, changed.AllocatedBytes);
        Assert.Equal(workspace.StorageIdentity, changed.StorageIdentity);
        Assert.Equal(workspace.StorageRoot, changed.StorageRoot);
        await using ServiceProvider restarted = fixture.Services();
        await restarted.InitializeShutterSpoolAsync(fixture.Configuration, TestContext.Current.CancellationToken);
        await using AsyncServiceScope scope = WorkspaceFixture.Scope(restarted, changed);
        Assert.Equal(1_000_000, (await scope.ServiceProvider.GetRequiredService<ISpoolQuotaStore>().GetSettingsAsync(TestContext.Current.CancellationToken)).QuotaBytes);
    }

    [Fact]
    public async Task Existing_unowned_storage_is_preserved_and_never_attached_by_provisioning()
    {
        await using var fixture = await WorkspaceFixture.CreateAsync();
        string root = fixture.Configuration[$"ShutterSpool:Workspaces:Definitions:{WorkspaceFixture.WorkspaceName(0)}:StorageRoot"]!;
        string original = Path.Combine(root, "unmanaged-original.jpg");
        await File.WriteAllBytesAsync(original, [1, 9, 8], TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() => fixture.ProvisionAsync());
        Assert.Equal(new byte[] { 1, 9, 8 }, await File.ReadAllBytesAsync(original, TestContext.Current.CancellationToken));
        Assert.Empty(await fixture.RegistryAsync());
    }

    [Theory]
    [InlineData("Disk")]
    [InlineData("Memory")]
    public async Task Preview_bytes_with_identical_ids_are_partitioned_across_scopes_and_cache_loss(string mode)
    {
        await using var fixture = await WorkspaceFixture.CreateAsync();
        fixture.Configuration["ShutterSpool:Workspaces:UsableCapacityBytes"] = "20000000";
        fixture.Configuration["ShutterSpool:Preview:CacheMode"] = mode;
        for (int index = 0; index < 2; index++)
            fixture.Configuration[$"ShutterSpool:Workspaces:Definitions:{WorkspaceFixture.WorkspaceName(index)}:AllocatedBytes"] = "10000000";
        await fixture.ProvisionAsync();
        await using ServiceProvider provider = fixture.Services();
        await provider.InitializeShutterSpoolAsync(fixture.Configuration, TestContext.Current.CancellationToken);
        WorkspaceDefinition[] workspaces = await fixture.RegistryAsync();
        Guid capture = Guid.NewGuid(), asset = Guid.NewGuid();
        string key = $"{capture:N}/{asset:N}/grid-480x480.webp";
        byte[] first = Convert.FromBase64String("UklGRi4AAABXRUJQVlA4ICIAAABwAQCdASoCAAMAAUAmJZQCdAFAAAD+/DeBV/fU6D4r4AAA");
        byte[] second = [.. first]; second[^1] = 1;
        byte[][] expected = [first, second];
        for (int index = 0; index < 2; index++)
        {
            await using AsyncServiceScope scope = WorkspaceFixture.Scope(provider, workspaces[index]);
            Assert.True(await scope.ServiceProvider.GetRequiredService<IPreviewCache>().WriteAsync(key, expected[index], TestContext.Current.CancellationToken));
        }
        for (int index = 0; index < 2; index++)
        {
            await using AsyncServiceScope scope = WorkspaceFixture.Scope(provider, workspaces[index]);
            Assert.Equal(expected[index], await scope.ServiceProvider.GetRequiredService<IPreviewCache>().ReadAsync(key, new(480, 480), TestContext.Current.CancellationToken));
        }
        await using (AsyncServiceScope lost = WorkspaceFixture.Scope(provider, workspaces[0]))
            await lost.ServiceProvider.GetRequiredService<IPreviewAssetCacheInvalidator>().RemoveAssetAsync(asset, TestContext.Current.CancellationToken);
        await using (AsyncServiceScope recreate = WorkspaceFixture.Scope(provider, workspaces[0]))
        {
            IPreviewCache cache = recreate.ServiceProvider.GetRequiredService<IPreviewCache>();
            Assert.Null(await cache.ReadAsync(key, new(480, 480), TestContext.Current.CancellationToken));
            Assert.True(await cache.WriteAsync(key, first, TestContext.Current.CancellationToken));
        }
        await using AsyncServiceScope other = WorkspaceFixture.Scope(provider, workspaces[1]);
        Assert.Equal(second, await other.ServiceProvider.GetRequiredService<IPreviewCache>().ReadAsync(key, new(480, 480), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Runtime_mapping_is_frozen_until_restart_and_wrong_database_identity_is_rejected_on_restart()
    {
        await using var fixture = await WorkspaceFixture.CreateAsync();
        await fixture.ProvisionAsync();
        WorkspaceDefinition[] workspaces = await fixture.RegistryAsync();
        await using (ServiceProvider provider = fixture.Services())
        {
            await provider.InitializeShutterSpoolAsync(fixture.Configuration, TestContext.Current.CancellationToken);
            fixture.Configuration[WorkspaceFixture.ConnectionKey(0)] = fixture.Connection(1);
            await using AsyncServiceScope unchanged = WorkspaceFixture.Scope(provider, workspaces[0]);
            var database = unchanged.ServiceProvider.GetRequiredService<ShutterSpoolDbContext>();
            Assert.Equal(workspaces[0].Id, (await database.WorkspaceIdentities.SingleAsync(TestContext.Current.CancellationToken)).Id);
        }
        await using ServiceProvider restarted = fixture.Services();
        await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() => restarted.InitializeShutterSpoolAsync(fixture.Configuration, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Restart_accepts_relocated_matching_storage_and_database_endpoint_but_rejects_a_different_workspace_marker()
    {
        await using var fixture = await WorkspaceFixture.CreateAsync();
        await fixture.ProvisionAsync();
        WorkspaceDefinition[] original = await fixture.RegistryAsync();
        string restored = original[0].StorageRoot + "-restored";
        Directory.Move(original[0].StorageRoot, restored);
        try
        {
            fixture.Configuration[$"ShutterSpool:Workspaces:Definitions:{original[0].Name}:StorageRoot"] = restored;
            foreach (string key in new[] { "ConnectionStrings:shutterspool-control", WorkspaceFixture.ConnectionKey(0), WorkspaceFixture.ConnectionKey(1) })
                fixture.Configuration[key] = new NpgsqlConnectionStringBuilder(fixture.Configuration[key]) { Host = "localhost" }.ConnectionString;
            await using (ServiceProvider restarted = fixture.Services())
            {
                await restarted.InitializeShutterSpoolAsync(fixture.Configuration, TestContext.Current.CancellationToken);
                await using var control = restarted.CreateAsyncScope();
                WorkspaceDefinition relocated = (await control.ServiceProvider.GetRequiredService<IWorkspaceRegistry>().ListReadyAsync(TestContext.Current.CancellationToken))[0];
                Assert.Equal(original[0].Id, relocated.Id);
                Assert.Equal(restored, relocated.StorageRoot);
                await using var tenant = WorkspaceFixture.Scope(restarted, relocated);
                ShutterSpoolDbContext database = tenant.ServiceProvider.GetRequiredService<ShutterSpoolDbContext>();
                Assert.Equal("localhost", new NpgsqlConnectionStringBuilder(database.Database.GetConnectionString()).Host);
                Assert.Equal(original[0].Id, (await database.WorkspaceIdentities.SingleAsync(TestContext.Current.CancellationToken)).Id);
            }
            fixture.Configuration[$"ShutterSpool:Workspaces:Definitions:{original[0].Name}:StorageRoot"] = original[1].StorageRoot;
            await using ServiceProvider swapped = fixture.Services();
            await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() => swapped.InitializeShutterSpoolAsync(fixture.Configuration, TestContext.Current.CancellationToken));
        }
        finally { Directory.Move(restored, original[0].StorageRoot); }
    }

    [Fact]
    public async Task Name_case_retries_preserve_generated_identity_and_nested_configuration_names_are_rejected()
    {
        await using var fixture = await WorkspaceFixture.CreateAsync();
        await fixture.ProvisionAsync();
        WorkspaceDefinition[] before = await fixture.RegistryAsync();
        await WorkspaceOperator.RunAsync(["--workspace-provision", "STUDIO0"], fixture.Configuration, TestContext.Current.CancellationToken);
        Assert.Equal(before, await fixture.RegistryAsync());
        await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() => WorkspaceOperator.RunAsync(["--workspace-provision", "studio0:child"], fixture.Configuration, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Concurrent_tenant_admission_cannot_borrow_another_workspaces_unused_quota()
    {
        await using var fixture = await WorkspaceFixture.CreateAsync();
        await fixture.ProvisionAsync();
        await using ServiceProvider provider = fixture.Services();
        await provider.InitializeShutterSpoolAsync(fixture.Configuration, TestContext.Current.CancellationToken);
        WorkspaceDefinition[] workspaces = await fixture.RegistryAsync();
        await using AsyncServiceScope first = WorkspaceFixture.Scope(provider, workspaces[0]);
        await using AsyncServiceScope second = WorkspaceFixture.Scope(provider, workspaces[1]);
        ISpoolQuotaStore a = first.ServiceProvider.GetRequiredService<ISpoolQuotaStore>();
        ISpoolQuotaStore b = second.ServiceProvider.GetRequiredService<ISpoolQuotaStore>();
        bool[] admitted = await Task.WhenAll(
            a.TryReserveAsync(new(Guid.NewGuid(), Guid.NewGuid(), 1_000_000, 0, ["spool/first"], 1_000_000), TestContext.Current.CancellationToken),
            b.TryReserveAsync(new(Guid.NewGuid(), Guid.NewGuid(), 1_000, 0, ["spool/second"], 1_000), TestContext.Current.CancellationToken));
        Assert.Equal(new[] { true, true }, admitted);
        Assert.False(await a.TryReserveAsync(new(Guid.NewGuid(), Guid.NewGuid(), 1, 0, ["spool/extra"], 1), TestContext.Current.CancellationToken));
        Assert.Equal(1_000_000, (await a.GetSnapshotAsync(TestContext.Current.CancellationToken)).ReservedBytes);
        Assert.Equal(1_000, (await b.GetSnapshotAsync(TestContext.Current.CancellationToken)).ReservedBytes);
    }

    [Fact]
    public async Task Actual_metadata_worker_rotates_busy_tenants_skips_offline_tenants_and_resumes_durable_work_without_signals()
    {
        await using var fixture = await WorkspaceFixture.CreateAsync();
        await fixture.ProvisionAsync();
        await using ServiceProvider provider = fixture.Services();
        await provider.InitializeShutterSpoolAsync(fixture.Configuration, TestContext.Current.CancellationToken);
        WorkspaceDefinition[] workspaces = await fixture.RegistryAsync();
        Guid sourceId = Guid.NewGuid();
        byte[] jpeg = [0xff, 0xd8, 0xff, 0xe0, 0, 2, 0xff, 0xd9];
        for (int index = 0; index < 2; index++)
        {
            await using AsyncServiceScope scope = WorkspaceFixture.Scope(provider, workspaces[index]);
            var database = scope.ServiceProvider.GetRequiredService<ShutterSpoolDbContext>();
            database.Sources.Add(new() { Id = sourceId, Name = "Synthetic worker camera" });
            await database.SaveChangesAsync(TestContext.Current.CancellationToken);
            for (int item = 0; item < (index == 0 ? 12 : 1); item++)
                await scope.ServiceProvider.GetRequiredService<IngestService>().AcceptAsync(new(sourceId, $"synthetic-{item}.jpg",
                    new MemoryStream(jpeg), jpeg.Length), TestContext.Current.CancellationToken);
        }
        await RunUntilAsync(workspaces[1], 1);
        int processedA = await CompletedAsync(workspaces[0], TestContext.Current.CancellationToken);
        Assert.InRange(processedA, 1, 11);
        await using (AsyncServiceScope scope = WorkspaceFixture.Scope(provider, workspaces[1]))
            await scope.ServiceProvider.GetRequiredService<IngestService>().AcceptAsync(new(sourceId, "second.jpg",
                new MemoryStream(jpeg), jpeg.Length), TestContext.Current.CancellationToken);
        string connectionKey = WorkspaceFixture.ConnectionKey(0);
        string original = fixture.Configuration[connectionKey]!;
        await fixture.SetDatabaseAvailableAsync(1, false);
        try { await RunUntilAsync(workspaces[1], 2); }
        finally { await fixture.SetDatabaseAvailableAsync(1, true); }
        await RunUntilAsync(workspaces[0], processedA + 1);
        for (int index = 0; index < 2; index++)
        {
            await using AsyncServiceScope scope = WorkspaceFixture.Scope(provider, workspaces[index]);
            AssetEntity[] originals = await scope.ServiceProvider.GetRequiredService<ShutterSpoolDbContext>().Assets.ToArrayAsync(TestContext.Current.CancellationToken);
            Assert.Equal(index == 0 ? 12 : 2, originals.Length);
            Assert.All(originals, asset => { Assert.Equal(sourceId, asset.SourceId); Assert.Equal("Spooled", asset.State); });
        }

        async Task<int> CompletedAsync(WorkspaceDefinition workspace, CancellationToken token)
        {
            await using AsyncServiceScope scope = WorkspaceFixture.Scope(provider, workspace);
            return await scope.ServiceProvider.GetRequiredService<ShutterSpoolDbContext>().Assets.CountAsync(asset => asset.MetadataState == "Partial", token);
        }
        async Task RunUntilAsync(WorkspaceDefinition watched, int count)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(15));
            using var worker = new MetadataWorker(provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<MetadataWorker>.Instance);
            await worker.StartAsync(deadline.Token);
            try
            {
                while (await CompletedAsync(watched, deadline.Token) < count) await Task.Delay(50, deadline.Token);
            }
            finally { await worker.StopAsync(CancellationToken.None); }
        }
    }

    private static byte[] Read(Stream stream) { using var output = new MemoryStream(); stream.CopyTo(output); return output.ToArray(); }
    private sealed class Nonseekable(byte[] bytes) : MemoryStream(bytes) { public override bool CanSeek => false; }

    internal sealed class WorkspaceFixture : IAsyncDisposable
    {
        private readonly ArchitectureTestDatabase[] databases;
        private readonly string[] roles;
        private readonly string adminConnection;
        public IConfiguration Configuration { get; }
        private WorkspaceFixture(ArchitectureTestDatabase[] databases, string[] roles, string adminConnection, IConfiguration configuration)
        { this.databases = databases; this.roles = roles; this.adminConnection = adminConnection; Configuration = configuration; }

        public static async Task<WorkspaceFixture> CreateAsync(int workspaceCount = 2)
        {
            var databases = new List<ArchitectureTestDatabase>();
            var createdRoles = new List<string>();
            string[] roles = Enumerable.Range(0, workspaceCount + 1).Select(_ => "ws_" + Guid.NewGuid().ToString("N")).ToArray();
            string admin = Environment.GetEnvironmentVariable("SHUTTERSPOOL_INGEST_TEST_CONNECTION")!;
            try
            {
                for (int index = 0; index < roles.Length; index++) databases.Add(await ArchitectureTestDatabase.CreateAsync());
                var values = new Dictionary<string, string?>
                {
                    ["ShutterSpool:Workspaces:UsableCapacityBytes"] = "2000000",
                    ["ShutterSpool:Security:Authority"] = "https://identity.example",
                    ["ShutterSpool:Security:EncryptionKey"] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)),
                    ["ShutterSpool:Spool:ReservedBytes"] = "0",
                };
                await using var connection = new NpgsqlConnection(admin);
                await connection.OpenAsync(TestContext.Current.CancellationToken);
                for (int index = 0; index < databases.Count; index++)
                {
                    string password = Guid.NewGuid().ToString("N");
                    await using var create = new NpgsqlCommand($"CREATE ROLE \"{roles[index]}\" LOGIN PASSWORD '{password}'", connection);
                    await create.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
                    createdRoles.Add(roles[index]);
                    await using var db = new ShutterSpoolDbContext(databases[index].Options);
                    var target = new NpgsqlConnectionStringBuilder(db.Database.GetConnectionString());
                    await using var restrict = new NpgsqlCommand($"REVOKE CONNECT,TEMPORARY ON DATABASE \"{target.Database}\" FROM PUBLIC; GRANT CONNECT ON DATABASE \"{target.Database}\" TO \"{roles[index]}\"", connection);
                    await restrict.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
                    string prefix = index == 0 ? "ConnectionStrings:shutterspool-control" : $"ConnectionStrings:Workspaces:studio{index - 1}:Runtime";
                    values[index == 0 ? prefix + "-migration" : $"ConnectionStrings:Workspaces:studio{index - 1}:Migration"] = target.ConnectionString;
                    target.Username = roles[index]; target.Password = password;
                    values[prefix] = target.ConnectionString;
                    Directory.CreateDirectory(databases[index].SpoolRoot);
                }
                var fixture = new WorkspaceFixture([.. databases], roles, admin, new ConfigurationBuilder().AddInMemoryCollection(values).Build());
                for (int index = 0; index < workspaceCount; index++)
                {
                    string prefix = $"ShutterSpool:Workspaces:Definitions:{WorkspaceFixture.WorkspaceName(index)}:";
                    fixture.Configuration[prefix + "StorageRoot"] = databases[index + 1].SpoolRoot;
                    fixture.Configuration[prefix + "AllocatedBytes"] = "1000000";
                    fixture.Configuration[prefix + "OwnerIssuer"] = "https://identity.example";
                    fixture.Configuration[prefix + "OwnerSubject"] = "studio" + index;
                    fixture.Configuration[prefix + "SetupOperatorIdentity"] = "synthetic-setup-operator";
                }
                return fixture;
            }
            catch
            {
                // Cleanup must not mask the setup failure or stop at one failed resource.
                foreach (ArchitectureTestDatabase database in databases)
                {
                    try { await database.DisposeAsync(); }
                    catch (Exception) { }
                }
                try
                {
                    await using var connection = new NpgsqlConnection(admin);
                    await connection.OpenAsync(CancellationToken.None);
                    foreach (string role in createdRoles)
                    {
                        try
                        {
                            await using var drop = new NpgsqlCommand($"DROP ROLE \"{role}\"", connection);
                            await drop.ExecuteNonQueryAsync(CancellationToken.None);
                        }
                        catch (Exception) { }
                    }
                }
                catch (Exception) { }
                throw;
            }
        }
        public async Task ProvisionAsync()
        {
            await WorkspaceOperator.RunAsync(["--workspace-control-init"], Configuration, TestContext.Current.CancellationToken);
            for (int index = 0; index < databases.Length - 1; index++)
                await WorkspaceOperator.RunAsync(["--workspace-provision", WorkspaceName(index)], Configuration, TestContext.Current.CancellationToken);
        }
        public ArchitectureTestDatabase Database(int index) => databases[index + 1];
        public static string WorkspaceName(int index) => "studio" + index;
        public static string ConnectionKey(int index) => $"ConnectionStrings:Workspaces:{WorkspaceName(index)}:Runtime";
        public string Connection(int index) => Configuration[ConnectionKey(index)]!;
        public Task ProvisionWorkspaceAsync(int index) => WorkspaceOperator.RunAsync(["--workspace-provision", WorkspaceName(index)], Configuration, TestContext.Current.CancellationToken);
        public async Task<WorkspaceDefinition[]> RegistryAsync()
        {
            await using ServiceProvider provider = Services();
            await using AsyncServiceScope scope = provider.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<IWorkspaceRegistry>().ListReadyAsync(TestContext.Current.CancellationToken);
        }
        public ServiceProvider Services() => new ServiceCollection().AddLogging().AddShutterSpoolInfrastructure(Configuration).BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        public static AsyncServiceScope Scope(IServiceProvider provider, WorkspaceDefinition workspace)
        { AsyncServiceScope scope = provider.CreateAsyncScope(); scope.ServiceProvider.GetRequiredService<WorkspaceContext>().Bind(workspace); return scope; }
        public ShutterSpoolDbContext MigrationDatabase(int index) => new(databases[index + 1].Options);
        public WorkspaceControlDbContext ControlMigrationDatabase() =>
            WorkspaceControlDbContext.Create(Configuration.GetConnectionString("shutterspool-control-migration")!);
        public async Task SetDatabaseAvailableAsync(int index, bool available)
        {
            await using var connection = new NpgsqlConnection(adminConnection);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            string target = index == 0 ? Configuration.GetConnectionString("shutterspool-control")! : Connection(index - 1);
            string database = new NpgsqlConnectionStringBuilder(target).Database!;
            string privilege = available ? "GRANT CONNECT" : "REVOKE CONNECT";
            string direction = available ? "TO" : "FROM";
            await using var permission = new NpgsqlCommand($"{privilege} ON DATABASE \"{database}\" {direction} \"{roles[index]}\"", connection);
            await permission.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            if (!available)
            {
                await using var terminate = new NpgsqlCommand("SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname=@database AND usename=@role", connection);
                terminate.Parameters.AddWithValue("database", database);
                terminate.Parameters.AddWithValue("role", roles[index]);
                await terminate.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            }
            NpgsqlConnection.ClearAllPools();
        }
        public async ValueTask DisposeAsync()
        {
            foreach (ArchitectureTestDatabase database in databases) await database.DisposeAsync();
            await using var connection = new NpgsqlConnection(adminConnection);
            await connection.OpenAsync(CancellationToken.None);
            foreach (string role in roles)
            {
                await using var drop = new NpgsqlCommand($"DROP ROLE \"{role}\"", connection);
                await drop.ExecuteNonQueryAsync(CancellationToken.None);
            }
        }
    }
}
