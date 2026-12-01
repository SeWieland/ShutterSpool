using Microsoft.EntityFrameworkCore;
using ShutterSpool.Application.Captures;
using ShutterSpool.Application.Security;

namespace ShutterSpool.Infrastructure.Persistence;

internal sealed class EfDownloadSourceResolver(ShutterSpoolDbContext database, WorkspaceAccessContext access) : IDownloadSourceResolver
{
    public Task<DownloadSource?> ResolveAsync(Guid captureId, Guid? assetId, CancellationToken token) =>
        (from capture in WorkspaceCaptureVisibility.VisibleCaptures(database, access)
         join member in database.CaptureAssets on capture.Id equals member.CaptureId
         join asset in database.Assets on member.AssetId equals asset.Id
         where capture.Id == captureId && capture.RetentionDisposition == "Active" && asset.State == "Spooled"
            && (assetId.HasValue ? member.AssetId == assetId : member.IsPrimary && member.Role == "JPEG")
            && !database.AssetRemovalOperations.Any(operation => operation.AssetId == asset.Id)
         select new DownloadSource(asset.Id, asset.SpoolKey, asset.Size, asset.OriginalName, asset.DetectedMediaType))
        .SingleOrDefaultAsync(token);
}
