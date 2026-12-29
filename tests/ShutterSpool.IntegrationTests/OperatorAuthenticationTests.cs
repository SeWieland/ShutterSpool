using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using ShutterSpool.Server.Security;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;

namespace ShutterSpool.IntegrationTests;

public sealed class OperatorAuthenticationTests
{
    private const string Issuer = "https://identity.test/realms/operators";
    private const string Participant = "https://identity.test/realms/participants";
    private const string Client = "shutterspool-operations";

    [Theory]
    [InlineData(Issuer, Client, Client, "operator", "account", 60, true)]
    [InlineData(Participant, Client, Client, "operator", "account", 60, false)]
    [InlineData(Issuer, "another", Client, "operator", "account", 60, false)]
    [InlineData(Issuer, Client, "another", "operator", "account", 60, false)]
    [InlineData(Issuer, Client, Client, "member", "account", 60, false)]
    [InlineData(Issuer, Client, Client, "operator", "another", 60, false)]
    [InlineData(Issuer, Client, Client, "operator", "account", -1, false)]
    [InlineData(Issuer, Client, Client, "operator", "account", 60, false, false)]
    public async Task Browser_grant_requires_a_matching_operator_token_and_stops_at_its_expiry(
        string issuer, string audience, string client, string role, string subject, int lifetimeSeconds, bool accepted,
        bool hasAccessToken = true)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Operations:Authority"] = Issuer,
            ["Operations:ClientSecret"] = "synthetic",
            ["ShutterSpool:Security:Authority"] = Participant,
        }).Build();
        ServiceCollection services = new();
        services.AddLogging();
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddOperatorAuthentication(configuration);
        using ServiceProvider provider = services.BuildServiceProvider();
        const string scheme = OpenIdConnectDefaults.AuthenticationScheme;
        var options = provider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(scheme);
        var key = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
        var metadata = new OpenIdConnectConfiguration { Issuer = Issuer, SigningKeys = { key } };
        options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(metadata);
        DateTime now = DateTime.UtcNow;
        JwtSecurityToken grant = new(issuer, audience,
            [new Claim("sub", subject), new Claim("azp", client), new Claim("typ", "Bearer"), new Claim("operations_role", role)],
            now.AddMinutes(-1), now.AddSeconds(lifetimeSeconds), new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        var identity = new ClaimsIdentity([new Claim("sub", "account")], scheme);
        var context = new TokenValidatedContext(new DefaultHttpContext(),
            new AuthenticationScheme(scheme, null, typeof(OpenIdConnectHandler)), options,
            new ClaimsPrincipal(identity), new AuthenticationProperties())
        {
            SecurityToken = new JwtSecurityToken(issuer: Issuer),
            TokenEndpointResponse = hasAccessToken
                ? new OpenIdConnectMessage { AccessToken = new JwtSecurityTokenHandler().WriteToken(grant) } : null,
        };

        await options.Events.TokenValidated(context);

        if (!accepted)
        {
            Assert.NotNull(context.Result?.Failure);
            return;
        }
        Assert.Null(context.Result?.Failure);
        Assert.True(context.Principal!.IsInRole("operator"));
        Assert.Equal("account", context.Principal.FindFirstValue("sub"));
        Assert.Equal(new DateTimeOffset(grant.ValidTo), context.Properties!.ExpiresUtc);
        Assert.False(context.Properties.AllowRefresh);
    }
}
