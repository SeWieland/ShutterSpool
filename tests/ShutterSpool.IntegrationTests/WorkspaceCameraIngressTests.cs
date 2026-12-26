using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Configuration;
using ShutterSpool.Application.Ingress;
using ShutterSpool.Application.Ingest;
using ShutterSpool.Application.Retention;
using ShutterSpool.Application.Sources;
using ShutterSpool.Application.Workspaces;
using ShutterSpool.Infrastructure.Persistence;
using ShutterSpool.Server.Composition;
using ShutterSpool.Server.Hosting;
using WorkspaceFixture = ShutterSpool.IntegrationTests.WorkspaceTenancyPostgresTests.WorkspaceFixture;

namespace ShutterSpool.IntegrationTests;

public sealed class WorkspaceCameraIngressTests
{
    private const string CallbackKey = "synthetic-private-camera-key-at-least-32-characters";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void Camera_upload_defaults_support_sixteen_sessions_and_two_gibibytes()
    {
        var settings = new CameraIngressSettings();
        Assert.Equal(2L * 1024 * 1024 * 1024, settings.MaximumUploadBytes);
        Assert.Equal(16, settings.Resolve(new(), null).MaximumConcurrentTransfers);
        var development = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.Development.json").Build().GetSection("ShutterSpool:CameraIngress").Get<CameraIngressSettings>();
        Assert.NotNull(development);
        Assert.Equal(512L * 1024 * 1024, development.Resolve(new(), null).MaximumUploadBytes);
    }

    [Fact]
    public void Deployment_values_initialize_preferences_but_workspace_values_override_them()
    {
        const long MiB = 1024 * 1024;
        var settings = new CameraIngressSettings
        {
            MaximumUploadBytes = 32 * MiB, MaximumConcurrentTransfers = 4, MaximumSessionsPerSource = 4,
            InitialUploadBytes = 8 * MiB, EdgeTransferCeiling = 32,
        };
        Assert.Equal(new CameraUploadPreferences(32 * MiB, 4, 8 * MiB), settings.Resolve(new(), 512 * MiB));
        var preferred = new CameraUploadPreferences(256 * MiB, 16, 16 * MiB);
        var quota = new SpoolQuotaSettings(CameraUploads: preferred);
        Assert.Equal(preferred, settings.Resolve(quota, 512 * MiB));
        Assert.Equal(new CameraUploadPreferences(128 * MiB, 8, 16 * MiB), settings.Resolve(quota, 128 * MiB));
        var edgeBound = quota with { CameraUploads = preferred with { MaximumConcurrentTransfers = 64 } };
        Assert.Equal(32, settings.Resolve(edgeBound, 512 * MiB).MaximumConcurrentTransfers);
    }

