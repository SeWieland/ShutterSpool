using System.Net.Mail;
using System.Security.Claims;

namespace ShutterSpool.Server.Security;

internal static class WorkspaceIdentityClaims
{
    internal static bool IsEmailVerified(ClaimsPrincipal user)
    {
        Claim[] claims = [.. user.FindAll("email_verified")];
        return claims.Length == 1 && claims[0].ValueType == ClaimValueTypes.Boolean && claims[0].Value == "true";
    }

    internal static string? VerifiedEmail(ClaimsPrincipal user)
    {
        if (!IsEmailVerified(user)) return null;

        Claim[] emails = [.. user.FindAll(ClaimTypes.Email), .. user.FindAll("email")];
        string? value = emails.Length == 1 ? emails[0].Value.Trim() : null;
        return value is { Length: > 0 and <= 254 } && !value.Any(char.IsControl)
            && MailAddress.TryCreate(value, out MailAddress? email) && email.Address == value ? value : null;
    }
}
