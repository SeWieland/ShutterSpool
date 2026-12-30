using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.FileProviders;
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
        builder.Services.AddScoped<DashboardService>();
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
            context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self'; connect-src 'self'; script-src 'self'; frame-ancestors 'none'; base-uri 'none'";
            // Same-origin form posts need an Origin header. Keep callback paths and queries private.
            context.Response.Headers["Referrer-Policy"] = "strict-origin";
            await next();
        });
        app.UseAuthentication();
        app.UseAuthorization();
        var root = Path.GetFullPath("operations-ui", app.Environment.ContentRootPath);
        if (app.Environment.IsDevelopment())
            root = Path.GetFullPath("../ShutterSpool.Operations.Web/.output/public", app.Environment.ContentRootPath);
        if (Directory.Exists(root))
        {
            var types = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
            types.Mappings.Remove(".html");
            app.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = new PhysicalFileProvider(root),
                ContentTypeProvider = types,
            });
        }
        app.MapGet("/", async (HttpContext context, IAntiforgery antiforgery) =>
        {
            string index = Path.Combine(root, "index.html");
            if (!File.Exists(index))
                return Results.Text("Operations UI unavailable. Build the operations client and restart the dashboard.",
                    statusCode: StatusCodes.Status503ServiceUnavailable);

            string html = await File.ReadAllTextAsync(index, context.RequestAborted);
            string? csrf = antiforgery.GetAndStoreTokens(context).RequestToken;
            html = html.Replace("</head>", $"<meta name=\"csrf-token\" content=\"{csrf}\"></head>", StringComparison.Ordinal);
            string nonce = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
            context.Response.Headers.ContentSecurityPolicy = context.Response.Headers.ContentSecurityPolicy.ToString()
                .Replace("script-src 'self'", $"script-src 'self' 'nonce-{nonce}'", StringComparison.Ordinal);
            return Results.Content(html.Replace("<script", $"<script nonce=\"{nonce}\"", StringComparison.Ordinal), "text/html");
        }).RequireAuthorization();
        MapApi(app);
        app.MapPost("/logout", async (HttpContext context, [FromServices] IAntiforgery antiforgery) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest();
            return Results.SignOut(new AuthenticationProperties { RedirectUri = "/signed-out" }, ["Cookies", "OpenIdConnect"]);
        }).RequireAuthorization();
        app.MapGet("/signed-out", () => Results.Content(
            "<title>ShutterSpool</title><p>You signed out of operations.</p><a href='/'>Sign in</a>", "text/html"));
        return app;
    }

    internal static void MapApi(WebApplication app)
    {
        var api = app.MapGroup("").WithGroupName("operations").RequireAuthorization();
        api.MapGet("/dashboard", ([FromServices] DashboardService service, CancellationToken token) =>
            service.ReadAsync(token));
        api.MapPost("/provision", async (ProvisionRequest request, HttpContext context, [FromServices] IAntiforgery antiforgery,
            [FromServices] DashboardService service, CancellationToken token) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest();
            return Results.Ok(await service.ProvisionAsync(request, context.User.FindFirst("sub")!.Value, token));
        }).Produces<ProvisionResult>();
    }
}

internal sealed record DashboardSnapshot(DateTimeOffset CheckedAt, bool ServerReady, long Budget,
    DashboardWorkspace[]? Workspaces, DashboardSlot[] Slots, ProvisioningWindow? Window, InstanceSettings Settings);
internal sealed record DashboardWorkspace(string Name, long AllocatedBytes, bool Ready, DashboardMetrics? Metrics);
internal sealed record DashboardMetrics(long Accepted, long Delivered, long Queued, long Failures,
    long? QuotaBytes, long? UsedBytes, DateTimeOffset? ObservedAt);
internal sealed record DashboardSlot(string Name, long Allocation);
internal sealed record InstanceSettings(string? CameraHost, string? ParticipantIssuer, string? PrewarmMode,
    string? ConcurrentPreviews, string? BackgroundPreviews, string? ShutdownTimeout, long? ReservedBytes, string? OperatorIssuer);
internal sealed record ProvisionRequest(Guid Window, string Subject, bool Confirmed);
internal sealed record ProvisionResult(string? Outcome, string? Problem);

internal sealed class DashboardService(IConfiguration configuration, HttpClient executor,
    [FromKeyedServices("readiness")] HttpClient readiness)
{
    internal async Task<DashboardSnapshot> ReadAsync(CancellationToken token)
    {
        var settings = configuration.GetSection("ShutterSpool");
        List<OperationsWorkspace>? rows = null;
        ProvisioningWindow? window = null;
        var health = CheckReadinessAsync(token);
        try
        {
            rows = await OperationsInventory.ReadAsync(configuration, token);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(3));
            var current = await executor.GetFromJsonAsync<ProvisioningWindow>("/", limit.Token);
            if (current is not null && rows.All(item => item.Name != current.Name || !item.Ready)
                && current.Issuer == settings["Security:Authority"])
                window = current;
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            // A stopped executor is normal. Unavailable registry data must never look like an empty installation.
        }
        var slots = settings.GetSection("Workspaces:Definitions").GetChildren()
            .Where(slot => slot.GetValue<bool>("DashboardProvisioning") && slot["OwnerSubject"] == ""
                && rows?.All(row => row.Name != slot.Key) == true)
            .Select(slot => new DashboardSlot(slot.Key, slot.GetValue<long>("AllocatedBytes"))).ToArray();
        var workspaces = rows?.Select(row => new DashboardWorkspace(row.Name, row.AllocatedBytes, row.Ready,
            row.Metrics is { } m ? new DashboardMetrics(m.Accepted, m.Delivered, m.Queued, m.Failures,
                m.QuotaBytes, m.UsedBytes, m.ObservedAt) : null)).ToArray();
        bool ready = await health;
        return new(DateTimeOffset.UtcNow, ready, settings.GetValue<long>("Workspaces:UsableCapacityBytes"),
            workspaces, slots, window, new(settings["CameraIngress:Hostname"], settings["Security:Authority"],
                settings["Preview:PrewarmMode"], settings["Preview:MaxConcurrentGenerations"],
                settings["Preview:MaxConcurrentBackgroundGenerations"], settings["ShutdownTimeoutSeconds"],
                settings.GetValue<long?>("Spool:ReservedBytes"), configuration["Operations:Authority"]));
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

    internal async Task<ProvisionResult> ProvisionAsync(ProvisionRequest request, string actor, CancellationToken token)
    {
        var (window, subject, confirmed) = request;
        if (window == Guid.Empty || !confirmed || !Guid.TryParseExact(subject, "D", out Guid id)
            || id == Guid.Empty || subject != id.ToString())
            return new(null, "Enter the exact lowercase Keycloak user ID and confirm verification and assent.");

        var assignment = new OwnerAssignment(window, subject, confirmed, actor);
        try
        {
            using var response = await executor.PostAsJsonAsync("/", assignment, token);
            if (response.IsSuccessStatusCode)
            {
                string? slot = await response.Content.ReadFromJsonAsync<string>(token);
                return new($"Provisioned {slot} for initial Owner {subject}. Close the maintenance window and verify recovery before reopening traffic.", null);
            }
            else
                return new(null, "Provisioning did not complete. Check the window, stopped writers, allocation and original Owner before retrying.");
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            return new(null, "No reply from maintenance. Check the registry and setup audit before retrying with the same Owner.");
        }
    }
}
