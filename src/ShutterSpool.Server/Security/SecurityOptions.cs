namespace ShutterSpool.Server.Security;

public sealed class SecurityOptions
{
    public const string SectionName = "ShutterSpool:Security";
    public const string MobileClientId = "shutterspool-mobile";

    public string? Authority { get; init; }

    public string? Audience { get; init; }

    public string? MetadataAddress { get; init; }

    public bool AllowInsecureMetadataAddress { get; init; }

    public string ClientId { get; init; } = "shutterspool-web";

    public string? MobileOrigin { get; init; }

    public string[] AllowedOrigins { get; init; } = [];

    public string? EncryptionKey { get; init; }

    public void Validate()
    {
        ValidateClients();
        if (!string.IsNullOrWhiteSpace(MetadataAddress))
        {
            if (!Uri.TryCreate(MetadataAddress, UriKind.Absolute, out Uri? metadata)
                || (metadata.Scheme != Uri.UriSchemeHttps && metadata.Scheme != Uri.UriSchemeHttp)
                || !string.IsNullOrEmpty(metadata.UserInfo) || !string.IsNullOrEmpty(metadata.Query)
                || !string.IsNullOrEmpty(metadata.Fragment))
                throw new InvalidOperationException("The OIDC metadata address must be an absolute HTTP(S) URL without user info, query or fragment.");
            if (metadata.Scheme == Uri.UriSchemeHttp && !AllowInsecureMetadataAddress)
                throw new InvalidOperationException("An HTTP OIDC metadata address requires explicit AllowInsecureMetadataAddress=true on a private backend network.");
        }
        foreach (string origin in AllowedOrigins)
        {
            if (!Uri.TryCreate(origin, UriKind.Absolute, out Uri? uri) || uri.AbsolutePath != "/"
                || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment)
                || !string.IsNullOrEmpty(uri.UserInfo)
                || (uri.Scheme != "https" && !(uri.Scheme == "http" && IsLoopbackHost(uri.Host))))
                throw new InvalidOperationException("Live update origins must be HTTPS origins, except HTTP loopback origins.");
        }
    }

    private void ValidateClients()
    {
        if (string.IsNullOrWhiteSpace(ClientId)) throw new InvalidOperationException("The public OIDC client ID is required.");
        if (ClientId == MobileClientId) throw new InvalidOperationException("The browser and mobile OIDC clients must have distinct IDs.");
        if (MobileOrigin is not null)
        {
            if (!Uri.TryCreate(MobileOrigin, UriKind.Absolute, out Uri? origin) || origin.Scheme != Uri.UriSchemeHttps
                || MobileOrigin != origin.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped)
                || !MobileOrigin.All(char.IsAscii) || string.IsNullOrWhiteSpace(Audience) || MobileOrigin == Audience.TrimEnd('/'))
                throw new InvalidOperationException("MobileOrigin must be a canonical HTTPS origin distinct from the browser audience.");
            if (!Uri.TryCreate(Authority, UriKind.Absolute, out Uri? issuer) || issuer.Scheme != Uri.UriSchemeHttps
                || issuer.UserInfo.Length != 0 || issuer.Query.Length != 0 || issuer.Fragment.Length != 0
                || Authority != issuer.AbsoluteUri.TrimEnd('/'))
                throw new InvalidOperationException("Mobile sign-in requires the exact public HTTPS issuer.");
        }
    }

    private static bool IsLoopbackHost(string host) => host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || System.Net.IPAddress.TryParse(host, out System.Net.IPAddress? address) && System.Net.IPAddress.IsLoopback(address);
}
