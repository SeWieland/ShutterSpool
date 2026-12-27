using ShutterSpool.Domain.Security;
using ShutterSpool.Infrastructure.Composition;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Options;
using Npgsql;
using ShutterSpool.Application.Security;
using ShutterSpool.Infrastructure.Security;
using ShutterSpool.Infrastructure.Persistence;
using ShutterSpool.Domain.Sources;
using Xunit.Sdk;

namespace ShutterSpool.IntegrationTests;

public sealed class ArchitectureDatabaseTests
{
    [Fact]
    public void Current_model_matches_the_saved_migration_snapshot()
    {
        var options = new DbContextOptionsBuilder<ShutterSpoolDbContext>()
            .UseNpgsql("Host=localhost;Database=shutterspool_model_check;Username=unused;Password=unused")
            .Options;
        using var database = new ShutterSpoolDbContext(options);
        IDesignTimeModel current = database.GetService<IDesignTimeModel>();
        IMigrationsAssembly assembly = database.GetService<IMigrationsAssembly>();
        IMigrationsModelDiffer differ = database.GetService<IMigrationsModelDiffer>();
        IModel snapshot = database.GetService<IModelRuntimeInitializer>().Initialize(assembly.ModelSnapshot!.Model, designTime: true);
        string[] differences = [.. differ.GetDifferences(snapshot.GetRelationalModel(), current.Model.GetRelationalModel()).Select(operation => operation.ToString() ?? operation.GetType().Name)];
        Assert.True(differences.Length == 0, string.Join(Environment.NewLine, differences));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Release_waits_for_routing_before_locking_capture(bool automatic)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        CancellationToken token = deadline.Token;
        await using var fixture = await ArchitectureTestDatabase.CreateAsync();
        await using var gate = new ShutterSpoolDbContext(fixture.Options);
        await new DatabaseInitializer(gate).InitializeAsync(fixture.SpoolRoot, cancellationToken: token);
        Guid id = Guid.NewGuid();
        gate.Captures.Add(new CaptureEntity { Id = id, SourceId = Guid.NewGuid(), NormalizedStem = "synthetic", ReleaseDueAt = DateTimeOffset.UtcNow.AddMinutes(-1) });
        await gate.SaveChangesAsync(token);
        await using var transaction = await gate.Database.BeginTransactionAsync(token);
        await gate.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtextextended('shutterspool-routing', 0))", token);
        await using var releaseContext = new ShutterSpoolDbContext(fixture.Options);
        var release = new EfCaptureCurationStore(releaseContext, TimeProvider.System);
        Task pending = automatic ? release.ReleaseDueOneAsync(DateTimeOffset.UtcNow, token) : release.ReleaseNowAsync(id, 0, token);
        try
        {
            while (!await gate.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT 1 FROM pg_locks WHERE locktype = 'advisory' AND NOT granted
                    AND database = (SELECT oid FROM pg_database WHERE datname = current_database())) AS "Value"
                """).SingleAsync(token))
                await Task.Delay(20, token);
            // This fails with lock_not_available if release took the Capture row first.
            await gate.Database.ExecuteSqlAsync($"SELECT 1 FROM captures WHERE \"Id\" = {id} FOR UPDATE NOWAIT", token);
        }
        finally
        {
            await transaction.RollbackAsync(CancellationToken.None);
            await pending;
        }
    }

    [Fact]
    public async Task Fresh_install_initializes_one_history_and_restart_keeps_originals()
    {
        await using var fixture = await ArchitectureTestDatabase.CreateAsync();
        await using var database = new ShutterSpoolDbContext(fixture.Options);
        await new DatabaseInitializer(database).InitializeAsync(fixture.SpoolRoot, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("20261025211318_InitialCreate", database.Database.GetMigrations().First());
        Assert.EndsWith("_CameraInitialUploadPreference", database.Database.GetMigrations().Last(), StringComparison.Ordinal);
        Assert.Equal(9, database.Database.GetMigrations().Count());
        Assert.Equal(database.Database.GetMigrations(), await database.Database.GetAppliedMigrationsAsync(TestContext.Current.CancellationToken));
        Assert.False(database.Database.HasPendingModelChanges());
        Assert.Null(database.Model.FindEntityType("ShutterSpool.Infrastructure.Persistence.WorkspaceInvitationRecipientEntity"));
        var invitations = database.Model.FindEntityType(typeof(WorkspaceInvitationEntity))!;
        Assert.Empty(invitations.GetForeignKeys());
        Assert.Contains(invitations.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(property => property.Name).SequenceEqual(["RecipientIssuer", "RecipientSubject"]));
        Directory.CreateDirectory(fixture.SpoolRoot);
        string original = Path.Combine(fixture.SpoolRoot, "synthetic-original");
        await File.WriteAllBytesAsync(original, [1, 2, 3], TestContext.Current.CancellationToken);
        await new DatabaseInitializer(database).InitializeAsync(fixture.SpoolRoot, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(original, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Workspace_role_upgrade_preserves_existing_grants_media_and_originals_with_released_only_default()
    {
        await using var fixture = await ArchitectureTestDatabase.CreateAsync();
        await using var database = new ShutterSpoolDbContext(fixture.Options);
        CancellationToken token = TestContext.Current.CancellationToken;
        await database.GetService<IMigrator>().MigrateAsync("20261025211318_InitialCreate", token);
        Guid active = Guid.NewGuid(), inactive = Guid.NewGuid(), capture = Guid.NewGuid();
        await database.Database.ExecuteSqlAsync($"INSERT INTO authorization_grants (\"Id\",\"Issuer\",\"Subject\",\"IsActive\",\"IsBootstrap\") VALUES ({active},'https://issuer.test','existing',true,true),({inactive},'https://issuer.test','removed',false,false)", token);
        database.Captures.Add(new() { Id = capture, SourceId = Guid.NewGuid(), NormalizedStem = "existing-synthetic" });
        await database.SaveChangesAsync(token);
        Directory.CreateDirectory(fixture.SpoolRoot);
        string original = Path.Combine(fixture.SpoolRoot, "existing-synthetic-original");
        await File.WriteAllBytesAsync(original, [5, 8, 13], token);
        await new DatabaseInitializer(database).InitializeAsync(fixture.SpoolRoot, cancellationToken: token);
        AuthorizationGrant[] grants = await database.AuthorizationGrants.AsNoTracking().ToArrayAsync(token);
        Assert.All(grants, item => Assert.Equal(WorkspaceRole.Owner, item.Role));
        Assert.All(grants, item => Assert.Null(item.DisplayName));
        Assert.True(await database.Database.SqlQuery<bool>($"""
            SELECT column_default IS NULL AS "Value" FROM information_schema.columns
            WHERE table_schema = 'public' AND table_name = 'authorization_grants' AND column_name = 'Role'
            """).SingleAsync(token));
        Assert.True(Assert.Single(grants, item => item.Id == active).IsActive);
        Assert.False(Assert.Single(grants, item => item.Id == inactive).IsActive);
        Assert.Equal("existing-synthetic", (await database.Captures.SingleAsync(item => item.Id == capture, token)).NormalizedStem);
        Assert.Equal(new byte[] { 5, 8, 13 }, await File.ReadAllBytesAsync(original, token));
        var policy = await database.Set<WorkspaceViewerPolicyEntity>().SingleAsync(token);
        Assert.False(policy.IncludeUnreleased);
        Assert.False(policy.AllowViewerJpegDownloadsAndSharing);
        Assert.Equal(0, policy.Revision);
        Assert.Equal(database.Database.GetMigrations(), await database.Database.GetAppliedMigrationsAsync(token));
    }

    [Fact]
    public async Task Roster_profile_migration_backfills_only_proven_first_grants_and_preserves_permissions()
    {
        await using var fixture = await ArchitectureTestDatabase.CreateAsync();
        await using var database = new ShutterSpoolDbContext(fixture.Options);
        CancellationToken token = TestContext.Current.CancellationToken;
        var migrator = database.GetService<IMigrator>();
        await migrator.MigrateAsync("20261208215817_WorkspaceCameraUploadPreferences", token);

        Guid bootstrap = Guid.NewGuid(), rejoined = Guid.NewGuid(), unknown = Guid.NewGuid();
        DateTimeOffset opened = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
        DateTimeOffset joined = opened.AddHours(1);
        await database.Database.ExecuteSqlAsync($"""
            INSERT INTO authorization_grants ("Id", "Issuer", "Subject", "Role", "IsActive", "IsBootstrap", "Revision", "DisplayName")
            VALUES ({bootstrap}, 'https://issuer.test', 'owner', 'Owner', true, true, 0, 'Studio owner'),
                ({rejoined}, 'https://issuer.test', 'curator', 'Curator', true, false, 4, 'Studio curator'),
                ({unknown}, 'https://issuer.test', 'viewer', 'Viewer', false, false, 2, NULL)
            """, token);
        database.Set<WorkspaceAccessOperationEntity>().AddRange(
            Operation("operator-setup", bootstrap, opened, """{"Target":null}""", $$$"""{"Target":{"Id":"{{{bootstrap}}}"}}"""),
            Operation("invitation-accept", Guid.NewGuid(), joined,
                """{"Membership":null}""", $$$"""{"Membership":{"Id":"{{{rejoined}}}"}}"""),
            Operation("invitation-accept", Guid.NewGuid(), joined.AddDays(1),
                $$$"""{"Membership":{"Id":"{{{rejoined}}}","IsActive":false}}""", $$$"""{"Membership":{"Id":"{{{rejoined}}}"}}"""),
            Operation("invitation-accept", Guid.NewGuid(), joined.AddDays(1),
                $$$"""{"Membership":{"Id":"{{{unknown}}}","IsActive":false}}""", $$$"""{"Membership":{"Id":"{{{unknown}}}"}}"""));
        await database.SaveChangesAsync(token);
        await migrator.MigrateAsync(cancellationToken: token);

        var roster = (await new EfAccessGrantStore(database).ListRosterAsync(token)).ToDictionary(item => item.Membership.Id);
        Assert.Equal(opened, roster[bootstrap].JoinedAt);
        Assert.Equal(joined, roster[rejoined].JoinedAt);
        Assert.Null(roster[unknown].JoinedAt);
        Assert.Equal(new WorkspaceMembership(rejoined, "https://issuer.test", "curator", WorkspaceRole.Curator, 4, true, "Studio curator"),
            roster[rejoined].Membership);
        Assert.False(roster[unknown].Membership.IsActive);
        Assert.All(roster.Values, item => Assert.Null(item.VerifiedEmail));

        static WorkspaceAccessOperationEntity Operation(string kind, Guid target, DateTimeOffset recordedAt, string before, string after) =>
            new()
            {
                Id = Guid.NewGuid(), Kind = kind, TargetId = target, RecordedAt = recordedAt, ActorIssuer = "https://issuer.test",
                ActorSubject = "synthetic", Request = "{}", Result = """{"Status":"applied"}""", BeforeState = before, AfterState = after,
            };
    }

    [Fact]
    public async Task Camera_preferences_migration_preserves_existing_quota_and_uses_deployment_defaults()
    {
        await using var fixture = await ArchitectureTestDatabase.CreateAsync();
        await using var database = new ShutterSpoolDbContext(fixture.Options);
        var token = TestContext.Current.CancellationToken;
        var migrator = database.GetService<IMigrator>();
        await migrator.MigrateAsync("20261204231951_WorkspaceRecoveryAndInvitationTerms", token);
        await database.Database.ExecuteSqlRawAsync("""
            UPDATE spool_quota_settings SET "Revision" = 8, "IsActive" = true, "QuotaBytes" = 1000,
                "HighWatermarkBytes" = 900, "RecoveryTargetBytes" = 700 WHERE "Id" = 1
            """, token);
        await migrator.MigrateAsync(cancellationToken: token);
        var quota = await new EfSpoolQuotaStore(database, null!, TimeProvider.System).GetSettingsAsync(token);
        Assert.Equal(8, quota.Revision);
        Assert.True(quota.IsActive);
        Assert.Equal(1000, quota.QuotaBytes);
        Assert.Equal(900, quota.HighWatermarkBytes);
        Assert.Equal(700, quota.RecoveryTargetBytes);
        Assert.Null(quota.CameraUploads);
        var deployment = new Server.Hosting.CameraIngressSettings();
        Assert.Equal(16, deployment.Defaults.MaximumConcurrentTransfers);
        var effective = deployment.Resolve(quota, 2000);
        Assert.Equal(1000, effective.MaximumUploadBytes);
        Assert.Equal(1000, effective.InitialUploadBytes);
        Assert.Equal(1, effective.MaximumConcurrentTransfers);
    }

    [Fact]
    public async Task Camera_start_preference_migration_preserves_existing_settings_and_defaults_the_new_value()
    {
        await using var fixture = await ArchitectureTestDatabase.CreateAsync();
        await using var database = new ShutterSpoolDbContext(fixture.Options);
        var token = TestContext.Current.CancellationToken;
        var migrator = database.GetService<IMigrator>();
        await migrator.MigrateAsync("20261213194454_WorkspaceRosterProfile", token);
        await database.Database.ExecuteSqlRawAsync("""
            UPDATE spool_quota_settings SET "Revision" = 8, "IsActive" = true, "QuotaBytes" = 1000000000,
                "HighWatermarkBytes" = 900000000, "RecoveryTargetBytes" = 700000000,
                "CameraMaximumUploadBytes" = 512000000, "CameraMaximumConcurrentTransfers" = 4 WHERE "Id" = 1
            """, token);
        await migrator.MigrateAsync(cancellationToken: token);
        var store = new EfSpoolQuotaStore(database, null!, TimeProvider.System);
        var saved = await store.GetSettingsAsync(token);
        Assert.Equal(8, saved.Revision);
        Assert.True(saved.IsActive);
        Assert.Equal(1000000000, saved.QuotaBytes);
        Assert.Equal(900000000, saved.HighWatermarkBytes);
        Assert.Equal(700000000, saved.RecoveryTargetBytes);
        Assert.Equal(new ShutterSpool.Application.Retention.CameraUploadPreferences(512000000, 4, 64L * 1024 * 1024), saved.CameraUploads);
        var changed = saved with { CameraUploads = saved.CameraUploads! with { InitialUploadBytes = 16000000 } };
        Assert.NotNull(await store.UpdateSettingsAsync(saved.Revision, changed, token));
        Assert.Equal(changed.CameraUploads, (await store.GetSettingsAsync(token)).CameraUploads);
    }

    [Fact]
    public async Task Viewer_jpeg_migration_preserves_existing_visibility_and_legacy_policy_replay()
    {
        await using var fixture = await ArchitectureTestDatabase.CreateAsync();
        await using var database = new ShutterSpoolDbContext(fixture.Options);
        CancellationToken token = TestContext.Current.CancellationToken;
        var migrator = database.GetService<IMigrator>();
        await migrator.MigrateAsync("20261030084029_WorkspaceInvitations", token);
        Guid operation = Guid.NewGuid();
        const string issuer = "https://issuer.test", subject = "owner";
        const string kind = nameof(AccessChangeKind.ViewerPolicy);
        string request = $$"""{"OperationId":"{{operation}}","ActorIssuer":"{{issuer}}","ActorSubject":"{{subject}}","TargetId":"{{Guid.Empty}}","ExpectedRevision":0,"Kind":4,"Role":null,"Confirmed":false,"IncludeUnreleased":true}""";
        string result = $$$"""{"OperationId":"{{{operation}}}","Status":"applied","Membership":null,"ViewerPolicy":{"IncludeUnreleased":true,"Revision":1}}""";
        await database.Database.ExecuteSqlAsync($"""
            UPDATE workspace_viewer_policy SET "IncludeUnreleased" = true, "Revision" = 1;
            INSERT INTO workspace_access_operations ("Id", "ActorIssuer", "ActorSubject", "Kind", "TargetId", "RecordedAt", "Request", "Result")
            VALUES ({operation}, {issuer}, {subject}, {kind}, {Guid.Empty}, now(), {request}, {result});
            """, token);
        await migrator.MigrateAsync(cancellationToken: token);

        var store = new EfAccessGrantStore(database);
        WorkspaceViewerPolicy current = await store.GetViewerPolicyAsync(token);
        Assert.True(current.IncludeUnreleased);
        Assert.False(current.AllowViewerJpegDownloadsAndSharing);
        Assert.Equal(1, current.Revision);
        AccessChangeResult replay = await store.ChangeAsync(new(operation, issuer, subject, Guid.Empty, 0,
            AccessChangeKind.ViewerPolicy, IncludeUnreleased: true), token);
        Assert.True(replay.WasReplayed());
        Assert.Equal(current, replay.ViewerPolicy);
    }

    [Fact]
    public async Task Offline_unlock_migration_preserves_preceding_policy_and_legacy_operation_replay()
    {
        await using var fixture = await ArchitectureTestDatabase.CreateAsync();
        await using var database = new ShutterSpoolDbContext(fixture.Options);
        CancellationToken token = TestContext.Current.CancellationToken;
        var migrator = database.GetService<IMigrator>();
        await migrator.MigrateAsync("20261201221920_ViewerJpegDownloads", token);
        Guid operation = Guid.NewGuid();
        const string issuer = "https://issuer.test", subject = "owner";
        const string kind = nameof(AccessChangeKind.ViewerPolicy);
        string request = $$"""{"OperationId":"{{operation}}","ActorIssuer":"{{issuer}}","ActorSubject":"{{subject}}","TargetId":"{{Guid.Empty}}","ExpectedRevision":6,"Kind":4,"Role":null,"Confirmed":false,"IncludeUnreleased":true,"AllowViewerJpegDownloadsAndSharing":true}""";
        string result = $$$"""{"OperationId":"{{{operation}}}","Status":"applied","Membership":null,"ViewerPolicy":{"IncludeUnreleased":true,"Revision":7,"AllowViewerJpegDownloadsAndSharing":true}}""";
        await database.Database.ExecuteSqlAsync($"""
            UPDATE workspace_viewer_policy SET "IncludeUnreleased" = true, "AllowViewerJpegDownloadsAndSharing" = true, "Revision" = 7;
            INSERT INTO workspace_access_operations ("Id", "ActorIssuer", "ActorSubject", "Kind", "TargetId", "RecordedAt", "Request", "Result")
            VALUES ({operation}, {issuer}, {subject}, {kind}, {Guid.Empty}, now(), {request}, {result});
            """, token);
        await migrator.MigrateAsync(cancellationToken: token);

        var store = new EfAccessGrantStore(database);
        WorkspaceViewerPolicy expected = new(IncludeUnreleased: true, Revision: 7,
            AllowViewerJpegDownloadsAndSharing: true, RequireDeviceUnlockForOfflineBrowsing: false);
        Assert.Equal(expected, await store.GetViewerPolicyAsync(token));
        var replay = await store.ChangeAsync(new(operation, issuer, subject, Guid.Empty, 6, AccessChangeKind.ViewerPolicy,
            IncludeUnreleased: true, AllowViewerJpegDownloadsAndSharing: true), token);
        Assert.True(replay.WasReplayed());
        Assert.Equal(expected, replay.ViewerPolicy);
    }

    [Fact]
    public async Task Concurrent_operator_provisioning_preserves_one_identity_owner_and_setup_audit()
    {
        await using var fixture = await WorkspaceTenancyPostgresTests.WorkspaceFixture.CreateAsync(workspaceCount: 1);
        CancellationToken token = TestContext.Current.CancellationToken;
        await WorkspaceOperator.RunAsync(["--workspace-control-init"], fixture.Configuration, token);
        await Task.WhenAll(fixture.ProvisionWorkspaceAsync(0), fixture.ProvisionWorkspaceAsync(0));
        var workspace = Assert.Single(await fixture.RegistryAsync());
        await using var database = fixture.MigrationDatabase(0);
        WorkspaceIdentityEntity identity = Assert.Single(await database.WorkspaceIdentities.ToArrayAsync(token));
        AuthorizationGrant owner = Assert.Single(await database.AuthorizationGrants.ToArrayAsync(token));
        WorkspaceAccessOperationEntity audit = Assert.Single(await database.Set<WorkspaceAccessOperationEntity>().ToArrayAsync(token));
        Assert.Equal(workspace.Id, identity.Id);
        Assert.True(identity.BootstrapComplete);
        Assert.Equal(identity.OperationId, audit.Id);
        Assert.Equal(owner.Id, audit.TargetId);
        Assert.Equal("operator-setup", audit.Kind);
        Assert.True((await database.SpoolQuotaSettings.SingleAsync(token)).IsActive);
        Assert.Equal(database.Database.GetMigrations(), await database.Database.GetAppliedMigrationsAsync(token));
    }

    [Fact]
    public async Task Packaged_startup_rejects_an_encryption_key_that_cannot_open_saved_credentials()
    {
        await using var fixture = await ArchitectureTestDatabase.CreateAsync();
        await using var database = new ShutterSpoolDbContext(fixture.Options);
        var initializer = new DatabaseInitializer(database);
        CancellationToken token = TestContext.Current.CancellationToken;
        await initializer.InitializeAsync(fixture.SpoolRoot, cancellationToken: token);
        var correct = new SecretProtector(Options.Create(new CredentialProtectionOptions { EncryptionKey = Convert.ToBase64String(new byte[32]) }));
        await initializer.ValidateSecretKeyAsync(correct, enroll: true, token);
        Guid destination = Guid.NewGuid();
        await database.Database.ExecuteSqlAsync($"INSERT INTO destinations (\"Id\", \"Name\", \"Kind\", \"Enabled\") VALUES ({destination}, 'synthetic-key-check', 'local', true)", token);
        await database.Database.ExecuteSqlAsync($"INSERT INTO destination_credentials (\"Id\", \"DestinationId\", \"EncryptedSecret\") VALUES ({Guid.NewGuid()}, {destination}, {correct.Protect("synthetic-secret")})", token);
        var wrong = new SecretProtector(Options.Create(new CredentialProtectionOptions { EncryptionKey = Convert.ToBase64String(Enumerable.Repeat((byte)1, 32).ToArray()) }));

        await Assert.ThrowsAnyAsync<System.Security.Cryptography.CryptographicException>(() => initializer.ValidateSecretKeyAsync(wrong, cancellationToken: token));
    }

    [Fact]
    public async Task Runtime_requires_existing_key_custody_and_provisioned_marker_detects_changed_key_or_corruption()
    {
        await using var fixture = await ArchitectureTestDatabase.CreateAsync();
        await using var database = new ShutterSpoolDbContext(fixture.Options);
        var initializer = new DatabaseInitializer(database);
        CancellationToken token = TestContext.Current.CancellationToken;
        await initializer.InitializeAsync(fixture.SpoolRoot, cancellationToken: token);
        var enrolled = new SecretProtector(Options.Create(new CredentialProtectionOptions { EncryptionKey = Convert.ToBase64String(new byte[32]) }));
        var changed = new SecretProtector(Options.Create(new CredentialProtectionOptions { EncryptionKey = Convert.ToBase64String(Enumerable.Repeat((byte)1, 32).ToArray()) }));
        await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() => initializer.ValidateSecretKeyAsync(enrolled, cancellationToken: token));
        Assert.False(await HasDeploymentKeyCheckAsync(database, token));
        await initializer.ValidateSecretKeyAsync(enrolled, enroll: true, token);
        Assert.True(await HasDeploymentKeyCheckAsync(database, token));

        await Assert.ThrowsAnyAsync<System.Security.Cryptography.CryptographicException>(() => initializer.ValidateSecretKeyAsync(changed, cancellationToken: token));
        await initializer.ValidateSecretKeyAsync(enrolled, cancellationToken: token);
        string marker = await database.Database.SqlQuery<string>($"SELECT key_check AS \"Value\" FROM deployment_key_checks WHERE id = 1").SingleAsync(token);
        byte[] corrupted = Convert.FromBase64String(marker);
        corrupted[^1] ^= 1;
        string damagedMarker = Convert.ToBase64String(corrupted);
        await database.Database.ExecuteSqlAsync($"UPDATE deployment_key_checks SET key_check = {damagedMarker} WHERE id = 1", token);

        await Assert.ThrowsAnyAsync<System.Security.Cryptography.CryptographicException>(() => initializer.ValidateSecretKeyAsync(enrolled, cancellationToken: token));
    }

    private static Task<bool> HasDeploymentKeyCheckAsync(ShutterSpoolDbContext database, CancellationToken cancellationToken) =>
        database.Database.SqlQuery<bool>($"SELECT EXISTS(SELECT 1 FROM deployment_key_checks WHERE id = 1) AS \"Value\"").SingleAsync(cancellationToken);

    [Theory]
    [InlineData("20261018225415_M216SourceConnectionProfiles")]
    [InlineData("20261023010000_M212Collections")]
    [InlineData("20990101000000_UnknownSchema")]
    public async Task Historical_or_unknown_history_is_rejected_without_recovery_or_changes(string migration)
    {
        await using var fixture = await ArchitectureTestDatabase.CreateAsync();
        await using var database = new ShutterSpoolDbContext(fixture.Options);
        CancellationToken token = TestContext.Current.CancellationToken;
        await database.Database.ExecuteSqlRawAsync("""
            CREATE TABLE "__EFMigrationsHistory" ("MigrationId" varchar(150) PRIMARY KEY, "ProductVersion" varchar(32) NOT NULL);
            CREATE TABLE retained_state (id integer PRIMARY KEY, encrypted_key text NOT NULL);
            INSERT INTO retained_state VALUES (1, 'synthetic-encrypted-key');
            """, token);
        await database.Database.ExecuteSqlAsync($"INSERT INTO \"__EFMigrationsHistory\" VALUES ({migration}, '10.0.4')", token);
        Directory.CreateDirectory(fixture.SpoolRoot);
        string original = Path.Combine(fixture.SpoolRoot, "synthetic-original");
        await File.WriteAllBytesAsync(original, [4, 5, 6], token);
        bool recovered = false;

        await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() => new DatabaseInitializer(database)
            .InitializeAsync(fixture.SpoolRoot, _ => { recovered = true; return Task.CompletedTask; }, cancellationToken: token));

        Assert.False(recovered);
        Assert.Equal([migration], await database.Database.GetAppliedMigrationsAsync(token));
        Assert.Equal("synthetic-encrypted-key", await database.Database.SqlQuery<string>($"SELECT encrypted_key AS \"Value\" FROM retained_state WHERE id = 1").SingleAsync(token));
        Assert.Equal(2, await database.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_tables WHERE schemaname = 'public'").SingleAsync(token));
        Assert.Equal(new byte[] { 4, 5, 6 }, await File.ReadAllBytesAsync(original, token));
    }

    [Theory]
    [InlineData("CREATE VIEW retained_view AS SELECT 42 AS value")]
    [InlineData("CREATE SEQUENCE retained_sequence")]
    [InlineData("CREATE SCHEMA retained; CREATE TABLE retained.originals (id integer)")]
    [InlineData("CREATE SCHEMA pgdata; CREATE TABLE pgdata.originals (id integer)")]
    public async Task Unversioned_database_objects_are_rejected_before_initialization(string sql)
    {
        await using var fixture = await ArchitectureTestDatabase.CreateAsync();
        await using var database = new ShutterSpoolDbContext(fixture.Options);
        CancellationToken token = TestContext.Current.CancellationToken;
        await database.Database.ExecuteSqlRawAsync(sql, token);

        await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() => new DatabaseInitializer(database).InitializeAsync(fixture.SpoolRoot,
            cancellationToken: token));

        Assert.False(await database.Database.SqlQuery<bool>($"SELECT to_regclass('public.\"__EFMigrationsHistory\"') IS NOT NULL AS \"Value\"").SingleAsync(token));
        Assert.False(Directory.Exists(fixture.SpoolRoot));
    }

    [Fact]
    public async Task Direct_migration_rejects_historical_state_and_downgrade_preserves_current_state()
    {
        await using var fixture = await ArchitectureTestDatabase.CreateAsync();
        await using var database = new ShutterSpoolDbContext(fixture.Options);
        CancellationToken token = TestContext.Current.CancellationToken;
        await database.GetService<IMigrator>().MigrateAsync("20261025211318_InitialCreate", token);
        await database.Database.ExecuteSqlRawAsync("UPDATE \"__EFMigrationsHistory\" SET \"MigrationId\" = '20261023010000_M212Collections'", token);

        PostgresException rejection = await Assert.ThrowsAsync<PostgresException>(() => database.Database.MigrateAsync(token));
        Assert.Equal(PostgresErrorCodes.RaiseException, rejection.SqlState);
        Assert.Equal("20261023010000_M212Collections", Assert.Single(await database.Database.GetAppliedMigrationsAsync(token)));
        Assert.Single(await database.Collections.ToListAsync(token));

        await database.Database.ExecuteSqlRawAsync("UPDATE \"__EFMigrationsHistory\" SET \"MigrationId\" = '20261025211318_InitialCreate'", token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => database.GetService<IMigrator>().MigrateAsync("0", token));
        Assert.Equal("20261025211318_InitialCreate", Assert.Single(await database.Database.GetAppliedMigrationsAsync(token)));
        Assert.Single(await database.Collections.ToListAsync(token));
    }

    [Fact]
    public async Task Initial_schema_preserves_key_custody_and_collection_constraints()
    {
        await using var fixture = await ArchitectureTestDatabase.CreateAsync();
        await using var database = new ShutterSpoolDbContext(fixture.Options);
        CancellationToken token = TestContext.Current.CancellationToken;
        await new DatabaseInitializer(database).InitializeAsync(fixture.SpoolRoot, cancellationToken: token);

        PostgresException invalidKeyId = await Assert.ThrowsAsync<PostgresException>(() => database.Database.ExecuteSqlRawAsync(
            "INSERT INTO deployment_key_checks (id, key_check) VALUES (2, 'synthetic')", token));
        Assert.Equal(PostgresErrorCodes.CheckViolation, invalidKeyId.SqlState);
        await database.Database.ExecuteSqlRawAsync("INSERT INTO deployment_key_checks (id, key_check) VALUES (1, 'synthetic')", token);
        PostgresException duplicateKey = await Assert.ThrowsAsync<PostgresException>(() => database.Database.ExecuteSqlRawAsync(
            "INSERT INTO deployment_key_checks (id, key_check) VALUES (1, 'replacement')", token));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, duplicateKey.SqlState);

        PostgresException secondBuiltIn = await Assert.ThrowsAsync<PostgresException>(() => database.Database.ExecuteSqlRawAsync("""
            INSERT INTO collections ("Id", "Name", "Path", "Identity", "Revision", "IsBuiltIn")
            VALUES ('10000000-0000-0000-0000-000000000000', 'Second', 'Second', 'SECOND', 0, true)
            """, token));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, secondBuiltIn.SqlState);
        Guid source = Guid.NewGuid();
        database.Sources.Add(new SourceEntity { Id = source, Name = "synthetic" });
        await database.SaveChangesAsync(token);
        PostgresException referencedCollection = await Assert.ThrowsAsync<PostgresException>(() => database.Database.ExecuteSqlRawAsync(
            "DELETE FROM collections", token));
        Assert.Contains(referencedCollection.SqlState, new[] { PostgresErrorCodes.RestrictViolation, PostgresErrorCodes.ForeignKeyViolation });
        Assert.Equal("FK_sources_collections_CollectionId", referencedCollection.ConstraintName);
        Assert.True(await database.Sources.AsNoTracking().AnyAsync(item => item.Id == source, token));
        Assert.True(await database.Collections.AsNoTracking().AnyAsync(item => item.IsBuiltIn, token));
    }

    [Fact]
    public async Task Fresh_install_seeds_safe_quota_and_retention_state_once()
    {
        await using var fixture = await ArchitectureTestDatabase.CreateAsync();
        await using var database = new ShutterSpoolDbContext(fixture.Options);
        CancellationToken token = TestContext.Current.CancellationToken;
        var initializer = new DatabaseInitializer(database);
        await initializer.InitializeAsync(fixture.SpoolRoot, cancellationToken: token);

        SpoolQuotaSettingsEntity settings = Assert.Single(await database.SpoolQuotaSettings.ToListAsync(token));
        Assert.False(settings.IsActive);
        Assert.False(settings.StorageMarkerAdoptionAuthorized);
        Assert.Null(settings.QuotaBytes);
        SpoolQuotaObservationEntity observation = Assert.Single(await database.SpoolQuotaObservations.ToListAsync(token));
        Assert.False(observation.IsKnown);
        Assert.Equal("not-yet-reconciled", observation.UnknownReason);
        Assert.Null(observation.StorageMarker);
        Assert.Equal("Normal", Assert.Single(await database.RetentionPressureStates.ToListAsync(token)).State);
        RetentionPolicyEntity policy = Assert.Single(await database.RetentionPolicies.ToListAsync(token));
        using var json = System.Text.Json.JsonDocument.Parse(policy.PolicyJson);
        Assert.False(json.RootElement.GetProperty("automaticRemovalEnabled").GetBoolean());
        Assert.Equal(1, policy.Revision);
        Assert.Equal(policy.PolicyJson, Assert.Single(await database.RetentionPolicyHistory.ToListAsync(token)).PolicyJson);

        settings.Revision = 4;
        await database.SaveChangesAsync(token);
        await initializer.InitializeAsync(fixture.SpoolRoot, cancellationToken: token);
        database.ChangeTracker.Clear();
        Assert.Equal(4, Assert.Single(await database.SpoolQuotaSettings.ToListAsync(token)).Revision);
        Assert.Single(await database.RetentionPolicyHistory.ToListAsync(token));
    }


    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Legacy_schema_is_rejected_before_any_new_tables_are_created(bool migrationHistory)
    {
        await using var fixture = await ArchitectureTestDatabase.CreateAsync();
        await using var database = new ShutterSpoolDbContext(fixture.Options);
        await database.Database.ExecuteSqlRawAsync("CREATE TABLE legacy_originals (id integer PRIMARY KEY)", TestContext.Current.CancellationToken);
        if (migrationHistory)
            await database.Database.ExecuteSqlRawAsync("""
                CREATE TABLE "__EFMigrationsHistory" ("MigrationId" varchar(150) PRIMARY KEY, "ProductVersion" varchar(32) NOT NULL);
                INSERT INTO "__EFMigrationsHistory" VALUES ('20260918204126_InitialIngest', '10.0.4');
                """, TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() => new DatabaseInitializer(database)
            .InitializeAsync(fixture.SpoolRoot, cancellationToken: TestContext.Current.CancellationToken));
        Assert.False(await database.Database.SqlQuery<bool>($"SELECT to_regclass('public.assets') IS NOT NULL AS \"Value\"")
            .SingleAsync(TestContext.Current.CancellationToken));
        Assert.True(await database.Database.SqlQuery<bool>($"SELECT to_regclass('public.legacy_originals') IS NOT NULL AS \"Value\"")
            .SingleAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Fresh_database_rejects_an_existing_spool_without_changing_either()
    {
        await using var fixture = await ArchitectureTestDatabase.CreateAsync();
        Directory.CreateDirectory(fixture.SpoolRoot);
        string original = Path.Combine(fixture.SpoolRoot, "synthetic-original");
        await File.WriteAllBytesAsync(original, [4, 5, 6], TestContext.Current.CancellationToken);
        await using var database = new ShutterSpoolDbContext(fixture.Options);
        await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() => new DatabaseInitializer(database)
            .InitializeAsync(fixture.SpoolRoot, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Empty(await database.Database.GetAppliedMigrationsAsync(TestContext.Current.CancellationToken));
        Assert.Equal(new byte[] { 4, 5, 6 }, await File.ReadAllBytesAsync(original, TestContext.Current.CancellationToken));
    }
}

// Each fixture owns only its randomly named database and temporary spool directory.
internal sealed class ArchitectureTestDatabase(string name, NpgsqlConnection admin, DbContextOptions<ShutterSpoolDbContext> options) : IAsyncDisposable
{
    public DbContextOptions<ShutterSpoolDbContext> Options { get; } = options;
    public string SpoolRoot { get; } = Path.Combine(Path.GetTempPath(), name);

    public static async Task<ArchitectureTestDatabase> CreateAsync()
    {
        string? connection = Environment.GetEnvironmentVariable("SHUTTERSPOOL_INGEST_TEST_CONNECTION");
        if (string.IsNullOrWhiteSpace(connection))
        {
            if (Environment.GetEnvironmentVariable("SHUTTERSPOOL_REQUIRE_POSTGRES_TESTS") == "true")
                throw new InvalidOperationException("The required PostgreSQL test connection is missing.");
            throw SkipException.ForSkip("Set SHUTTERSPOOL_INGEST_TEST_CONNECTION for PostgreSQL integration checks.");
        }
        string name = $"m004_{Guid.NewGuid():N}";
        var admin = new NpgsqlConnection(connection);
        await admin.OpenAsync(TestContext.Current.CancellationToken);
        await using var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", admin);
        await create.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        return new(name, admin, new DbContextOptionsBuilder<ShutterSpoolDbContext>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder(connection) { Database = name }.ConnectionString).Options);
    }

    public async ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", admin);
        await drop.ExecuteNonQueryAsync(CancellationToken.None);
        await admin.DisposeAsync();
        if (Directory.Exists(SpoolRoot)) Directory.Delete(SpoolRoot, recursive: true);
    }
}