    [Theory]
    [InlineData(16, 64, 8, 64)]
    [InlineData(128, 64, 8, 64)]
    [InlineData(16, 8, 16, 8)]
    [InlineData(4, 96, 4, 96)]
    [InlineData(16, 128, 5, 100)]
    public async Task Camera_admission_limits_slots_without_reducing_file_cap(int slots, int initialMiB, int admittedSlots, int grantMiB)
    {
        const long capacity = 512L * 1024 * 1024;
        await using var fixture = await WorkspaceFixture.CreateAsync(1);
        fixture.Configuration["ShutterSpool:Workspaces:UsableCapacityBytes"] = capacity.ToString();
        fixture.Configuration["ShutterSpool:Workspaces:Definitions:studio0:AllocatedBytes"] = capacity.ToString();
        await fixture.ProvisionAsync();
        WorkspaceDefinition workspace = Assert.Single(await fixture.RegistryAsync());
        await using WebApplication server = await StartAsync(fixture, deploymentSlots: 4, deploymentBytes: 128L * 1024 * 1024);
        await using var scope = WorkspaceFixture.Scope(server.Services, workspace);
        var quota = scope.ServiceProvider.GetRequiredService<ISpoolQuotaStore>();
        var saved = await quota.GetSettingsAsync(Token);
        Assert.NotNull(await quota.UpdateSettingsAsync(saved.Revision, saved with { CameraUploads = new(capacity, slots, initialMiB * 1024L * 1024) }, Token));
        var camera = await scope.ServiceProvider.GetRequiredService<SourceManagementService>().CreateAsync(new("Synthetic camera", "Delay", 60), cancellationToken: Token);
        using var client = server.GetTestClient();
        client.DefaultRequestHeaders.Add("X-API-KEY", CallbackKey);
        var login = await AuthenticateAsync(client, camera.Username, camera.Secret, admittedSlots);
        using var hook = await client.PostAsJsonAsync("/internal/camera/hook", Event("pre-upload", camera.Username, login.Endpoint,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000), Token);
        hook.EnsureSuccessStatusCode();
        var db = scope.ServiceProvider.GetRequiredService<ShutterSpoolDbContext>();
        Assert.Equal(grantMiB * 1024L * 1024, (await db.SpoolQuotaReservations.AsNoTracking().SingleAsync(Token)).ReservedBytes);
        Assert.Equal(capacity, (await db.CameraUploadAdmissions.AsNoTracking().SingleAsync(Token)).MaximumUploadBytes);
        long timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000;
        for (int slot = 1; slot < admittedSlots; slot++)
        {
            var next = await AuthenticateAsync(client, camera.Username, camera.Secret, admittedSlots);
            using var admit = await client.PostAsJsonAsync("/internal/camera/hook", Event("pre-upload", camera.Username, next.Endpoint, ++timestamp), Token);
            admit.EnsureSuccessStatusCode();
        }
        var second = await scope.ServiceProvider.GetRequiredService<SourceManagementService>().CreateAsync(new("Second camera", "Delay", 60), cancellationToken: Token);
        var idle = await AuthenticateAsync(client, second.Username, second.Secret);
        using var busy = await client.PostAsJsonAsync("/internal/camera/hook", Event("pre-upload", second.Username, idle.Endpoint, ++timestamp), Token);
        Assert.Equal(HttpStatusCode.Forbidden, busy.StatusCode);
        using var disconnected = await client.PostAsJsonAsync("/internal/camera/hook", Event("upload", camera.Username, login.Endpoint, ++timestamp, status: 0), Token);
        disconnected.EnsureSuccessStatusCode();
        using var retry = await client.PostAsJsonAsync("/internal/camera/hook", Event("pre-upload", second.Username, idle.Endpoint, ++timestamp), Token);
        retry.EnsureSuccessStatusCode();
        Assert.Equal(admittedSlots, await db.SpoolQuotaReservations.CountAsync(Token));
    }

    [Fact]
    public async Task Zero_automatic_cleanup_budget_pauses_new_admissions_but_keeps_existing_grants()
    {
        const long capacity = 128L * 1024 * 1024;
        await using var fixture = await WorkspaceFixture.CreateAsync(1);
        fixture.Configuration["ShutterSpool:Workspaces:UsableCapacityBytes"] = capacity.ToString();
        fixture.Configuration["ShutterSpool:Workspaces:Definitions:studio0:AllocatedBytes"] = capacity.ToString();
        await fixture.ProvisionAsync();
        var workspace = Assert.Single(await fixture.RegistryAsync());
        await using WebApplication server = await StartAsync(fixture, deploymentSlots: 2, deploymentBytes: capacity);
        await using var scope = WorkspaceFixture.Scope(server.Services, workspace);
        var camera = await scope.ServiceProvider.GetRequiredService<SourceManagementService>().CreateAsync(new("Synthetic camera", "Delay", 60), cancellationToken: Token);
        using var client = server.GetTestClient();
        client.DefaultRequestHeaders.Add("X-API-KEY", CallbackKey);
        var login = await AuthenticateAsync(client, camera.Username, camera.Secret, 2);
        long timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000;
        var admission = Event("pre-upload", camera.Username, login.Endpoint, timestamp);
        using var first = await client.PostAsJsonAsync("/internal/camera/hook", admission, Token);
        first.EnsureSuccessStatusCode();

        var retention = scope.ServiceProvider.GetRequiredService<RetentionSettingsService>();
        var saved = await retention.GetAsync(Token);
        var result = await retention.UpdateAsync(saved.Settings.Revision, saved.Quota.Revision,
            saved.Settings with { AutomaticRemovalEnabled = true },
            saved.Quota with { HighWatermarkBytes = capacity }, saved.PreviewCache, acknowledgeImpact: true, Token);
        Assert.True(result.Succeeded, result.ErrorCode);

        using var paused = await client.PostAsJsonAsync("/internal/camera/auth", new { username = camera.Username, password = camera.Secret }, Token);
        Assert.Equal(HttpStatusCode.Forbidden, paused.StatusCode);
        using var replay = await client.PostAsJsonAsync("/internal/camera/hook", admission, Token);
        replay.EnsureSuccessStatusCode();
        using var rejected = await client.PostAsJsonAsync("/internal/camera/hook",
            Event("pre-upload", camera.Username, login.Endpoint, timestamp + 1), Token);
        Assert.Equal(HttpStatusCode.Forbidden, rejected.StatusCode);

        var database = scope.ServiceProvider.GetRequiredService<ShutterSpoolDbContext>();
        Assert.Single(await database.CameraLogins.AsNoTracking().ToListAsync(Token));
        Assert.Equal(capacity, (await database.CameraUploadAdmissions.AsNoTracking().SingleAsync(Token)).MaximumUploadBytes);
        Assert.Equal(64L * 1024 * 1024, (await database.SpoolQuotaReservations.AsNoTracking().SingleAsync(Token)).ReservedBytes);
        using var received = await client.PostAsync($"/internal/camera/fs/{login.LoginId:N}/create/%2Fsynthetic.jpg?flags=577", new ByteArrayContent([4, 5, 6]), Token);
        received.EnsureSuccessStatusCode();
        using var completed = await client.PostAsJsonAsync("/internal/camera/hook",
            Event("upload", camera.Username, login.Endpoint, timestamp + 2, 3), Token);
        completed.EnsureSuccessStatusCode();
        Assert.Equal(3, (await database.Assets.AsNoTracking().SingleAsync(Token)).Size);
    }

