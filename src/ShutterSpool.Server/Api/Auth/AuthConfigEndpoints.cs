using Microsoft.Extensions.Options;
using ShutterSpool.Server.Security;
using System.Text.Json.Serialization;

namespace ShutterSpool.Server.Api.Auth;

public sealed record MobileAuthConfigResponse(string ClientId);

public sealed record AuthConfigResponse(string? Authority, string ClientId, string? Audience,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MobileAuthConfigResponse? Mobile = null);

internal static class AuthConfigEndpoints
{
    public static void MapAuthConfig(this WebApplication app)
    {
        app.MapGet("/auth/config", (IOptions<SecurityOptions> settings) =>
        {
            SecurityOptions options = settings.Value;
            return new AuthConfigResponse(options.Authority, options.ClientId, options.Audience,
                options.MobileOrigin is null ? null : new MobileAuthConfigResponse(SecurityOptions.MobileClientId));
        }).WithSummary("Discover public sign-in settings");
    }
}
