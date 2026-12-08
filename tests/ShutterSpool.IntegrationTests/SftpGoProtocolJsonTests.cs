using Microsoft.EntityFrameworkCore;
using ShutterSpool.Application.Ingress;
using ShutterSpool.Application.Security;
using ShutterSpool.Application.Workspaces;
using Microsoft.Extensions.DependencyInjection;
using ShutterSpool.Domain.Sources;
using ShutterSpool.Infrastructure.Persistence;
using ShutterSpool.Infrastructure.Security;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ShutterSpool.IntegrationTests;

public sealed partial class ConfigurationApiTests
{
    private const string CameraCallbackKey = "synthetic-camera-callback-key-at-least-32";

    [Fact]
    public async Task Root_initialization_failure_returns_safe_stage_problem_without_authenticating()
    {
        const string username = "cam_root-failure-endpoint";
        const string password = "synthetic-camera-secret";
        await using var fixture = await ConfigurationApiFixture.CreateAsync(enableCameraIngress: true,
            directoriesOverride: new FailingCameraRootDirectories());
        Guid sourceId = Guid.NewGuid();
        var protector = fixture.Services.GetRequiredService<ICredentialProtector>();
        await using (var database = new ShutterSpoolDbContext(fixture.Database.Options))
        {
            database.Sources.Add(new SourceEntity { Id = sourceId, Name = "root failure endpoint camera" });
            database.SourceCredentials.Add(new SourceCredentialEntity
            {
                SourceId = sourceId,
                Username = username,
                VirtualRoot = "sources/root-failure-endpoint",
                SecretVerifier = protector.CreateVerifier(password),
            });
            await database.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await fixture.Services.GetRequiredService<IWorkspaceRegistry>().RegisterIngressAsync(
            WorkspaceIngressHandle.Username(username), sourceId, TestContext.Current.CancellationToken);
        using var callbackHandler = fixture.Server.Server.CreateHandler(context => context.Connection.LocalPort = 8081);
        using var callbackClient = new HttpClient(callbackHandler) { BaseAddress = new Uri("https://localhost") };
        callbackClient.DefaultRequestHeaders.Add("X-API-KEY", CameraCallbackKey);
        using HttpResponseMessage response = await callbackClient.PostAsJsonAsync("/internal/camera/auth",
            new { username, password }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("application/problem+json", response.Content.Headers.ContentType?.MediaType, StringComparison.Ordinal);
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("CAMERA_ROOT_UNAVAILABLE", body, StringComparison.Ordinal);
        Assert.Contains("storage is unavailable", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(username, body, StringComparison.Ordinal);
        Assert.DoesNotContain(password, body, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic private path", body, StringComparison.Ordinal);
        await using var verify = new ShutterSpoolDbContext(fixture.Database.Options);
        Assert.Empty(await verify.CameraLogins.AsNoTracking().ToArrayAsync(TestContext.Current.CancellationToken));
    }

    private sealed class FailingCameraRootDirectories : ICameraIngressDirectories
    {
        public Task CreateDirectoryAsync(Guid sourceId, string virtualPath, CancellationToken cancellationToken) =>
            throw new IOException("synthetic private path could not be provisioned");

        public Task<CameraFileInfo?> GetFileInfoAsync(Guid sourceId, string virtualPath, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<CameraFileInfo>> GetDirectoryAsync(Guid sourceId, string virtualPath, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    [Fact]
    public async Task SftpGo_auth_and_hook_accept_vendor_fields_and_omitted_optional_event_fields()
    {
        await using var fixture = await ConfigurationApiFixture.CreateAsync(enableCameraIngress: true,
            profileSettings: new ShutterSpool.Server.Hosting.CameraIngressSettings
            {
                Enabled = true,
                CallbackKey = CameraCallbackKey,
                CallbackBaseUrl = "https://localhost:8081/internal/camera",
                InternalPort = 8081,
                MaximumUploadBytes = 1_024,
                MaximumConcurrentTransfers = 2,
                Profiles = new ShutterSpool.Server.Hosting.CameraIngressProfiles
                {
                    ModernFtps = new() { Enabled = true, ControlPort = 2121 },
                    LegacyFtps = new() { Enabled = true, ControlPort = 2138 },
                    PlainFtpLan = new() { Enabled = true, ControlPort = 2155 },
                },
            });
        CancellationToken token = TestContext.Current.CancellationToken;
        Guid sourceId = Guid.NewGuid();
        var protector = fixture.Services.GetRequiredService<ICredentialProtector>();
        await using (var database = new ShutterSpoolDbContext(fixture.Database.Options))
        {
            database.Sources.Add(new SourceEntity { Id = sourceId, Name = "synthetic SFTP source" });
            database.SourceCredentials.Add(new SourceCredentialEntity
            {
                SourceId = sourceId,
                Username = "cam_protocol",
                VirtualRoot = "sources/synthetic-protocol",
                SecretVerifier = protector.CreateVerifier("synthetic-camera-secret"),
            });
            await database.SaveChangesAsync(token);
        }

        await fixture.Services.GetRequiredService<IWorkspaceRegistry>().RegisterIngressAsync(
            WorkspaceIngressHandle.Username("cam_protocol"), sourceId, TestContext.Current.CancellationToken);
        using var callbackHandler = fixture.Server.Server.CreateHandler(context => context.Connection.LocalPort = 8081);
        using var callbackClient = new HttpClient(callbackHandler) { BaseAddress = new Uri("https://localhost") };
        callbackClient.DefaultRequestHeaders.Add("X-API-KEY", CameraCallbackKey);

        using HttpResponseMessage auth = await callbackClient.PostAsJsonAsync("/internal/camera/auth", new
        {
            username = "cam_protocol", password = "synthetic-camera-secret", ip = "192.0.2.10", protocol = "FTP",
        }, token);
        Assert.Equal(HttpStatusCode.OK, auth.StatusCode);
        using JsonDocument authBody = JsonDocument.Parse(await auth.Content.ReadAsStringAsync(token));
        string endpoint = authBody.RootElement.GetProperty("filesystem").GetProperty("httpconfig")
            .GetProperty("endpoint").GetString()!;
        Assert.Contains("/internal/camera/fs/", endpoint, StringComparison.Ordinal);

        using HttpResponseMessage legacyAuth = await callbackClient.PostAsJsonAsync("/internal/camera/legacy-auth", new
        {
            username = "cam_protocol", password = "synthetic-camera-secret", protocol = "FTP", legacy = false,
        }, token);
        Assert.Equal(HttpStatusCode.Forbidden, legacyAuth.StatusCode);
        await using (var database = new ShutterSpoolDbContext(fixture.Database.Options))
        {
            SourceEntity source = await database.Sources.SingleAsync(item => item.Id == sourceId, token);
            source.ConnectionProfile = SourceConnectionProfile.LegacyFtps;
            await database.SaveChangesAsync(token);
        }
        using HttpResponseMessage optedLegacyAuth = await callbackClient.PostAsJsonAsync("/internal/camera/legacy-auth", new
        {
            username = "cam_protocol", password = "synthetic-camera-secret", protocol = "FTP", legacy = false,
        }, token);
        Assert.Equal(HttpStatusCode.OK, optedLegacyAuth.StatusCode);
        using JsonDocument legacyAuthBody = JsonDocument.Parse(await optedLegacyAuth.Content.ReadAsStringAsync(token));
        string legacyEndpoint = legacyAuthBody.RootElement.GetProperty("filesystem").GetProperty("httpconfig")
            .GetProperty("endpoint").GetString()!;
        await using (var database = new ShutterSpoolDbContext(fixture.Database.Options))
        {
            SourceConnectionProfile[] loginProfiles = await database.CameraLogins.AsNoTracking()
                .Select(login => login.ConnectionProfile).ToArrayAsync(token);
            Assert.Equal(new[] { SourceConnectionProfile.ModernFtps, SourceConnectionProfile.LegacyFtps },
                loginProfiles.Order().ToArray());
        }

        using HttpResponseMessage staleProfileHook = await callbackClient.PostAsJsonAsync("/internal/camera/hook", new
        {
            action = "pre-upload", username = "cam_protocol", path = "/DCIM/PHOTO.JPG",
            virtual_path = "/DCIM/PHOTO.JPG", endpoint, session_id = "FTP_stale-profile",
            timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), status = 1, protocol = "FTP", fs_provider = 6,
        }, token);
        Assert.Equal(HttpStatusCode.Forbidden, staleProfileHook.StatusCode);

        var preUpload = new
        {
            action = "pre-upload",
            username = "cam_protocol",
            path = "/DCIM/PHOTO.JPG",
            virtual_path = "/DCIM/PHOTO.JPG",
            endpoint = legacyEndpoint,
            session_id = "FTP_protocol-json-test",
            timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            status = 1,
            protocol = "FTP",
            fs_provider = 6,
            ip = "192.0.2.10",
        };
        using HttpResponseMessage hook = await callbackClient.PostAsJsonAsync("/internal/camera/hook", preUpload, token);
        Assert.Equal(HttpStatusCode.OK, hook.StatusCode);
        await using var verify = new ShutterSpoolDbContext(fixture.Database.Options);
        CameraUploadAdmissionEntity admission = await verify.CameraUploadAdmissions.AsNoTracking().SingleAsync(token);
        Assert.Equal("/DCIM/PHOTO.JPG", admission.VirtualPath);

        using HttpResponseMessage replay = await callbackClient.PostAsJsonAsync("/internal/camera/hook", preUpload, token);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(admission.Id, await verify.CameraUploadAdmissions.AsNoTracking().Select(item => item.Id).SingleAsync(token));
        SpoolQuotaReservationEntity reservation = await verify.SpoolQuotaReservations.AsNoTracking().SingleAsync(token);
        Assert.Equal(admission.Id, reservation.OperationId);
        Assert.Equal(admission.AssetId, reservation.AssetId);
        Assert.Equal(admission.ReceiveKey, Assert.Single(reservation.SpoolKeys));
        Assert.Equal(admission.MaximumUploadBytes, reservation.ReservedBytes);

        var credentials = new { username = "cam_protocol", password = "synthetic-camera-secret" };
        using HttpResponseMessage wrongPlainProfile = await callbackClient.PostAsJsonAsync("/internal/camera/plain-auth", credentials, token);
        Assert.Equal(HttpStatusCode.Forbidden, wrongPlainProfile.StatusCode);

        SourceEntity plainSource = await verify.Sources.SingleAsync(item => item.Id == sourceId, token);
        plainSource.ConnectionProfile = SourceConnectionProfile.PlainFtpLan;
        await verify.SaveChangesAsync(token);
        using HttpResponseMessage plainAuth = await callbackClient.PostAsJsonAsync("/internal/camera/plain-auth", credentials, token);
        Assert.Equal(HttpStatusCode.OK, plainAuth.StatusCode);
        Assert.True(await verify.CameraLogins.AsNoTracking().AnyAsync(login =>
            login.SourceId == sourceId && login.ConnectionProfile == SourceConnectionProfile.PlainFtpLan, token));
    }

    [Fact]
    public async Task Existing_login_cannot_start_an_admission_after_its_profile_is_withdrawn()
    {
        await using var fixture = await ConfigurationApiFixture.CreateAsync(enableCameraIngress: true,
            profileSettings: new ShutterSpool.Server.Hosting.CameraIngressSettings
            {
                Enabled = true,
                CallbackKey = CameraCallbackKey,
                CallbackBaseUrl = "https://localhost:8081/internal/camera",
                InternalPort = 8081,
                Profiles = new ShutterSpool.Server.Hosting.CameraIngressProfiles
                {
                    ModernFtps = new() { Enabled = false, ControlPort = 2121 },
                    LegacyFtps = new() { Enabled = true, ControlPort = 2138 },
                },
            });
        CancellationToken token = TestContext.Current.CancellationToken;
        Guid sourceId = Guid.NewGuid();
        Guid loginId = Guid.NewGuid();
        await using (var database = new ShutterSpoolDbContext(fixture.Database.Options))
        {
            database.Sources.Add(new SourceEntity { Id = sourceId, Name = "withdrawn profile source" });
            database.CameraLogins.Add(new CameraLoginEntity
            {
                Id = loginId, SourceId = sourceId, Username = "cam_withdrawn", VirtualRoot = "sources/withdrawn",
                CredentialGeneration = 1, ConnectionProfile = SourceConnectionProfile.ModernFtps,
                CreatedAt = DateTimeOffset.UtcNow,
            });
            await database.SaveChangesAsync(token);
        }

        using var callbackHandler = fixture.Server.Server.CreateHandler(context => context.Connection.LocalPort = 8081);
        using var callbackClient = new HttpClient(callbackHandler) { BaseAddress = new Uri("https://localhost") };
        callbackClient.DefaultRequestHeaders.Add("X-API-KEY", CameraCallbackKey);
        string endpoint = $"https://localhost:8081/internal/camera/fs/{loginId:N}";
        using HttpResponseMessage hook = await callbackClient.PostAsJsonAsync("/internal/camera/hook", new
        {
            action = "pre-upload", username = "cam_withdrawn", path = "/DCIM/PHOTO.JPG",
            virtual_path = "/DCIM/PHOTO.JPG", endpoint, session_id = "FTP_withdrawn-profile",
            timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), status = 1, protocol = "FTP", fs_provider = 6,
        }, token);

        Assert.Equal(HttpStatusCode.Forbidden, hook.StatusCode);
        await using var verify = new ShutterSpoolDbContext(fixture.Database.Options);
        Assert.Empty(await verify.CameraUploadAdmissions.AsNoTracking().ToArrayAsync(token));
    }
}