    [Fact]
    public async Task Idle_sessions_share_slots_and_failed_growth_or_file_cap_never_publishes_a_prefix()
    {
        await using var fixture = await WorkspaceFixture.CreateAsync(1);
        await fixture.ProvisionAsync();
        var workspace = Assert.Single(await fixture.RegistryAsync());
        const int cap = 160 * 1024;
        await using var server = await StartAsync(fixture, deploymentSlots: 2, deploymentBytes: 2 * cap);
        await using var scope = WorkspaceFixture.Scope(server.Services, workspace);
        var quota = scope.ServiceProvider.GetRequiredService<ISpoolQuotaStore>();
        var saved = await quota.GetSettingsAsync(Token);
        Assert.NotNull(await quota.UpdateSettingsAsync(saved.Revision,
            saved with { QuotaBytes = 300 * 1024, HighWatermarkBytes = 280 * 1024, RecoveryTargetBytes = 260 * 1024, CameraUploads = new(cap, 2, 150 * 1024) }, Token));
        var sources = scope.ServiceProvider.GetRequiredService<SourceManagementService>();
        var a = await sources.CreateAsync(new("Camera A", "Delay", 60), cancellationToken: Token);
        var b = await sources.CreateAsync(new("Camera B", "Delay", 60), cancellationToken: Token);
        using var client = server.GetTestClient();
        client.DefaultRequestHeaders.Add("X-API-KEY", CallbackKey);
        var first = await AuthenticateAsync(client, a.Username, a.Secret, 2);
        var second = await AuthenticateAsync(client, a.Username, a.Secret, 2);
        var other = await AuthenticateAsync(client, b.Username, b.Secret, 2);
        long timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000;

        async Task Hook(string action, string username, string endpoint, HttpStatusCode expected, long? size = null)
        {
            using var result = await client.PostAsJsonAsync("/internal/camera/hook", Event(action, username, endpoint, ++timestamp, size), Token);
            Assert.Equal(expected, result.StatusCode);
        }
        async Task Receive(Guid login, byte[] bytes, HttpStatusCode expected)
        {
            using var result = await client.PostAsync($"/internal/camera/fs/{login:N}/create/%2Fsynthetic.jpg?flags=577", new ByteArrayContent(bytes), Token);
            Assert.Equal(expected, result.StatusCode);
        }

        await Hook("pre-upload", a.Username, first.Endpoint, HttpStatusCode.OK);
        await Hook("pre-upload", a.Username, second.Endpoint, HttpStatusCode.OK);
        await Hook("pre-upload", b.Username, other.Endpoint, HttpStatusCode.Forbidden);
        await Receive(first.LoginId, new byte[150 * 1024 + 1], HttpStatusCode.InsufficientStorage);
        await Hook("upload", a.Username, first.Endpoint, HttpStatusCode.Forbidden, 128 * 1024);
        var afterFailure = await quota.GetSnapshotAsync(Token);
        Assert.True(afterFailure.IsKnown);
        Assert.True(afterFailure.QuarantineBytes >= 128 * 1024);
        Assert.Equal(150 * 1024, afterFailure.ReservedBytes);
        var db = scope.ServiceProvider.GetRequiredService<ShutterSpoolDbContext>();
        Assert.Empty(await db.Assets.AsNoTracking().ToListAsync(Token));
        await Receive(second.LoginId, [8, 9], HttpStatusCode.OK);
        await Hook("upload", a.Username, second.Endpoint, HttpStatusCode.OK, 2);
        await Hook("pre-upload", b.Username, other.Endpoint, HttpStatusCode.OK);
        await Receive(other.LoginId, new byte[cap + 1], HttpStatusCode.InsufficientStorage);
        await Hook("upload", b.Username, other.Endpoint, HttpStatusCode.Forbidden, 128 * 1024);
        var current = await quota.GetSettingsAsync(Token);
        Assert.NotNull(await quota.UpdateSettingsAsync(current.Revision, current with { QuotaBytes = 800 * 1024 }, Token));
        await Hook("pre-upload", b.Username, other.Endpoint, HttpStatusCode.OK);
        current = await quota.GetSettingsAsync(Token);
        Assert.NotNull(await quota.UpdateSettingsAsync(current.Revision, current with { CameraUploads = new(cap / 2, 1, 16 * 1024) }, Token));
        var exactLimit = Enumerable.Repeat((byte)7, cap).ToArray();
        await Receive(other.LoginId, exactLimit, HttpStatusCode.OK);
        await Hook("upload", b.Username, other.Endpoint, HttpStatusCode.OK, cap);
        var assets = await db.Assets.AsNoTracking().OrderBy(item => item.Size).ToListAsync(Token);
        Assert.Equal(new long[] { 2, cap }, assets.Select(item => item.Size));
        Assert.Equal(new byte[] { 8, 9 }, await File.ReadAllBytesAsync(Path.Combine(workspace.StorageRoot, assets[0].SpoolKey), Token));
        Assert.Equal(exactLimit, await File.ReadAllBytesAsync(Path.Combine(workspace.StorageRoot, assets[1].SpoolKey), Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Unopened_admission_releases_its_grant_after_restart_or_deadline(bool restart)
    {
        await using var fixture = await WorkspaceFixture.CreateAsync(1);
        await fixture.ProvisionAsync();
        var workspace = Assert.Single(await fixture.RegistryAsync());
        Guid operation;
        await using (var app = await StartAsync(fixture))
        {
            await using var scope = WorkspaceFixture.Scope(app.Services, workspace);
            var camera = await scope.ServiceProvider.GetRequiredService<SourceManagementService>().CreateAsync(new("Unstarted camera", "Delay", 60), cancellationToken: Token);
            using var client = app.GetTestClient();
            client.DefaultRequestHeaders.Add("X-API-KEY", CallbackKey);
            var login = await AuthenticateAsync(client, camera.Username, camera.Secret);
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000;
            using var admission = await client.PostAsJsonAsync("/internal/camera/hook", Event("pre-upload", camera.Username, login.Endpoint, now), Token);
            admission.EnsureSuccessStatusCode();
            var db = scope.ServiceProvider.GetRequiredService<ShutterSpoolDbContext>();
            operation = await db.SpoolQuotaReservations.Select(row => row.OperationId).SingleAsync(Token);
            if (!restart)
            {
                using var retry = await client.PostAsJsonAsync("/internal/camera/hook", Event("pre-upload", camera.Username, login.Endpoint, now + 601_000_000_000), Token);
                retry.EnsureSuccessStatusCode();
                Assert.False(await db.SpoolQuotaReservations.AnyAsync(row => row.OperationId == operation, Token));
                return;
            }
        }
        await using var recovered = await StartAsync(fixture);
        await using var recoveredScope = WorkspaceFixture.Scope(recovered.Services, workspace);
        var recoveredDb = recoveredScope.ServiceProvider.GetRequiredService<ShutterSpoolDbContext>();
        Assert.False(await recoveredDb.SpoolQuotaReservations.AnyAsync(row => row.OperationId == operation, Token));
        Assert.Empty(await recoveredDb.Assets.ToListAsync(Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Recovery_finishes_terminal_quarantine_and_releases_only_after_partial_bytes_are_accounted(bool journalAlreadyQuarantined)
    {
        await using var fixture = await WorkspaceFixture.CreateAsync(1);
        await fixture.ProvisionAsync();
        var workspace = Assert.Single(await fixture.RegistryAsync());
        byte[] prefix = [5, 3, 8, 2];
        await using (var app = await StartAsync(fixture))
        {
            await using var scope = WorkspaceFixture.Scope(app.Services, workspace);
            var camera = await scope.ServiceProvider.GetRequiredService<SourceManagementService>().CreateAsync(new("Interrupted camera", "Delay", 60), cancellationToken: Token);
            using var client = app.GetTestClient();
            client.DefaultRequestHeaders.Add("X-API-KEY", CallbackKey);
            var login = await AuthenticateAsync(client, camera.Username, camera.Secret);
            using var admitted = await client.PostAsJsonAsync("/internal/camera/hook", Event("pre-upload", camera.Username, login.Endpoint,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000), Token);
            admitted.EnsureSuccessStatusCode();
            var db = scope.ServiceProvider.GetRequiredService<ShutterSpoolDbContext>();
            var row = await db.CameraUploadAdmissions.SingleAsync(Token);
            row.State = CameraTransferState.Quarantined;
            await db.SaveChangesAsync(Token);
            var spool = scope.ServiceProvider.GetRequiredService<ISpool>();
            var journal = scope.ServiceProvider.GetRequiredService<IIngestJournal>();
            var operation = new IngestOperation(row.Id, row.AssetId!.Value, row.SourceId, "synthetic.jpg",
                spool.GetPartialKey(row.SourceId, row.AssetId.Value), IngestOperationState.AwaitingSource, row.ReceiveKey);
            await journal.CreateAsync(operation, Token);
            string candidate = Path.Combine(workspace.StorageRoot, row.ReceiveKey!);
            Directory.CreateDirectory(Path.GetDirectoryName(candidate)!);
            await File.WriteAllBytesAsync(candidate, prefix, Token);
            if (journalAlreadyQuarantined)
            {
                await spool.QuarantineAsync(operation, "Synthetic incomplete transfer.", Token);
                await journal.QuarantineAsync(row.Id, "Synthetic incomplete transfer.", Token);
            }
            Assert.True(await db.SpoolQuotaReservations.AnyAsync(Token));
        }

        for (int restart = 0; restart < 2; restart++)
        {
            await using var app = await StartAsync(fixture);
            await using var scope = WorkspaceFixture.Scope(app.Services, workspace);
            var db = scope.ServiceProvider.GetRequiredService<ShutterSpoolDbContext>();
            Assert.Equal(nameof(IngestOperationState.Quarantined), (await db.Operations.SingleAsync(Token)).State);
            Assert.Empty(await db.Assets.ToListAsync(Token));
            Assert.Empty(await db.SpoolQuotaReservations.ToListAsync(Token));
            string payload = Assert.Single(Directory.GetFiles(Path.Combine(workspace.StorageRoot, "quarantine"), "*.media"));
            Assert.Equal(prefix, await File.ReadAllBytesAsync(payload, Token));
            var usage = await scope.ServiceProvider.GetRequiredService<ISpoolQuotaStore>().GetSnapshotAsync(Token);
            Assert.True(usage.IsKnown);
            Assert.Equal(0, usage.ReservedBytes);
            Assert.True(usage.QuarantineBytes >= prefix.Length);
        }
    }

    [Theory]
    [InlineData(null, 12)]
    [InlineData("1", 1)]
    [InlineData("128", 128)]
    public void Server_registers_the_configured_camera_password_minimum(string? configured, int expected)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.Configuration["ShutterSpool:CameraCredentials:MinimumPasswordLength"] = configured;
        builder.AddShutterSpoolServer();
        using var services = builder.Services.BuildServiceProvider();
        Assert.Equal(expected, services.GetRequiredService<CameraCredentialPolicy>().MinimumLength);
    }

    [Theory]
    [InlineData("")]
    [InlineData("+12")]
    [InlineData(" 12")]
    [InlineData("0")]
    [InlineData("129")]
    public void Server_rejects_invalid_camera_password_minimums_at_registration(string configured)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.Configuration["ShutterSpool:CameraCredentials:MinimumPasswordLength"] = configured;
        var failure = Assert.Throws<InvalidOperationException>(() => builder.AddShutterSpoolServer());
        Assert.Contains("Camera credential minimum password length", failure.Message);
    }

    [Theory]
    [InlineData("/internal/camera/hook")]
    [InlineData("/internal/camera/hook/")]
    [InlineData("/INTERNAL/CAMERA/HOOK/")]
    public async Task Hook_route_variants_preserve_admitted_transfer_after_credential_replacement(string hookPath)
    {
        await using var fixture = await WorkspaceFixture.CreateAsync();
        await fixture.ProvisionAsync();
        WorkspaceDefinition[] workspaces = await fixture.RegistryAsync();
        await using WebApplication server = await StartAsync(fixture);
        CreatedSource created;
        await using (var scope = WorkspaceFixture.Scope(server.Services, workspaces[0]))
            created = await scope.ServiceProvider.GetRequiredService<SourceManagementService>().CreateAsync(new("Synthetic rotated camera", "Delay", 60),
                cancellationToken: Token);
        using HttpClient client = server.GetTestClient();
        client.DefaultRequestHeaders.Add("X-API-KEY", CallbackKey);
        var (login, endpoint) = await AuthenticateAsync(client, created.Username, created.Secret);
        long admitted = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000;
        using (HttpResponseMessage admission = await client.PostAsJsonAsync(hookPath, Event("pre-upload", created.Username, endpoint, admitted), Token))
            Assert.Equal(HttpStatusCode.OK, admission.StatusCode);
        await using (var scope = WorkspaceFixture.Scope(server.Services, workspaces[0]))
            Assert.True((await scope.ServiceProvider.GetRequiredService<SourceManagementService>().RegenerateAsync(created.Id, 0,
                username: "replacement-" + Guid.NewGuid().ToString("N"), token: Token)).Applied);

        using (HttpResponseMessage newAdmission = await client.PostAsJsonAsync(hookPath, Event("pre-upload", created.Username, endpoint, admitted + 2_000_000_000), Token))
            Assert.Equal(HttpStatusCode.Forbidden, newAdmission.StatusCode);
        using (HttpResponseMessage unmatched = await client.PostAsync($"/internal/camera/fs/{login:N}/create/%2Funmatched.jpg?flags=577", new ByteArrayContent([9]), Token))
            Assert.Equal(HttpStatusCode.Forbidden, unmatched.StatusCode);
        using (HttpResponseMessage bytes = await client.PostAsync($"/internal/camera/fs/{login:N}/create/%2Fsynthetic.jpg?flags=577", new ByteArrayContent([4, 5, 6]), Token))
            Assert.Equal(HttpStatusCode.OK, bytes.StatusCode);
        using (HttpResponseMessage wrongIdentity = await client.PostAsJsonAsync(hookPath, Event("upload", "unmatched-camera", endpoint, admitted + 1_000_000_000, 3), Token))
            Assert.Equal(HttpStatusCode.Forbidden, wrongIdentity.StatusCode);
        using (HttpResponseMessage wrongSize = await client.PostAsJsonAsync(hookPath, Event("upload", created.Username, endpoint, admitted + 1_000_000_000, 4), Token))
            Assert.Equal(HttpStatusCode.Forbidden, wrongSize.StatusCode);
        await using (var scope = WorkspaceFixture.Scope(server.Services, workspaces[0]))
        {
            ShutterSpoolDbContext database = scope.ServiceProvider.GetRequiredService<ShutterSpoolDbContext>();
            Assert.Empty(await database.Assets.ToArrayAsync(Token));
            CameraUploadAdmissionEntity pending = await database.CameraUploadAdmissions.SingleAsync(Token);
            Assert.Equal(CameraTransferState.Received, pending.State);
            Assert.Null(pending.CompletionTimestamp);
            IngestOperationEntity operation = await database.Operations.SingleAsync(Token);
            Assert.Equal(pending.ReceiveKey, operation.FinalKey);
            Assert.NotNull(operation.FinalKey);
            Assert.Equal(new byte[] { 4, 5, 6 }, await File.ReadAllBytesAsync(Path.Combine(workspaces[0].StorageRoot,
                operation.FinalKey.Replace('/', Path.DirectorySeparatorChar)), Token));
        }
        for (int attempt = 0; attempt < 2; attempt++)
        {
            using HttpResponseMessage completion = await client.PostAsJsonAsync(hookPath, Event("upload", created.Username, endpoint, admitted + 1_000_000_000, 3), Token);
            Assert.Equal(HttpStatusCode.OK, completion.StatusCode);
        }
        await AssertCustodyAsync(server, workspaces);
        await using (var scope = WorkspaceFixture.Scope(server.Services, workspaces[0]))
        {
            CameraUploadAdmissionEntity completed = await scope.ServiceProvider.GetRequiredService<ShutterSpoolDbContext>().CameraUploadAdmissions.SingleAsync(Token);
            Assert.Equal(CameraTransferState.Completed, completed.State);
            Assert.Equal(admitted + 1_000_000_000, completed.CompletionTimestamp);
        }
        await server.StopAsync(Token);
    }

    [Theory]
    [InlineData(CameraCallbackTransport.ApplicationHttps)]
    [InlineData(CameraCallbackTransport.MeshMtls)]
    public async Task Private_callbacks_bind_current_source_credentials_and_preserve_accepted_media_after_restart(CameraCallbackTransport transport)
    {
        await using var fixture = await WorkspaceFixture.CreateAsync();
        await fixture.ProvisionAsync();
        WorkspaceDefinition[] workspaces = await fixture.RegistryAsync();
        CreatedSource created;
        Guid login;
        await using (WebApplication server = await StartAsync(fixture, transport))
        {
            await using (var scope = WorkspaceFixture.Scope(server.Services, workspaces[0]))
                created = await scope.ServiceProvider.GetRequiredService<SourceManagementService>().CreateAsync(new("Synthetic camera", "Delay", 60),
                    cancellationToken: Token);
            using HttpClient client = server.GetTestClient();
            using (HttpResponseMessage denied = await client.PostAsJsonAsync("/internal/camera/auth", new { username = created.Username, password = created.Secret }, Token))
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            client.DefaultRequestHeaders.Add("X-API-KEY", CallbackKey);
            var authentication = await AuthenticateAsync(client, created.Username, created.Secret);
            login = authentication.LoginId;
            Assert.Equal($"{CallbackBaseUrl(transport)}/fs/{login:N}", authentication.Endpoint);
            foreach (string handle in new[] { login.ToString("D"), Guid.NewGuid().ToString("N"), "invalid" })
            {
                using HttpResponseMessage rejectedHandle = await client.GetAsync($"/internal/camera/fs/{handle}/stat/%2F", Token);
                Assert.Equal(HttpStatusCode.Forbidden, rejectedHandle.StatusCode);
            }
            string endpoint = authentication.Endpoint;
            long admitted = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000;
            using (HttpResponseMessage admission = await client.PostAsJsonAsync("/internal/camera/hook", Event("pre-upload", created.Username, endpoint, admitted), Token))
                Assert.Equal(HttpStatusCode.OK, admission.StatusCode);
            client.DefaultRequestHeaders.Add("X-ShutterSpool-Workspace", workspaces[1].Id.ToString("D"));
            using (HttpResponseMessage bytes = await client.PostAsync($"/internal/camera/fs/{login:N}/create/%2Fsynthetic.jpg?flags=577", new ByteArrayContent([4, 5, 6]), Token))
                Assert.Equal(HttpStatusCode.OK, bytes.StatusCode);
            using (HttpResponseMessage completion = await client.PostAsJsonAsync("/internal/camera/hook", Event("upload", created.Username, endpoint, admitted + 1_000_000_000, 3), Token))
                Assert.Equal(HttpStatusCode.OK, completion.StatusCode);
            await AssertCustodyAsync(server, workspaces);
            await using (var scope = WorkspaceFixture.Scope(server.Services, workspaces[0]))
            {
                var changed = await scope.ServiceProvider.GetRequiredService<SourceManagementService>().RegenerateAsync(created.Id, 0, token: Token);
                Assert.True(changed.Applied);
                using HttpResponseMessage stale = await client.GetAsync($"/internal/camera/fs/{login:N}/stat/%2Fsynthetic.jpg", Token);
                Assert.Equal(HttpStatusCode.Forbidden, stale.StatusCode);
                using HttpResponseMessage oldPassword = await client.PostAsJsonAsync("/internal/camera/auth", new { username = created.Username, password = created.Secret }, Token);
                Assert.Equal(HttpStatusCode.Forbidden, oldPassword.StatusCode);
                _ = await AuthenticateAsync(client, created.Username, changed.Secret!);
            }
            await server.StopAsync(Token);
        }
        await using WebApplication restarted = await StartAsync(fixture, transport);
        await AssertCustodyAsync(restarted, workspaces);
        using HttpClient replay = restarted.GetTestClient();
        replay.DefaultRequestHeaders.Add("X-API-KEY", CallbackKey);
        using HttpResponseMessage rejected = await replay.GetAsync($"/internal/camera/fs/{login:N}/stat/%2Fsynthetic.jpg", Token);
        Assert.Equal(HttpStatusCode.Forbidden, rejected.StatusCode);
        await restarted.StopAsync(Token);
    }

    private static async Task AssertCustodyAsync(WebApplication server, WorkspaceDefinition[] workspaces)
    {
        await using (var own = WorkspaceFixture.Scope(server.Services, workspaces[0]))
        {
            AssetEntity asset = await own.ServiceProvider.GetRequiredService<ShutterSpoolDbContext>().Assets.SingleAsync(Token);
            Assert.Equal("Spooled", asset.State);
            Assert.Equal("synthetic.jpg", asset.OriginalName);
            Assert.Equal(new byte[] { 4, 5, 6 }, await File.ReadAllBytesAsync(Path.Combine(workspaces[0].StorageRoot, asset.SpoolKey.Replace('/', Path.DirectorySeparatorChar)), Token));
        }
        await using var other = WorkspaceFixture.Scope(server.Services, workspaces[1]);
        Assert.Empty(await other.ServiceProvider.GetRequiredService<ShutterSpoolDbContext>().Assets.ToArrayAsync(Token));
    }

    private static async Task<(Guid LoginId, string Endpoint)> AuthenticateAsync(HttpClient client, string username, string password, int? expectedSessions = null)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync("/internal/camera/auth", new { username, password }, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        if (expectedSessions is int limit) Assert.Equal(limit, document.RootElement.GetProperty("max_sessions").GetInt32());
        string endpoint = document.RootElement.GetProperty("filesystem").GetProperty("httpconfig").GetProperty("endpoint").GetString()!;
        return (Guid.ParseExact(endpoint.Split('/')[^1], "N"), endpoint);
    }

    private static object Event(string action, string username, string endpoint, long timestamp, long? size = null, int status = 1) => new
    {
        action, username, endpoint, path = "/synthetic.jpg", virtual_path = "/synthetic.jpg", session_id = "synthetic-session",
        timestamp, status, protocol = "FTP", fs_provider = 6, file_size = size,
    };

    private static string CallbackBaseUrl(CameraCallbackTransport transport) => transport == CameraCallbackTransport.MeshMtls
        ? "http://camera.mesh.test:8081/internal/camera"
        : "https://localhost:8081/internal/camera";

    private static async Task<WebApplication> StartAsync(WorkspaceFixture fixture,
        CameraCallbackTransport transport = CameraCallbackTransport.ApplicationHttps, int deploymentSlots = 1, long deploymentBytes = 1024)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Configuration.AddConfiguration(fixture.Configuration);
        builder.Configuration["Logging:LogLevel:Default"] = "Warning";
        foreach ((string key, string value) in new Dictionary<string, string>
        {
            ["Enabled"] = "true", ["CallbackKey"] = CallbackKey, ["CallbackBaseUrl"] = CallbackBaseUrl(transport),
            ["CallbackTransport"] = transport.ToString(),
            ["InternalPort"] = "8081", ["Profiles:ModernFtps:Enabled"] = "true", ["Profiles:ModernFtps:ControlPort"] = "2121",
            ["MaximumUploadBytes"] = deploymentBytes.ToString(), ["MaximumConcurrentTransfers"] = deploymentSlots.ToString(),
            ["EdgeTransferCeiling"] = "128",
        }) builder.Configuration["ShutterSpool:CameraIngress:" + key] = value;
        builder.WebHost.UseTestServer();
        builder.AddShutterSpoolServer();
        builder.Services.RemoveAll<IHostedService>();
        WebApplication app = builder.Build();
        await app.InitializeShutterSpoolServerAsync();
        app.Use((context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/internal/camera"))
            {
                context.Connection.LocalPort = 8081;
                context.Connection.LocalIpAddress = IPAddress.Loopback;
            }
            context.Features.Get<IHttpRequestFeature>()!.RawTarget = context.Request.Path + context.Request.QueryString;
            return next(context);
        });
        app.MapShutterSpoolServer();
        await app.StartAsync(Token);
        return app;
    }
}
