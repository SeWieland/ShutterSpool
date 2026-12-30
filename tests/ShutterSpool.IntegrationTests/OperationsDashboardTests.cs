using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using ShutterSpool.Infrastructure.Composition;
using ShutterSpool.Server.Composition;
using WorkspaceFixture = ShutterSpool.IntegrationTests.WorkspaceTenancyPostgresTests.WorkspaceFixture;

namespace ShutterSpool.IntegrationTests;

public sealed class OperationsDashboardTests
{
    [Fact]
    public async Task Window_requires_assent_and_cannot_reassign_the_first_owner()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using var fixture = await WorkspaceFixture.CreateAsync(2);
        var config = fixture.Configuration;
        const string prefix = "ShutterSpool:Workspaces:Definitions:studio1:";
        config[prefix + "DashboardProvisioning"] = "true";
        config[prefix + "OwnerSubject"] = "";
        await WorkspaceOperator.RunAsync(["--workspace-control-init"], config, token);
        await fixture.ProvisionWorkspaceAsync(0);
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        var maintenance = WebApplication.CreateBuilder();
        maintenance.Configuration.AddConfiguration(config);
        await using var service = ProvisioningWindow.Build(maintenance, "studio1", path);
        await service.StartAsync(token);
        using var executor = ProvisioningWindow.CreateClient(path);
        var window = (await executor.GetFromJsonAsync<ProvisioningWindow>("/", token))!;
        var request = new OwnerAssignment(window.Id, Guid.NewGuid().ToString(), true, "operator-id");
        using var unconfirmed = await executor.PostAsJsonAsync("/", request with { Confirmed = false }, token);
        Assert.Equal(HttpStatusCode.Conflict, unconfirmed.StatusCode);
        using var stale = await executor.PostAsJsonAsync("/", request with { Window = Guid.NewGuid() }, token);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() => fixture.ProvisionWorkspaceAsync(1));
        Assert.Single(await fixture.RegistryAsync());
        await SubmitDashboardAsync(config, executor, request, token);
        Assert.Equal(2, (await fixture.RegistryAsync()).Length);
        await window.AssignAsync(config, request, token);
        await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() =>
            window.AssignAsync(config, request with { Subject = Guid.NewGuid().ToString() }, token));
        Assert.Equal(2, (await fixture.RegistryAsync()).Length);
        // Allocation maintenance must retain the recorded Owner when the shared slot has no subject.
        config["ShutterSpool:Workspaces:UsableCapacityBytes"] = "3000000";
        config[prefix + "AllocatedBytes"] = "1500000";
        await WorkspaceOperator.RunAsync(["--workspace-allocation", "studio1", "1000000", "1500000"], config, token);
        Assert.Equal(1_500_000, (await fixture.RegistryAsync()).Single(row => row.Name == "studio1").AllocatedBytes);
        await using var database = fixture.MigrationDatabase(1);
        Assert.Equal(request.Subject, (await database.AuthorizationGrants.SingleAsync(token)).Subject);
    }

    [Fact]
    public void Maintenance_refuses_missing_trial_terms_and_network_listeners()
    {
        var builder = WebApplication.CreateBuilder();
        var config = builder.Configuration;
        const string prefix = "ShutterSpool:Workspaces:Definitions:trial:";
        config["ShutterSpool:Security:Authority"] = config[prefix + "OwnerIssuer"] = "https://identity.example";
        config[prefix + "DashboardProvisioning"] = "true";
        config[prefix + "OwnerSubject"] = "";
        config[prefix + "RequireInvitationTerms"] = "true";
        Assert.Throws<InvalidOperationException>(() => ProvisioningWindow.Open(config, "trial"));
        config[prefix + "InvitationTermsText"] = "Synthetic trial";
        Assert.Equal("Synthetic trial", ProvisioningWindow.Open(config, "trial").Terms);
        config["Kestrel:Endpoints:Http:Url"] = "http://localhost:5000";
        Assert.Throws<InvalidOperationException>(() => ProvisioningWindow.Build(builder, "trial", "unused.sock"));
    }

    [Fact]
    public async Task Missing_static_build_returns_unavailable_without_exposing_a_path()
    {
        using var shell = new DashboardShell();
        File.Delete(Path.Combine(shell.Root, "operations-ui", "index.html"));
        await using var app = OperationsDashboard.Build(CreateBuilder(shell.Root));
        var token = TestContext.Current.CancellationToken;
        await app.StartAsync(token);
        using var client = CreateOperatorClient(app);
        using var response = await client.GetAsync("/", token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.DoesNotContain(shell.Root, await response.Content.ReadAsStringAsync(token));
    }

    [Fact]
    public async Task Dashboard_rejects_untrusted_origins_and_signs_out_even_without_a_registry()
    {
        var token = TestContext.Current.CancellationToken;
        using var shell = new DashboardShell();
        var builder = CreateBuilder(shell.Root);
        builder.Configuration["Operations:ServerOrigin"] = null;
        await using var app = OperationsDashboard.Build(builder);
        var options = app.Services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("OpenIdConnect");
        options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(
            new() { EndSessionEndpoint = "https://identity.example/logout" });
        await app.StartAsync(token);
        using var client = CreateOperatorClient(app);
        using var wrongHost = await client.GetAsync("https://other.example/", token);
        Assert.Equal(HttpStatusCode.BadRequest, wrongHost.StatusCode);
        using var failedLogin = await client.GetAsync("/signin-oidc?error=access_denied", token);
        Assert.Equal(HttpStatusCode.Forbidden, failedLogin.StatusCode);
        Assert.Contains("Sign-in failed", await failedLogin.Content.ReadAsStringAsync(token));

        string csrf = await LoadShellAsync(client, token);
        var snapshot = await client.GetFromJsonAsync<DashboardSnapshot>("/dashboard", token);
        Assert.Null(snapshot!.Workspaces);
        Assert.Null(snapshot.Window);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = csrf });
        client.DefaultRequestHeaders.Add("Origin", "https://other.example");
        using var rejected = await client.PostAsync("/logout", form, token);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        client.DefaultRequestHeaders.Remove("Origin");
        client.DefaultRequestHeaders.Add("Origin", client.BaseAddress!.GetLeftPart(UriPartial.Authority));
        using var logout = await client.PostAsync("/logout", form, token);
        Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
        Assert.StartsWith("https://identity.example/logout?", logout.Headers.Location!.AbsoluteUri);
        Assert.Contains("client_id=shutterspool-operations", logout.Headers.Location.Query);
        Assert.Contains(logout.Headers.GetValues("Set-Cookie"), value => value.StartsWith("__Host-ShutterSpool.Operations=;", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Operations:Origin", "https://operations.example/subpath")]
    [InlineData("Operations:Authority", "https://identity.example/realms/participants")]
    [InlineData("Operations:ClientSecret", "")]
    public void Invalid_dashboard_configuration_blocks_startup(string key, string value)
    {
        using var shell = new DashboardShell();
        var builder = CreateBuilder(shell.Root);
        builder.Configuration[key] = value;
        Assert.Throws<InvalidOperationException>(() => OperationsDashboard.Build(builder));
    }

    [Theory]
    [InlineData("https://server.example", true)]
    [InlineData("http://server:8080", true)]
    [InlineData("http://localhost:5089", true)]
    [InlineData("http://server.example", false)]
    [InlineData("http://server:8888", false)]
    [InlineData("https://user@server.example", false)]
    public async Task Readiness_only_contacts_trusted_endpoints(string origin, bool allowed)
    {
        var config = new ConfigurationManager { ["Operations:ServerOrigin"] = origin };
        var handler = new HealthHandler();
        using var health = new HttpClient(handler);
        using var executor = ProvisioningWindow.CreateClient();
        var page = new DashboardService(config, executor, health);
        var snapshot = await page.ReadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(allowed, snapshot.ServerReady);
        Assert.Equal(allowed ? new Uri(origin + "/health/ready") : null, handler.RequestUri);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Participant_outage_preserves_instance_settings(bool timeout)
    {
        var config = new ConfigurationManager
        {
            ["Operations:ServerOrigin"] = "https://server.example",
            ["ShutterSpool:CameraIngress:Hostname"] = "camera.example",
        };
        using var health = new HttpClient(new HealthHandler(timeout
            ? new TaskCanceledException() : new HttpRequestException()));
        using var executor = ProvisioningWindow.CreateClient();
        var service = new DashboardService(config, executor, health);
        var snapshot = await service.ReadAsync(TestContext.Current.CancellationToken);
        Assert.False(snapshot.ServerReady);
        Assert.Equal("camera.example", snapshot.Settings.CameraHost);
    }

    [Fact]
    public async Task Closed_window_distinguishes_unconfirmed_input_from_an_unknown_submission_result()
    {
        var token = TestContext.Current.CancellationToken;
        using var closed = ProvisioningWindow.CreateClient(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()));
        using var readiness = new HttpClient(new HealthHandler());
        var page = new DashboardService(new ConfigurationManager(), closed, readiness);
        var request = new ProvisionRequest(Guid.NewGuid(), Guid.NewGuid().ToString(), false);
        var invalid = await page.ProvisionAsync(request, "operator-id", token);
        Assert.Contains("confirm verification", invalid.Problem);
        var unknown = await page.ProvisionAsync(request with { Confirmed = true }, "operator-id", token);
        Assert.Contains("No reply", unknown.Problem);
        Assert.Null(unknown.Outcome);
    }

    private static WebApplicationBuilder CreateBuilder(string root)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = root,
            EnvironmentName = "Production",
            ApplicationName = typeof(OperationsDashboard).Assembly.GetName().Name,
        });
        builder.Configuration["ShutterSpool:Security:Authority"] = "https://identity.example/realms/participants";
        builder.Configuration["Operations:Origin"] = "https://operations.example";
        builder.Configuration["Operations:Authority"] = "https://identity.example/realms/operators";
        builder.Configuration["Operations:ClientSecret"] = "synthetic-secret";
        builder.WebHost.UseTestServer();
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        return builder;
    }

    private static HttpClient CreateOperatorClient(WebApplication app)
    {
        var client = app.GetTestClient();
        client.BaseAddress = new Uri("https://operations.example");
        var cookie = app.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get("Cookies");
        var identity = new ClaimsIdentity([new Claim("sub", "operator-id"), new Claim(ClaimTypes.Role, "operator")], "Cookies");
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), "Cookies");
        client.DefaultRequestHeaders.Add("Cookie", $"{cookie.Cookie.Name}={cookie.TicketDataFormat.Protect(ticket)}");
        return client;
    }

    private sealed class DashboardShell : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory().FullName;

        public DashboardShell()
        {
            string root = Directory.CreateDirectory(Path.Combine(Root, "operations-ui")).FullName;
            File.WriteAllText(Path.Combine(root, "index.html"), "<head><script src=\"/app.js\"></script></head>");
            File.WriteAllText(Path.Combine(root, "app.js"), "/* synthetic dashboard */");
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private static async Task<string> LoadShellAsync(HttpClient client, CancellationToken token)
    {
        using var page = await client.GetAsync("/", token);
        string html = await page.Content.ReadAsStringAsync(token);
        string policy = Assert.Single(page.Headers.GetValues("Content-Security-Policy"));
        string nonce = policy.Split("'nonce-")[1].Split('\'')[0];
        Assert.Contains($"<script nonce=\"{nonce}\"", html);
        Assert.Contains("synthetic dashboard", await client.GetStringAsync("/app.js", token));
        using var direct = await client.GetAsync("/index.html", token);
        Assert.Equal(HttpStatusCode.NotFound, direct.StatusCode);
        string cookies = string.Join("; ", page.Headers.GetValues("Set-Cookie").Select(item => item.Split(';')[0]));
        client.DefaultRequestHeaders.Add("Cookie", cookies);
        return html.Split("name=\"csrf-token\" content=\"")[1].Split('"')[0];
    }

    private static async Task SubmitDashboardAsync(IConfiguration config, HttpClient executor, OwnerAssignment assignment, CancellationToken token)
    {
        using var shell = new DashboardShell();
        var builder = CreateBuilder(shell.Root);
        builder.Configuration.AddConfiguration(config);
        builder.Configuration["Operations:ServerOrigin"] = "https://server.example";
        builder.Services.AddSingleton(executor);
        builder.Services.AddKeyedSingleton("readiness", new HttpClient(new HealthHandler()));
        await using var app = OperationsDashboard.Build(builder);
        await app.StartAsync(token);
        using var client = CreateOperatorClient(app);
        using var page = await client.GetAsync("/dashboard", token);
        Assert.Equal("strict-origin", Assert.Single(page.Headers.GetValues("Referrer-Policy")));
        string json = await page.Content.ReadAsStringAsync(token);
        var snapshot = JsonSerializer.Deserialize<DashboardSnapshot>(json, JsonSerializerOptions.Web)!;
        Assert.Equal("studio1", snapshot.Window!.Name);
        Assert.True(snapshot.ServerReady);
        Assert.Equal("studio0", Assert.Single(snapshot.Workspaces!).Name);
        Assert.DoesNotContain("synthetic-secret", json);
        Assert.DoesNotContain(config["ShutterSpool:Security:EncryptionKey"]!, json);
        client.DefaultRequestHeaders.Add("Origin", client.BaseAddress!.GetLeftPart(UriPartial.Authority));
        var request = new ProvisionRequest(assignment.Window, assignment.Subject, true);
        using var response = await client.PostAsJsonAsync("/provision", request, token);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        client.DefaultRequestHeaders.Add("RequestVerificationToken", await LoadShellAsync(client, token));
        using var stale = await client.PostAsJsonAsync("/provision", request with { Window = Guid.NewGuid() }, token);
        var refused = await stale.Content.ReadFromJsonAsync<ProvisionResult>(token);
        Assert.Null(refused!.Outcome);
        Assert.Contains("Check the window", refused.Problem);
        using var result = await client.PostAsJsonAsync("/provision", request, token);
        var receipt = await result.Content.ReadFromJsonAsync<ProvisionResult>(token);
        Assert.Contains(assignment.Subject, receipt!.Outcome);
        Assert.Null((await client.GetFromJsonAsync<DashboardSnapshot>("/dashboard", token))!.Window);
    }

    private sealed class HealthHandler(Exception? failure = null) : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            RequestUri = request.RequestUri;
            if (failure != null) return Task.FromException<HttpResponseMessage>(failure);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }
}
