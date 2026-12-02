using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

namespace ShutterSpool.Server.Security;

public static class SecurityExtensions
{
    public static IServiceCollection AddShutterSpoolSecurity(this IServiceCollection services, IConfiguration configuration)
    {
        SecurityOptions options = configuration.GetSection(SecurityOptions.SectionName).Get<SecurityOptions>() ?? new SecurityOptions();
        options.Validate();
        services.AddSingleton(Options.Create(options));
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(jwt => ConfigureJwtBearer(jwt, options));
        services.AddScoped<IAuthorizationHandler, LocalGrantAuthorizationHandler>();
        services.AddHttpContextAccessor();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, WorkspaceAuthorizationResultHandler>();
        var authorization = services.AddAuthorizationBuilder();
        foreach (string permission in new[] { WorkspacePolicies.Member, WorkspacePolicies.Curate,
            WorkspacePolicies.Administer, WorkspacePolicies.ManageOwners, WorkspacePolicies.Unclassified })
        {
            authorization.AddPolicy(permission, policy =>
            {
                policy.RequireAuthenticatedUser();
                policy.AddRequirements(new LocalGrantRequirement(permission));
            });
        }
        services.AddCors(cors => cors.AddPolicy("live-hub", policy =>
        {
            if (options.AllowedOrigins.Length > 0)
                policy.WithOrigins(options.AllowedOrigins).AllowAnyHeader().AllowAnyMethod().AllowCredentials();
        }));
        services.AddSignalR(hubs => hubs.EnableDetailedErrors = false);
        return services;
    }

    private static void ConfigureJwtBearer(JwtBearerOptions jwt, SecurityOptions options)
    {
        jwt.Events = new JwtBearerEvents
        {
            OnMessageReceived = ReceiveLiveHubTokenAsync,
            OnTokenValidated = TokenValidatedAsync,
            OnAuthenticationFailed = AuthenticationFailedAsync,
        };
        if (Uri.TryCreate(options.Authority, UriKind.Absolute, out Uri? authority) && !string.IsNullOrWhiteSpace(options.Audience))
        {
            string publicIssuer = authority.AbsoluteUri.TrimEnd('/');
            jwt.Authority = publicIssuer;
            if (!string.IsNullOrWhiteSpace(options.MetadataAddress))
                jwt.MetadataAddress = new Uri(options.MetadataAddress, UriKind.Absolute).AbsoluteUri;
            jwt.Audience = options.Audience;
            jwt.RequireHttpsMetadata = string.IsNullOrWhiteSpace(options.MetadataAddress)
                ? !authority.IsLoopback
                : new Uri(options.MetadataAddress, UriKind.Absolute).Scheme == Uri.UriSchemeHttps;
            jwt.TokenValidationParameters.ClockSkew = TimeSpan.Zero;
            jwt.TokenValidationParameters.ValidateIssuer = true;
            jwt.TokenValidationParameters.ValidIssuer = publicIssuer;
            var webAudience = new TokenValidationParameters { ValidAudience = options.Audience };
            jwt.TokenValidationParameters.AudienceValidator = (audiences, token, _) =>
                ValidateRecipient(audiences, token, webAudience, options.MobileOrigin);
            jwt.TokenValidationParameters.IssuerValidator = (issuer, _, _) =>
                string.Equals(issuer, publicIssuer, StringComparison.Ordinal)
                    ? issuer
                    : throw new SecurityTokenInvalidIssuerException("The token issuer does not match the configured public OIDC authority.");
        }
        else
        {
            jwt.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                ClockSkew = TimeSpan.Zero,
            };
        }
    }

    private static bool ValidateRecipient(IEnumerable<string> audiences, SecurityToken token,
        TokenValidationParameters webAudience, string? mobileOrigin)
    {
        // Inspect signed payload claims before inbound claim-name mapping.
        JsonWebToken jwt = token switch
        {
            JsonWebToken current => current,
            JwtSecurityToken legacy => new JsonWebToken(legacy.RawData),
            _ => throw new SecurityTokenInvalidAudienceException("Unsupported bearer token format."),
        };
        if (jwt.TryGetClaim("azp", out Claim client) && client.ValueType != ClaimValueTypes.String) return false;
        if (client?.Value == SecurityOptions.MobileClientId)
            return mobileOrigin is not null && audiences.SequenceEqual([mobileOrigin])
                && jwt.Alg == SecurityAlgorithms.RsaSha256
                && jwt.TryGetClaim("typ", out Claim type) && type.Value == "Bearer"
                && jwt.TryGetClaim("sub", out Claim subject) && subject.ValueType == ClaimValueTypes.String
                && !string.IsNullOrWhiteSpace(subject.Value);

        Validators.ValidateAudience(audiences, token, webAudience);
        return true;
    }

    private static Task ReceiveLiveHubTokenAsync(MessageReceivedContext context)
    {
        if (IsLiveHubPath(context.Request.Path)
            && context.Request.Headers.Authorization.Count == 0
            && context.Request.Query.TryGetValue("access_token", out var token)
            && !string.IsNullOrWhiteSpace(token))
            context.Token = token;
        return Task.CompletedTask;
    }

    private static Task TokenValidatedAsync(TokenValidatedContext context)
    {
        if (context.Principal?.Identity is ClaimsIdentity identity && context.SecurityToken is not null)
            identity.AddClaim(new Claim("iss", context.SecurityToken.Issuer));

        if (context.Request.Path.StartsWithSegments("/management"))
            context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("SecurityAudit").ManagementAuthenticationSucceeded();
        return Task.CompletedTask;
    }

    private static Task AuthenticationFailedAsync(AuthenticationFailedContext context)
    {
        if (context.Request.Path.StartsWithSegments("/management"))
        {
            context.HttpContext.Items["security.authentication-failed"] = true;
            context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("SecurityAudit").ManagementAuthenticationFailed();
        }
        return Task.CompletedTask;
    }

    private static bool IsLiveHubPath(PathString path) => path == "/live/changes"
        || path == "/live/changes/negotiate";
}
