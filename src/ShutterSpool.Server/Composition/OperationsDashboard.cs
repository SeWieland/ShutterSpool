using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ShutterSpool.Infrastructure.Composition;
using ShutterSpool.Server.Security;

namespace ShutterSpool.Server.Composition;

internal static class OperationsDashboard
{
    internal static async Task<int> RunAsync(WebApplicationBuilder builder)
    {
        await using var app = Build(builder);
        await app.RunAsync();
        return 0;
    }

    internal static WebApplication Build(WebApplicationBuilder builder)
    {
        if (!Uri.TryCreate(builder.Configuration["Operations:Origin"], UriKind.Absolute, out Uri? origin)
            || origin.Scheme != "https" || origin.AbsoluteUri != origin.GetLeftPart(UriPartial.Authority) + "/"
            || origin.UserInfo.Length != 0)
            throw new InvalidOperationException("Set Operations:Origin to the dedicated HTTPS dashboard origin.");

        builder.Configuration["AllowedHosts"] = origin.Host;
        builder.Logging.ClearProviders(); // Keep callbacks, query strings and provider failures out of host logs.
        builder.Services.AddOperatorAuthentication(builder.Configuration);
        builder.Services.AddRazorPages();
        builder.Services.AddAntiforgery(options => options.Cookie.SecurePolicy = CookieSecurePolicy.Always);
        builder.Services.TryAddSingleton(_ => ProvisioningWindow.CreateClient());
        builder.Services.TryAddKeyedSingleton("readiness", (_, _) =>
            new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false })
            { Timeout = TimeSpan.FromSeconds(3) });
        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            var request = context.Request;
            if (!string.Equals(request.Host.Value, origin.Authority, StringComparison.OrdinalIgnoreCase)
                || HttpMethods.IsPost(request.Method) && request.Headers.Origin != origin.GetLeftPart(UriPartial.Authority))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            // The operator's TLS proxy preserves Host. Never infer the public callback from forwarding headers.
            request.Scheme = "https";
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'self'; img-src 'self'; frame-ancestors 'none'; base-uri 'none'";
            // Same-origin form posts need an Origin header. Keep callback paths and queries private.
            context.Response.Headers["Referrer-Policy"] = "strict-origin";
            await next();
        });
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapRazorPages().RequireAuthorization();
        app.MapGet("/mark.svg", () => Results.Stream(
            typeof(OperationsDashboard).Assembly.GetManifestResourceStream("Operations.Mark")!, "image/svg+xml"));
        app.MapGet("/operations.css", () => Results.Stream(
            typeof(OperationsDashboard).Assembly.GetManifestResourceStream("ShutterSpool.Server.Pages.operations.css")!, "text/css"));
        app.MapGet("/signed-out", () => Results.Content(
            "<title>ShutterSpool</title><p>You signed out of operations.</p><a href='/'>Sign in</a>", "text/html"));
        return app;
    }
}

public sealed class OperationsPage(IConfiguration configuration, HttpClient executor,
    [FromKeyedServices("readiness")] HttpClient readiness) : PageModel
{
    internal bool ServerReady { get; private set; }
    internal List<OperationsWorkspace>? Workspaces { get; private set; }
    internal ProvisioningWindow? Window { get; private set; }
    internal long Budget => configuration.GetValue<long>("ShutterSpool:Workspaces:UsableCapacityBytes");
    internal string? Setting(string key) => configuration["ShutterSpool:" + key];
    internal IEnumerable<IConfigurationSection> Slots => configuration.GetSection("ShutterSpool:Workspaces:Definitions")
        .GetChildren().Where(slot => slot.GetValue<bool>("DashboardProvisioning") && slot["OwnerSubject"] == ""
            && Workspaces?.All(workspace => workspace.Name != slot.Key) == true);

    [TempData] public string? Outcome { get; set; }
    [TempData] public string? Problem { get; set; }
    [TempData] public string? AttemptedSubject { get; set; }
    [TempData] public string? AttemptedWindow { get; set; }

    public async Task OnGetAsync(CancellationToken token)
    {
        var health = CheckReadinessAsync(token);
        try
        {
            Workspaces = await OperationsInventory.ReadAsync(configuration, token);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(3));
            var current = await executor.GetFromJsonAsync<ProvisioningWindow>("/", limit.Token);
            if (current is not null && Workspaces.All(item => item.Name != current.Name || !item.Ready)
                && current.Issuer == Setting("Security:Authority"))
                Window = current;
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            // A stopped executor is normal. Unavailable registry data must never look like an empty installation.
        }
        ServerReady = await health;
    }

    private async Task<bool> CheckReadinessAsync(CancellationToken token)
    {
        try
        {
            if (!Uri.TryCreate(configuration["Operations:ServerOrigin"], UriKind.Absolute, out var origin)
                || origin.UserInfo.Length != 0 || !IsReadinessTransportAllowed(origin))
                return false;
            using var response = await readiness.GetAsync(new Uri(origin, "/health/ready"), HttpCompletionOption.ResponseHeadersRead, token);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException) { return false; }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return false; }
    }

    // The local AppHost and the private Compose service expose an unauthenticated status endpoint.
    private static bool IsReadinessTransportAllowed(Uri origin) =>
        origin.Scheme == Uri.UriSchemeHttps || origin.Scheme == Uri.UriSchemeHttp
        && (origin.IsLoopback || origin.Authority == "server:8080");

    public IActionResult OnPostLogout() => SignOut(new AuthenticationProperties { RedirectUri = "/signed-out" },
        "Cookies", "OpenIdConnect");

    public async Task<IActionResult> OnPostProvisionAsync(Guid window, string subject, bool confirmed, CancellationToken token)
    {
        if (!ModelState.IsValid || window == Guid.Empty || !confirmed || !Guid.TryParseExact(subject, "D", out Guid id)
            || id == Guid.Empty || subject != id.ToString())
        {
            Problem = "Enter the exact lowercase Keycloak user ID and confirm verification and assent.";
            AttemptedWindow = window.ToString();
            AttemptedSubject = subject is { Length: <= 64 } ? subject : null;
            return LocalRedirect("/#setup");
        }
        var assignment = new OwnerAssignment(window, subject, confirmed, User.FindFirst("sub")!.Value);
        try
        {
            using var response = await executor.PostAsJsonAsync("/", assignment, token);
            if (response.IsSuccessStatusCode)
            {
                string? slot = await response.Content.ReadFromJsonAsync<string>(token);
                Outcome = $"Provisioned {slot} for initial Owner {subject}. Close the maintenance window and verify recovery before reopening traffic.";
            }
            else
                Problem = "Provisioning did not complete. Check the window, stopped writers, allocation and original Owner before retrying.";
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            Problem = "No reply from maintenance. Check the registry and setup audit before retrying with the same Owner.";
        }
        return LocalRedirect("/#setup");
    }
}
