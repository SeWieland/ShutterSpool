using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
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
        await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() =>
            window.AssignAsync(config, request with { Confirmed = false }, token));
        await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() =>
            window.AssignAsync(config, request with { Window = Guid.NewGuid() }, token));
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

    private static async Task SubmitPageAsync(IConfiguration config, HttpClient executor, OwnerAssignment assignment, CancellationToken token)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(OperationsDashboard).Assembly.GetName().Name,
        });
        builder.Configuration.AddConfiguration(config);
        builder.Configuration["Operations:Origin"] = "https://operations.example";
        builder.Configuration["Operations:Authority"] = "https://identity.example/realms/operators";
        builder.Configuration["Operations:ClientSecret"] = "synthetic-secret";
        builder.WebHost.UseTestServer();
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddSingleton(executor);
        builder.Services.AddKeyedSingleton("readiness", new HttpClient(new HealthHandler()));
        await using var app = OperationsDashboard.Build(builder);
        await app.StartAsync(token);
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("https://operations.example");
        var cookie = app.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get("Cookies");
        var identity = new ClaimsIdentity([new Claim("sub", "operator-id"), new Claim(ClaimTypes.Role, "operator")], "Cookies");
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), "Cookies");
        client.DefaultRequestHeaders.Add("Cookie", $"{cookie.Cookie.Name}={cookie.TicketDataFormat.Protect(ticket)}");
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
        client.DefaultRequestHeaders.Add("Origin", client.BaseAddress.GetLeftPart(UriPartial.Authority));
        using var response = await client.PostAsync("/?handler=Provision", new FormUrlEncodedContent([]), token);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        string csrf = html.Split("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"")[1].Split('"')[0];
        string cookies = string.Join("; ", page.Headers.GetValues("Set-Cookie").Select(item => item.Split(';')[0]));
        client.DefaultRequestHeaders.Add("Cookie", cookies);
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
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
    }
}
