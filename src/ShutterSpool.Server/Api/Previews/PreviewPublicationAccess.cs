using Microsoft.AspNetCore.Authorization;
using ShutterSpool.Application.Preview;
using ShutterSpool.Application.Security;
using ShutterSpool.Server.Api.Live;
using ShutterSpool.Server.Security;

namespace ShutterSpool.Server.Api.Previews;

internal sealed class PreviewPublicationAccess(IVisiblePrimaryJpegResolver sources, WorkspaceAccessContext access, IWorkspaceMediaScope media,
    IAuthorizationService authorization, TimeProvider clock)
{
    public async Task<bool> CanReadUnboundCaptureAsync(Guid captureId, CancellationToken token) =>
        !access.IsViewer || await media.CanReadCaptureAsync(captureId, token);

    public Task<PreviewSource?> ResolvePrimaryJpegAsync(Guid captureId, bool includeTrash, CancellationToken token) =>
        sources.ResolvePrimaryJpegAsync(captureId, access, includeTrash, token);

    public async Task<IResult?> RevalidateAsync(HttpContext http, Guid captureId, PreviewSource expected, bool includeTrash, CancellationToken token)
    {
        if (!(await authorization.AuthorizeAsync(http.User, http, WorkspacePolicies.Member)).Succeeded)
            return WorkspaceAuthorizationResultHandler.Denied(http, http.Items["access-denial"] as string ?? "permission-denied");
        if (await ResolvePrimaryJpegAsync(captureId, includeTrash, token) != expected) return Missing();
        return LiveStatusEndpoint.HasUnexpiredToken(http.User, clock.GetUtcNow()) ? null : Results.Unauthorized();
    }

    internal static IResult Missing() => Results.Problem(statusCode: 404, title: "Preview not found");
    internal static IResult Unavailable() => Results.Problem(statusCode: 503, title: "Preview unavailable");

    internal static IResult AccessUnverified() => Results.Problem(statusCode: 503, title: "Preview access could not be verified",
        extensions: new Dictionary<string, object?> { ["errorCode"] = "preview-access-unverified" });
}
