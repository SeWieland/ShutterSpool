using Npgsql;
using ShutterSpool.Application.Workspaces;
using ShutterSpool.Server.Api.Workspaces;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using System.Net;
using ShutterSpool.Application.Preview;
using ShutterSpool.Application.Sources;
using ShutterSpool.Infrastructure.Composition;
using ShutterSpool.Server.Api.Auth;
using ShutterSpool.Server.Api.CameraIngress;
using ShutterSpool.Server.Api.Captures;
using ShutterSpool.Server.Api.Collections;
using ShutterSpool.Server.Api.Deliveries;
using ShutterSpool.Server.Api.Destinations;
using ShutterSpool.Server.Api.Live;
using ShutterSpool.Server.Api.Previews;
using ShutterSpool.Server.Api.Retention;
using ShutterSpool.Server.Api.Routing;
using ShutterSpool.Server.Api.Sources;
using ShutterSpool.Server.Hosting;
using ShutterSpool.Server.Security;
using ShutterSpool.ServiceDefaults;
using System.Text.Json.Serialization;
using KestrelServerOptions = Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions;
using ListenOptions = Microsoft.AspNetCore.Server.Kestrel.Core.ListenOptions;

namespace ShutterSpool.Server.Composition;

internal static class ServerComposition
{
    internal static bool IsGeneratingOpenApi => System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name == "GetDocument.Insider";

    public static async Task<int> RunWorkspaceOperatorAsync(string[] args, IConfiguration configuration)
    {
        try
        {
            await WorkspaceOperator.RunAsync(args, configuration, CancellationToken.None);
            Console.WriteLine("The explicit workspace operation completed. Validate recovery and storage qualification before opening traffic.");
            return 0;
        }
        catch (WorkspaceOperator.RefusedException exception)
        {
            Console.Error.WriteLine($"Workspace operation refused: {exception.Message}");
            return 1;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Workspace operation failed ({exception.GetType().Name}). Targets remain preserved; inspect operator configuration and reconcile the same operation.");
            return 1;
        }
    }

