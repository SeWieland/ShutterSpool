using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ShutterSpool.Server.Security;
using ShutterSpool.Server.Api.Auth;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ShutterSpool.IntegrationTests;

public sealed class SecurityConfigurationTests
{
    private const string Issuer = "https://identity.example.invalid/realms/shutterspool";
    private const string Instance = "https://photos.example.invalid:8443";
    private const string WebAudience = "shutterspool-server";
    private const string Mobile = "shutterspool-mobile";

    [Theory]
    [InlineData(true, Mobile, Instance, null, "Bearer", "operator", true)]
    [InlineData(true, Mobile, WebAudience, null, "Bearer", "operator", false)]
    [InlineData(true, Mobile, Instance, WebAudience, "Bearer", "operator", false)]
    [InlineData(true, Mobile, "https://photos.example.invalid", null, "Bearer", "operator", false)]
    [InlineData(true, Mobile, Instance + "/", null, "Bearer", "operator", false)]
    [InlineData(true, Mobile, Instance, null, "ID", "operator", false)]
    [InlineData(true, Mobile, Instance, null, "Bearer", "operator", false, SecurityAlgorithms.RsaSha512)]
    [InlineData(true, Mobile, Instance, null, "Bearer", null, false)]
    [InlineData(false, Mobile, WebAudience, null, "Bearer", "operator", false)]
    [InlineData(false, Mobile, Instance, null, "Bearer", "operator", false)]
    [InlineData(true, "shutterspool-web", Instance, null, "Bearer", "operator", false)]
    [InlineData(true, "shutterspool-web", WebAudience, "account", "Bearer", "operator", true)]
    [InlineData(true, null, WebAudience, null, null, "operator", true)]
    public async Task Signed_bearers_require_their_clients_recipient(bool enableMobile, string? client,
        string audience, string? secondAudience, string? type, string? subject, bool accepted, string algorithm = SecurityAlgorithms.RsaSha256)
    {
        var builder = CreateSecurityHost(enableMobile);
        using RSA rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa);
        builder.Services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, jwt =>
        {
            jwt.Configuration = new() { Issuer = Issuer };
            jwt.Configuration.SigningKeys.Add(key);
        });
        await using WebApplication app = builder.Build();
        app.MapGet("/private", () => "ok").RequireAuthorization();
        await app.StartAsync(TestContext.Current.CancellationToken);
        using HttpClient http = app.GetTestClient();
        var claims = new List<Claim>();
        if (client is not null) claims.Add(new Claim("azp", client));
        if (type is not null) claims.Add(new Claim("typ", type));
        if (subject is not null) claims.Add(new Claim("sub", subject));
        if (secondAudience is not null) claims.Add(new Claim("aud", secondAudience));
        var token = new JwtSecurityToken(Issuer, audience, claims, DateTime.UtcNow.AddMinutes(-1),
            DateTime.UtcNow.AddMinutes(2), new SigningCredentials(key, algorithm));

        http.DefaultRequestHeaders.Authorization = new("Bearer", new JwtSecurityTokenHandler().WriteToken(token));
        using var result = await http.GetAsync("/private", TestContext.Current.CancellationToken);
        Assert.Equal(accepted ? HttpStatusCode.OK : HttpStatusCode.Unauthorized, result.StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Discovery_preserves_web_fields_and_only_advertises_an_enabled_mobile_client(bool enableMobile)
    {
        var builder = CreateSecurityHost(enableMobile);
        await using WebApplication app = builder.Build();
        app.MapAuthConfig();
        await app.StartAsync(TestContext.Current.CancellationToken);
        using HttpClient client = app.GetTestClient();

        using JsonDocument result = JsonDocument.Parse(await client.GetStringAsync("/auth/config", TestContext.Current.CancellationToken));
        Assert.Equal(Issuer, result.RootElement.GetProperty("authority").GetString());
        Assert.Equal("shutterspool-web", result.RootElement.GetProperty("clientId").GetString());
        Assert.Equal(WebAudience, result.RootElement.GetProperty("audience").GetString());
        Assert.Equal(enableMobile, result.RootElement.TryGetProperty("mobile", out JsonElement mobile));
        if (enableMobile)
        {
            Assert.Equal("clientId", Assert.Single(mobile.EnumerateObject()).Name);
            Assert.Equal(Mobile, mobile.GetProperty("clientId").GetString());
        }
    }

    [Theory]
    [InlineData("http://photos.example.invalid")]
    [InlineData("https://photos.example.invalid/path")]
    [InlineData("https://photos.example.invalid/")]
    [InlineData("https://user@photos.example.invalid")]
    [InlineData("https://PHOTOS.example.invalid")]
    [InlineData("https://photos.example.invalid:443")]
    public void Mobile_sign_in_requires_a_canonical_https_origin(string origin)
    {
        var options = new SecurityOptions { MobileOrigin = origin, Authority = Issuer, Audience = WebAudience };
        Assert.Throws<InvalidOperationException>(options.Validate);
    }

    private static WebApplicationBuilder CreateSecurityHost(bool enableMobile)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ShutterSpool:Security:Authority"] = Issuer,
            ["ShutterSpool:Security:Audience"] = WebAudience,
            ["ShutterSpool:Security:MobileOrigin"] = enableMobile ? Instance : null,
        });
        builder.Services.AddShutterSpoolSecurity(builder.Configuration);
        return builder;
    }

    [Fact]
    public void Private_metadata_keeps_public_authority_for_tokens()
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ShutterSpool:Security:Authority"] = "https://identity.example.invalid/realms/shutterspool",
            ["ShutterSpool:Security:Audience"] = "shutterspool-server",
            ["ShutterSpool:Security:MetadataAddress"] = "http://keycloak:8080/realms/shutterspool/.well-known/openid-configuration",
            ["ShutterSpool:Security:AllowInsecureMetadataAddress"] = "true",
        }).Build();
        ServiceCollection services = new();
        services.AddLogging();
        services.AddShutterSpoolSecurity(configuration);
        using ServiceProvider provider = services.BuildServiceProvider();

        JwtBearerOptions options = provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>().Get(JwtBearerDefaults.AuthenticationScheme);

        Assert.Equal("http://keycloak:8080/realms/shutterspool/.well-known/openid-configuration", options.MetadataAddress);
        Assert.Equal("https://identity.example.invalid/realms/shutterspool", options.TokenValidationParameters.ValidIssuer);
        Assert.False(options.RequireHttpsMetadata);
    }

    [Fact]
    public void Signed_tokens_accept_only_the_exact_public_authority()
    {
        const string publicIssuer = "https://identity.example.invalid/realms/shutterspool";
        const string metadataIssuer = "http://keycloak:8080/realms/shutterspool";
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ShutterSpool:Security:Authority"] = publicIssuer,
            ["ShutterSpool:Security:Audience"] = "shutterspool-server",
            ["ShutterSpool:Security:MetadataAddress"] = "http://keycloak:8080/realms/shutterspool/.well-known/openid-configuration",
            ["ShutterSpool:Security:AllowInsecureMetadataAddress"] = "true",
        }).Build();
        ServiceCollection services = new();
        services.AddLogging();
        services.AddShutterSpoolSecurity(configuration);
        using ServiceProvider provider = services.BuildServiceProvider();
        TokenValidationParameters parameters = provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme).TokenValidationParameters.Clone();
        byte[] signingKey = Encoding.UTF8.GetBytes("synthetic signing key for issuer and role validation tests");
        parameters.IssuerSigningKey = new SymmetricSecurityKey(signingKey);
        parameters.ValidateIssuerSigningKey = true;
        parameters.ValidateLifetime = true;
        parameters.ValidAudience = "shutterspool-server";
        parameters.ValidateAudience = true;
        // JwtBearerHandler adds the discovery document issuer to ValidIssuers.
        parameters.ValidIssuers = [publicIssuer, metadataIssuer];

        ClaimsPrincipal principal = new JwtSecurityTokenHandler().ValidateToken(
            CreateToken(publicIssuer, "shutterspool-server", signingKey), parameters, out _);

        Assert.True(principal.Identity!.IsAuthenticated);
        Assert.Throws<SecurityTokenInvalidIssuerException>(() => new JwtSecurityTokenHandler().ValidateToken(
            CreateToken(metadataIssuer, "shutterspool-server", signingKey), parameters, out _));
    }

    private static string CreateToken(string issuer, string audience, byte[] signingKey)
    {
        DateTime now = DateTime.UtcNow;
        JwtSecurityToken token = new(issuer, audience,
            [new Claim("groups", "shutterspool-admin")], now.AddMinutes(-1), now.AddMinutes(2),
            new SigningCredentials(new SymmetricSecurityKey(signingKey), SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
