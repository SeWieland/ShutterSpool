using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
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
        await SubmitPageAsync(config, executor, request, token);
        Assert.Equal(2, (await fixture.RegistryAsync()).Length);
        await window.AssignAsync(config, request, token);
        await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() =>
            window.AssignAsync(config, request with { Subject = Guid.NewGuid().ToString() }, token));
        Assert.Equal(2, (await fixture.RegistryAsync()).Length);
        await using var database = fixture.MigrationDatabase(1);
        Assert.Equal(request.Subject, (await database.AuthorizationGrants.SingleAsync(token)).Subject);
    }

    [Fact]
    public async Task Dashboard_rejects_untrusted_origins_and_signs_out_even_without_a_registry()
    {
        var token = TestContext.Current.CancellationToken;
        var builder = CreateBuilder();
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

        using var page = await client.GetAsync("/", token);
        string html = await page.Content.ReadAsStringAsync(token);
        Assert.Contains("Registry unavailable", html);
        Assert.DoesNotContain("First Owner setup", html);
        string csrf = AddAntiforgeryCookie(client, page, html);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = csrf });
        client.DefaultRequestHeaders.Add("Origin", "https://other.example");
        using var rejected = await client.PostAsync("/?handler=Logout", form, token);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        client.DefaultRequestHeaders.Remove("Origin");
        client.DefaultRequestHeaders.Add("Origin", client.BaseAddress!.GetLeftPart(UriPartial.Authority));
        using var logout = await client.PostAsync("/?handler=Logout", form, token);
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
        var builder = CreateBuilder();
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
        var page = new OperationsPage(config, executor, health);
        await page.OnGetAsync(TestContext.Current.CancellationToken);
        Assert.Equal(allowed, page.ServerReady);
        Assert.Equal(allowed ? new Uri(origin + "/health/ready") : null, handler.RequestUri);
    }

    [Fact]
    public async Task Closed_window_distinguishes_unconfirmed_input_from_an_unknown_submission_result()
    {
        var token = TestContext.Current.CancellationToken;
        using var closed = ProvisioningWindow.CreateClient(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()));
        using var readiness = new HttpClient(new HealthHandler());
        var page = new OperationsPage(new ConfigurationManager(), closed, readiness)
        {
            PageContext = new PageContext { HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "operator-id")], "Cookies")),
            } },
        };
        Guid window = Guid.NewGuid();
        string subject = Guid.NewGuid().ToString();
        await page.OnPostProvisionAsync(window, subject, false, token);
        Assert.Contains("confirm verification", page.Problem);
        Assert.Equal(window.ToString(), page.AttemptedWindow);
        Assert.Equal(subject, page.AttemptedSubject);
        await page.OnPostProvisionAsync(window, subject, true, token);
        Assert.Contains("No reply", page.Problem);
        Assert.Null(page.Outcome);
    }

    private static WebApplicationBuilder CreateBuilder()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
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

    private static string AddAntiforgeryCookie(HttpClient client, HttpResponseMessage page, string html)
    {
        string cookies = string.Join("; ", page.Headers.GetValues("Set-Cookie").Select(item => item.Split(';')[0]));
        client.DefaultRequestHeaders.Add("Cookie", cookies);
        return html.Split("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"")[1].Split('"')[0];
    }

    private static async Task SubmitPageAsync(IConfiguration config, HttpClient executor, OwnerAssignment assignment, CancellationToken token)
    {
        var builder = CreateBuilder();
        builder.Configuration.AddConfiguration(config);
        builder.Configuration["Operations:ServerOrigin"] = "https://server.example";
        builder.Services.AddSingleton(executor);
        builder.Services.AddKeyedSingleton("readiness", new HttpClient(new HealthHandler()));
        await using var app = OperationsDashboard.Build(builder);
        await app.StartAsync(token);
        using var client = CreateOperatorClient(app);
        using var page = await client.GetAsync("/", token);
        Assert.Equal("strict-origin", Assert.Single(page.Headers.GetValues("Referrer-Policy")));
        string html = await page.Content.ReadAsStringAsync(token);
        Assert.Contains("Provision studio1", html);
        Assert.Contains("trial assent", html);
        Assert.Contains("Server ready", html);
        Assert.Contains("studio0", html);
        Assert.Contains("__RequestVerificationToken", html);
        Assert.DoesNotContain("synthetic-secret", html);
        Assert.DoesNotContain(config["ShutterSpool:Security:EncryptionKey"]!, html);
        Assert.Contains("progress", await client.GetStringAsync("/operations.css", token));
        client.DefaultRequestHeaders.Add("Origin", client.BaseAddress!.GetLeftPart(UriPartial.Authority));
        using var response = await client.PostAsync("/?handler=Provision", new FormUrlEncodedContent([]), token);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        string csrf = AddAntiforgeryCookie(client, page, html);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["window"] = assignment.Window.ToString(), ["subject"] = assignment.Subject, ["confirmed"] = "true",
            ["__RequestVerificationToken"] = csrf,
        });
        using var result = await client.PostAsync("/?handler=Provision", form, token);
        Assert.Equal(HttpStatusCode.Redirect, result.StatusCode);
        Assert.DoesNotContain("Provision studio1", await client.GetStringAsync("/", token));
    }

    private sealed class HealthHandler : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            RequestUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }
}
