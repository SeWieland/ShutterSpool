using Microsoft.AspNetCore.Authorization;
using ShutterSpool.Application.Preview;
using ShutterSpool.Application.Security;
using ShutterSpool.Server.Api.Live;
using ShutterSpool.Server.Security;

namespace ShutterSpool.Server.Api.Previews;

internal sealed class PreviewPublicationAccess(IVisiblePrimaryJpegResolver sources, WorkspaceAccessContext access,
    IAuthorizationService authorization, TimeProvider clock)
{
    public Task<PreviewResolution> ResolveAsync(Guid captureId, bool includeTrash, CancellationToken token) =>
        sources.ResolvePreviewAsync(captureId, access, includeTrash, token);

    public bool HasUnexpiredToken(HttpContext http) => LiveStatusEndpoint.HasUnexpiredToken(http.User, clock.GetUtcNow());

    public async Task<IResult?> RevalidateAsync(HttpContext http, Guid captureId, PreviewSource expected, bool includeTrash, CancellationToken token)
    {
        if (!(await authorization.AuthorizeAsync(http.User, http, WorkspacePolicies.Member)).Succeeded)
            return WorkspaceAuthorizationResultHandler.Denied(http, http.Items["access-denial"] as string ?? "permission-denied");
        if ((await ResolveAsync(captureId, includeTrash, token)).Source != expected) return Missing();
        return HasUnexpiredToken(http) ? null : Results.Unauthorized();
    }

    internal static IResult Missing() => Results.Problem(statusCode: 404, title: "Preview not found");
    internal static IResult Unavailable() => Results.Problem(statusCode: 503, title: "Preview unavailable");

    internal static IResult AccessUnverified() => Results.Problem(statusCode: 503, title: "Preview access could not be verified",
        extensions: new Dictionary<string, object?> { ["errorCode"] = "preview-access-unverified" });
}