    public static void AddShutterSpoolServer(this WebApplicationBuilder builder)
    {
        RuntimeConfiguration.ValidatePackaged(builder.Configuration);
        TimeSpan shutdownTimeout = TimeSpan.FromSeconds(builder.Configuration.GetValue<int?>("ShutterSpool:ShutdownTimeoutSeconds") ?? 120);
        if (shutdownTimeout <= TimeSpan.Zero) throw new InvalidOperationException("The Server shutdown timeout must be positive.");
        builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = shutdownTimeout);
        ConfigureForwardedHeaders(builder);
        CameraIngressSettings cameraIngress = IsGeneratingOpenApi
            ? new()
            : builder.Configuration.GetSection("ShutterSpool:CameraIngress").Get<CameraIngressSettings>() ?? new();
        cameraIngress.Validate();
        builder.Services.AddSingleton(cameraIngress);
        builder.Services.AddSingleton<DownloadSlots>();
        builder.Services.AddScoped<PreviewPublicationAccess>();
        builder.Services.AddRateLimiter(options =>
        {
            options.AddConcurrencyLimiter(FocusPreviewEndpoint.PolicyName, limit =>
                limit.PermitLimit = builder.Configuration.GetValue("ShutterSpool:Preview:MaxConcurrentGenerations",
                    new PreviewSettings().MaxConcurrentGenerations));
            options.OnRejected = (context, _) => new(Results.Problem(statusCode: 503, title: "Focus preview busy")
                .ExecuteAsync(context.HttpContext));
        });
        string? configuredMinimum = builder.Configuration["ShutterSpool:CameraCredentials:MinimumPasswordLength"];
        var cameraCredentialPolicy = new CameraCredentialPolicy();
        if (configuredMinimum is not null)
        {
            if (!int.TryParse(configuredMinimum, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out int minimum))
                throw new InvalidOperationException("Camera credential minimum password length must be an integer from 1 to 128.");
            cameraCredentialPolicy.MinimumLength = minimum;
        }
        cameraCredentialPolicy.Validate();
        builder.Services.AddSingleton(cameraCredentialPolicy);
        builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
        if (cameraIngress.Enabled) ConfigureCameraListener(builder, cameraIngress);
        builder.AddServiceDefaults();
        builder.Services.AddOpenApi();
        if (IsGeneratingOpenApi)
            builder.Services.AddOpenApi("operations", options => options.ShouldInclude = api => api.GroupName == "operations");
        builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
        {
            context.ProblemDetails.Extensions.TryAdd("errorCode", context.ProblemDetails.Status switch
            {
                StatusCodes.Status400BadRequest => "INVALID_REQUEST",
                StatusCodes.Status401Unauthorized => "AUTHENTICATION_REQUIRED",
                StatusCodes.Status403Forbidden => "ACCESS_DENIED",
                StatusCodes.Status404NotFound => "RESOURCE_NOT_FOUND",
                StatusCodes.Status409Conflict => "CONFLICT",
                StatusCodes.Status413PayloadTooLarge => "REQUEST_TOO_LARGE",
                StatusCodes.Status503ServiceUnavailable => "DEPENDENCY_UNAVAILABLE",
                _ => "INTERNAL_ERROR",
            });
        });
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
            options.SerializerOptions.RespectRequiredConstructorParameters = true;
            options.SerializerOptions.RespectNullableAnnotations = true;
        });
        builder.Services.AddShutterSpoolSecurity(builder.Configuration);
        builder.Services.AddSingleton<LiveChangeBuffer>();
        builder.Services.AddScoped(provider => new LiveChangeNotifier(
            provider.GetRequiredService<LiveChangeBuffer>(), provider.GetRequiredService<WorkspaceContext>()));
        builder.Services.AddSingleton<RetentionTelemetry>();
        builder.Services.AddHostedService(services => services.GetRequiredService<LiveChangeBuffer>());
        builder.Services.AddScoped<ShutterSpool.Application.Ingress.ICameraTransferActivityPublisher>(services =>
            services.GetRequiredService<LiveChangeNotifier>());
        builder.Services.AddScoped<IPreviewActivityPublisher>(services => services.GetRequiredService<LiveChangeNotifier>());
        builder.Services.AddSingleton(provider => new SourceAuthenticationObservationWorker(
            provider.GetRequiredService<IServiceScopeFactory>(), new LiveChangeNotifier(
                provider.GetRequiredService<LiveChangeBuffer>(), null),
            provider.GetRequiredService<ILogger<SourceAuthenticationObservationWorker>>()));
        builder.Services.AddScoped<ShutterSpool.Application.Sources.ISourceAuthenticationObservationRecorder, ScopedSourceAuthenticationRecorder>();
        builder.Services.AddShutterSpoolInfrastructure(builder.Configuration);
        string? databaseConnection = builder.Configuration.GetConnectionString("shutterspool-control");
        if (!string.IsNullOrWhiteSpace(databaseConnection))
        {
            builder.Services.AddSingleton(_ => new PostgresReadinessCheck(NpgsqlDataSource.Create(databaseConnection)));
            builder.Services.AddHealthChecks().AddCheck<PostgresReadinessCheck>("postgres", tags: ["ready"]);
        }
        builder.Services.AddHybridCache(options =>
        {
            options.MaximumPayloadBytes = 4_096;
            options.MaximumKeyLength = 200;
        });
        builder.Services.AddSingleton<SourceDisplayCacheKeys>();
        builder.Services.AddScoped<SourceDisplayCache>();
        AddHostedWorkers(builder);
    }

    private static void ConfigureForwardedHeaders(WebApplicationBuilder builder)
    {
        string[] trustedProxyNetworks = builder.Configuration.GetSection("ShutterSpool:ForwardedHeaders:KnownNetworks").Get<string[]>() ?? [];
        if (trustedProxyNetworks.Length == 0) return;

        builder.Services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
            foreach (string network in trustedProxyNetworks)
                options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
        });
    }

    private static void AddHostedWorkers(WebApplicationBuilder builder)
    {
        if (IsGeneratingOpenApi) return;
        builder.Services.AddHostedService(services => services.GetRequiredService<SourceAuthenticationObservationWorker>());
        builder.Services.AddHostedService<MetadataWorker>();
        builder.Services.AddHostedService<CaptureGroupingWorker>();
        builder.Services.AddHostedService<CaptureReleaseWorker>();
        builder.Services.AddHostedService<CaptureRoutingWorker>();
        builder.Services.AddHostedService<CaptureDeliveryWorker>();
        builder.Services.AddHostedService<RetentionRemovalWorker>();
        var preview = builder.Configuration.GetSection("ShutterSpool:Preview").Get<PreviewSettings>() ?? new();
        // Startup verifies that the configured workspace names match the frozen ready inventory.
        int workspaceCount = builder.Configuration.GetSection("ShutterSpool:Workspaces:Definitions").GetChildren().Count();
        int prewarmConcurrency = Math.Min(preview.EffectiveBackgroundConcurrency, Math.Max(1, workspaceCount));
        if (preview.PrewarmMode != PreviewPrewarmMode.Off && prewarmConcurrency > 0)
            builder.Services.AddHostedService(services => new PreviewPrewarmWorker(
                services.GetRequiredService<IServiceScopeFactory>(), services.GetRequiredService<ILogger<PreviewPrewarmWorker>>(),
                prewarmConcurrency));
    }

    public static Task InitializeShutterSpoolServerAsync(this WebApplication app) =>
        app.Services.InitializeShutterSpoolAsync(app.Configuration, app.Lifetime.ApplicationStopping);

    public static void MapShutterSpoolServer(this WebApplication app)
    {
        app.UseForwardedHeaders();
        app.Use(LimitManagementRequestBodyAsync);
        CameraIngressSettings cameraIngress = app.Services.GetRequiredService<CameraIngressSettings>();
        if (cameraIngress.Enabled)
        {
            app.Use(async (context, next) =>
            {
                int port = context.Connection.LocalPort;
                if (port == cameraIngress.InternalPort && !context.Request.Path.StartsWithSegments("/internal/camera")
                    && context.Request.Path != "/health" && context.Request.Path != "/health/live" && context.Request.Path != "/health/ready")
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }
                await next(context);
            });
        }
        app.UseExceptionHandler(handler => handler.Run(WriteExceptionProblemAsync));
        app.UseCors();
        app.MapOpenApi();
        if (IsGeneratingOpenApi) OperationsDashboard.MapApi(app);
        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.UseAuthentication();
        app.UseMiddleware<WorkspaceIngressMiddleware>();
        app.UseMiddleware<WorkspaceSelectionMiddleware>();
        app.UseMiddleware<WorkspaceLiveTokenMiddleware>();
        app.UseMiddleware<SecurityAuditMiddleware>();
        app.UseAuthorization();
        app.UseRateLimiter();

        app.MapAuthConfig();

        app.MapWorkspaceEndpoints();
        var management = app.MapManagementGroup();
        management.WithMetadata(new Microsoft.AspNetCore.Mvc.ProducesResponseTypeAttribute(typeof(Microsoft.AspNetCore.Mvc.ProblemDetails), StatusCodes.Status401Unauthorized),
            new Microsoft.AspNetCore.Mvc.ProducesResponseTypeAttribute(typeof(Microsoft.AspNetCore.Mvc.ProblemDetails), StatusCodes.Status403Forbidden),
            new Microsoft.AspNetCore.Mvc.ProducesResponseTypeAttribute(typeof(Microsoft.AspNetCore.Mvc.ProblemDetails), StatusCodes.Status503ServiceUnavailable));
        management.MapGet("/status", () => Results.Ok()).RequireAuthorization(WorkspacePolicies.Member);
        management.MapWorkspaceAccessEndpoints();
        app.MapWorkspaceInvitationEndpoints(management);
        management.MapSourceEndpoints();
        management.MapCollectionEndpoints();
        management.MapSourceDisplayEndpoints();
        management.MapSourceAuthenticationEndpoints();
        management.MapTransferActivityEndpoints();
        management.MapDestinationEndpoints();
        management.MapLocalDestinationEndpoints();
        management.MapWebDavDestinationEndpoints();
        management.MapCaptureCurationEndpoints();
        management.MapCaptureReadEndpoints();
        management.MapCaptureCollectionEndpoints();
        management.MapCaptureFavoriteEndpoints();
        management.MapCaptureRetentionEndpoints();
        management.MapRetentionSettingsEndpoints();
        management.MapRetentionProtectionEndpoints();
        management.MapPrivacyErasureEndpoints();
        management.MapRoutingEndpoints();
        management.MapDeliveryEndpoints();
        app.MapPreviewEndpoints();
        app.MapCaptureDownloads();
        app.MapGet("/media/originals/{id}", (string id) => Results.NotFound()).RequireAuthorization(WorkspacePolicies.Member);
        app.MapGet("/live/status", LiveStatusEndpoint.StreamAsync)
            .RequireAuthorization(WorkspacePolicies.Member)
            .Produces<string>(StatusCodes.Status200OK, contentType: "text/event-stream");
        app.MapHub<LiveChangesHub>("/live/changes", options => options.CloseOnAuthenticationExpiration = true)
            .RequireAuthorization(WorkspacePolicies.Member).RequireCors("live-hub");
        app.MapCameraIngressEndpoints(cameraIngress);
        app.MapFallbackToFile("index.html");
        app.MapDefaultEndpoints();
    }

    private static async Task LimitManagementRequestBodyAsync(HttpContext context, RequestDelegate next)
    {
        if (context.Request.Path.StartsWithSegments("/management"))
        {
            const long maximumBodyBytes = 2 * 1024 * 1024;
            Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature? bodyLimit =
                context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
            if (bodyLimit is { IsReadOnly: false }) bodyLimit.MaxRequestBodySize = maximumBodyBytes;
            if (context.Request.ContentLength > maximumBodyBytes)
            {
                await Results.Problem(statusCode: StatusCodes.Status413PayloadTooLarge,
                    title: "Management request body is too large",
                    extensions: new Dictionary<string, object?> { ["errorCode"] = "REQUEST_TOO_LARGE" })
                    .ExecuteAsync(context);
                return;
            }
        }
        await next(context);
    }

    private static Task WriteExceptionProblemAsync(HttpContext context)
    {
        Exception? error = context.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>()?.Error;
        int status = error switch
        {
            BadHttpRequestException badRequest => badRequest.StatusCode,
            Npgsql.NpgsqlException or System.Security.Cryptography.CryptographicException or TimeoutException or RecoveryCheckpointUnavailableException
                or { InnerException: Npgsql.NpgsqlException or System.Security.Cryptography.CryptographicException } => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status500InternalServerError,
        };
        (string errorCode, string title) = status switch
        {
            StatusCodes.Status400BadRequest => ("INVALID_REQUEST", "The request is invalid"),
            StatusCodes.Status413PayloadTooLarge => ("REQUEST_TOO_LARGE", "Management request body is too large"),
            StatusCodes.Status503ServiceUnavailable => ("DEPENDENCY_UNAVAILABLE", "A required service is unavailable"),
            _ => ("INTERNAL_ERROR", "The operation could not be completed"),
        };
        return Results.Problem(statusCode: status, title: title,
            extensions: new Dictionary<string, object?> { ["errorCode"] = errorCode }).ExecuteAsync(context);
    }

    private static void ConfigureCameraListener(WebApplicationBuilder builder, CameraIngressSettings ingress)
    {
        string? urls = builder.Configuration[Microsoft.AspNetCore.Hosting.WebHostDefaults.ServerUrlsKey]
            ?? builder.WebHost.GetSetting(Microsoft.AspNetCore.Hosting.WebHostDefaults.ServerUrlsKey);
        IConfigurationSection callback = builder.Configuration.GetSection("Kestrel:Endpoints:CameraCallback");
        bool useMeshTransport = ingress.CallbackTransport == CameraCallbackTransport.MeshMtls;
        string scheme = useMeshTransport ? "http" : "https";
        string address = ingress.InternalListenOnAllInterfaces ? "0.0.0.0" : "localhost";
        callback["Url"] = $"{scheme}://{address}:{ingress.InternalPort}";
        callback["Certificate:Path"] = ingress.CallbackCertificatePath;
        callback["Certificate:KeyPath"] = ingress.CallbackCertificatePath;
        builder.WebHost.ConfigureKestrel((_, server) =>
        {
            if (!string.IsNullOrWhiteSpace(urls))
            {
                foreach (string value in urls.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    ConfigurePublicListener(server, value);
            }
            if (!useMeshTransport && string.IsNullOrWhiteSpace(ingress.CallbackCertificatePath))
                throw new InvalidOperationException("Enabled camera ingress requires a dedicated callback HTTPS certificate.");
        });
    }

    private static void ConfigurePublicListener(KestrelServerOptions server, string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? address) || address.Port < 1)
            throw new InvalidOperationException("Camera ingress cannot preserve an invalid configured server URL.");
        if (address.Scheme is not ("http" or "https"))
            throw new InvalidOperationException($"Camera ingress cannot preserve the configured '{address.Scheme}' server URL.");

        void ConfigureEndpoint(ListenOptions endpoint)
        {
            if (address.Scheme == "https") endpoint.UseHttps();
        }

        if (string.Equals(address.Host, "localhost", StringComparison.OrdinalIgnoreCase))
            server.ListenLocalhost(address.Port, ConfigureEndpoint);
        else if (IPAddress.TryParse(address.Host, out IPAddress? ip))
            server.Listen(ip, address.Port, ConfigureEndpoint);
        else
            server.ListenAnyIP(address.Port, ConfigureEndpoint);
    }
}
