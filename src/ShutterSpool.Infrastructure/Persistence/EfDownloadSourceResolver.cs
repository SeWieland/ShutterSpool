using Microsoft.EntityFrameworkCore;
using ShutterSpool.Application.Captures;
using ShutterSpool.Application.Preview;
using ShutterSpool.Application.Security;

namespace ShutterSpool.Infrastructure.Persistence;

internal sealed class EfDownloadSourceResolver(ShutterSpoolDbContext database) : IDownloadSourceResolver, IVisiblePrimaryJpegResolver
{
    public Task<PreviewSource?> ResolvePrimaryJpegAsync(Guid captureId, WorkspaceAccessContext access, bool includeTrash, CancellationToken token) =>
        VisibleAssets(captureId, null, access, includeTrash)
            .Select(asset => new PreviewSource(asset.Id, asset.SpoolKey, asset.Size)).SingleOrDefaultAsync(token);

    public Task<DownloadSource?> ResolveAsync(Guid captureId, Guid? assetId, WorkspaceAccessContext access, CancellationToken token) =>
        VisibleAssets(captureId, assetId, access, includeTrash: false)
            .Select(asset => new DownloadSource(asset.Id, asset.SpoolKey, asset.Size, asset.OriginalName, asset.DetectedMediaType))
            .SingleOrDefaultAsync(token);

    private IQueryable<AssetEntity> VisibleAssets(Guid captureId, Guid? assetId, WorkspaceAccessContext access, bool includeTrash) =>
        from capture in WorkspaceCaptureVisibility.VisibleCaptures(database, access)
        join member in database.CaptureAssets on capture.Id equals member.CaptureId
        join asset in database.Assets on member.AssetId equals asset.Id
        where capture.Id == captureId && asset.State == "Spooled"
            && (capture.RetentionDisposition == "Active" || includeTrash && capture.RetentionDisposition == "Trash")
            && (assetId.HasValue ? member.AssetId == assetId : member.IsPrimary && member.Role == "JPEG")
            && !database.AssetRemovalOperations.Any(operation => operation.AssetId == asset.Id)
        select asset;
}
