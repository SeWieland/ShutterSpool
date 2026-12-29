using System.Text.Json.Nodes;
using Aspire.Hosting.Dotnet;

namespace ShutterSpool.AppHost;

internal static class DevelopmentOperations
{
    internal static IResourceBuilder<DotnetProjectResource> Add(IDistributedApplicationBuilder builder,
        ImagePin image, string project)
    {
        const string origin = "https://operations.dev.localhost:7443";
        const string issuer = "https://localhost:8446";
        var password = builder.AddParameter("operations-password", new GenerateParameterDefault
        {
            MinLength = 32, Lower = true, Upper = true, Numeric = true, Special = false,
        }, secret: true, persist: true);
        var secret = builder.AddParameter("operations-client-secret", new GenerateParameterDefault
        {
            MinLength = 32, Lower = true, Upper = true, Numeric = true, Special = false,
        }, secret: true);

        // Keycloak resolves the two placeholders inside the disposable container at import time.
        string template = File.ReadAllText(Path.Combine(builder.AppHostDirectory, "../../deploy/config/operations-realm.json.example"));
        var realm = JsonNode.Parse(template.Replace("https://operations.example.invalid", origin, StringComparison.Ordinal))!;
        realm["clients"]![0]!["secret"] = "${OPERATIONS_SECRET}";
        realm["users"] = JsonNode.Parse("""
            [{"username":"operator","enabled":true,"email":"operator@example.invalid","emailVerified":true,
              "firstName":"Local","lastName":"Operator","realmRoles":["operator"],
              "credentials":[{"type":"password","temporary":false,"value":"${OPERATIONS_PASSWORD}"}]}]
            """);
#pragma warning disable ASPIRECERTIFICATES001 // Aspire supplies the development certificate directly to local Keycloak.
        var identity = builder.AddContainer("operations-identity", image.Image, image.Tag)
            .WithImageSHA256(image.Sha256)
            .WithHttpsEndpoint(port: 8446, targetPort: 8443)
            .WithHttpsCertificateConfiguration(context =>
            {
                context.EnvironmentVariables["KC_HTTPS_CERTIFICATE_FILE"] = context.CertificatePath;
                context.EnvironmentVariables["KC_HTTPS_CERTIFICATE_KEY_FILE"] = context.KeyPath;
                return Task.CompletedTask;
            })
            .WithEnvironment("OPERATIONS_SECRET", secret)
            .WithEnvironment("OPERATIONS_PASSWORD", password)
            .WithContainerFiles("/opt/keycloak/data/import", [
                new ContainerFile { Name = "shutterspool-operations-realm.json", Contents = realm.ToJsonString() }
            ], defaultOwner: 1000)
            .WithArgs("start-dev", "--import-realm", "--http-enabled=false", "--hostname=" + issuer)
            .WithHttpHealthCheck("/realms/shutterspool-operations/.well-known/openid-configuration", endpointName: "https");
#pragma warning restore ASPIRECERTIFICATES001

        return builder.AddDotnetProject("operations", project, options => options.ExcludeLaunchProfile = true)
            .WithArgs("--operations")
            .WithHttpsEndpoint(port: 7443)
            .WithUrlForEndpoint("https", url => url.Url = origin)
            .WithEnvironment("Operations__Origin", origin)
            .WithEnvironment("Operations__Authority", issuer + "/realms/shutterspool-operations")
            .WithEnvironment("Operations__ClientSecret", secret)
            .WaitFor(identity);
    }
}
