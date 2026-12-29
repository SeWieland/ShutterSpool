using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using System.Security.Claims;

namespace ShutterSpool.Server.Security;

internal static class OperatorAuthentication
{
    private const string ClientId = "shutterspool-operations";
    private const string Role = "operator";

    internal static IServiceCollection AddOperatorAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        string? authority = configuration["Operations:Authority"]?.TrimEnd('/');
        string? secret = configuration["Operations:ClientSecret"];
        string? participant = configuration["ShutterSpool:Security:Authority"]?.TrimEnd('/');
        if (!Uri.TryCreate(authority, UriKind.Absolute, out Uri? issuer) || issuer.Scheme != Uri.UriSchemeHttps
            || issuer.UserInfo.Length > 0 || issuer.Query.Length > 0 || issuer.Fragment.Length > 0
            || !Uri.TryCreate(participant, UriKind.Absolute, out Uri? participantIssuer) || issuer == participantIssuer
            || string.IsNullOrWhiteSpace(secret))
            throw new InvalidOperationException("Set a distinct HTTPS operator realm and its confidential client secret.");

        services.AddAuthentication(options =>
        {
            options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme;
        })
        .AddCookie(options =>
        {
            options.Cookie.Name = "__Host-ShutterSpool.Operations";
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.Path = "/";
            options.SlidingExpiration = false;
        })
        .AddOpenIdConnect(options =>
        {
            options.Authority = authority;
            options.ClientId = ClientId;
            options.ClientSecret = secret;
            options.ResponseType = OpenIdConnectResponseType.Code;
            options.ResponseMode = OpenIdConnectResponseMode.Query;
            options.UsePkce = true;
            options.MapInboundClaims = false;
            options.RemoteSignOutPath = PathString.Empty;
            options.TokenValidationParameters.ClockSkew = TimeSpan.Zero;
            options.Events.OnTokenValidated = ValidateGrantAsync;
            options.Events.OnRedirectToIdentityProviderForSignOut = context =>
            {
                context.ProtocolMessage.ClientId = ClientId;
                return Task.CompletedTask;
            };
            options.Events.OnRemoteFailure = context =>
            {
                context.HandleResponse();
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return context.Response.WriteAsync("Sign-in failed. Check the operator realm, client and operator role.");
            };
        });
        services.AddAuthorizationBuilder().SetDefaultPolicy(new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser().RequireRole(Role).Build());
        return services;
    }

    private static async Task ValidateGrantAsync(TokenValidatedContext context)
    {
        // The ID token authenticates the browser. Only its matching access token can confer the role.
        string? accessToken = context.TokenEndpointResponse?.AccessToken;
        string? subject = context.Principal?.FindFirstValue("sub");
        if (context.SecurityToken.Issuer != context.Options.Authority || string.IsNullOrWhiteSpace(subject)
            || string.IsNullOrWhiteSpace(accessToken))
        {
            context.Fail("Missing operator identity or access token.");
            return;
        }

        var metadata = await context.Options.ConfigurationManager!.GetConfigurationAsync(context.HttpContext.RequestAborted);
        var validation = await new JsonWebTokenHandler().ValidateTokenAsync(accessToken, new TokenValidationParameters
        {
            IssuerSigningKeys = metadata.SigningKeys,
            ValidateIssuerSigningKey = true,
            ValidIssuer = context.Options.Authority,
            ValidAudience = ClientId,
            IgnoreTrailingSlashWhenValidatingAudience = false,
            ClockSkew = TimeSpan.Zero,
        });
        if (!validation.IsValid || validation.SecurityToken is not JsonWebToken token || token.Subject != subject
            || !validation.ClaimsIdentity.HasClaim("azp", ClientId) || !validation.ClaimsIdentity.HasClaim("typ", "Bearer")
            || !validation.ClaimsIdentity.HasClaim("operations_role", Role))
        {
            context.Fail("Missing or invalid operator grant.");
            return;
        }

        context.Principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("sub", subject), new Claim(ClaimTypes.Role, Role)], context.Scheme.Name));
        context.Properties!.ExpiresUtc = token.ValidTo;
        context.Properties.AllowRefresh = false;
    }
}
