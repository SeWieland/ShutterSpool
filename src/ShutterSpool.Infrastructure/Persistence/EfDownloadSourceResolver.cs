using Microsoft.EntityFrameworkCore;
using ShutterSpool.Application.Captures;
using ShutterSpool.Application.Preview;
using ShutterSpool.Application.Security;

namespace ShutterSpool.Infrastructure.Persistence;

internal sealed class EfDownloadSourceResolver(ShutterSpoolDbContext database) : IDownloadSourceResolver, IVisiblePrimaryJpegResolver
{
    public async Task<PreviewResolution> ResolvePreviewAsync(Guid captureId, WorkspaceAccessContext access, bool includeTrash,
        CancellationToken cancellationToken)
    {
        var primaryJpegs =
            from member in database.CaptureAssets
            join asset in database.Assets on member.AssetId equals asset.Id
            where member.IsPrimary && member.Role == "JPEG"
            select new
            {
                member.CaptureId, asset.Id, asset.SpoolKey, asset.Size,
                Available = asset.State == "Spooled" &&
                    !database.AssetRemovalOperations.Any(operation => operation.AssetId == asset.Id),
            };
        var result = await (from capture in WorkspaceCaptureVisibility.VisibleCaptures(database, access)
                            where capture.Id == captureId
                                && (capture.RetentionDisposition == "Active" || includeTrash && capture.RetentionDisposition == "Trash")
                            join jpeg in primaryJpegs on capture.Id equals jpeg.CaptureId into sources
                            from source in sources.DefaultIfEmpty()
                            select new
                            {
                                AssetId = (Guid?)source.Id,
                                source.SpoolKey,
                                Size = (long?)source.Size,
                                Available = (bool?)source.Available,
                            }).SingleOrDefaultAsync(cancellationToken);
        if (result is null) return new(false, null);
        if (result.AssetId is not Guid assetId) return new(true, null);
        return result.Available == true
            ? new(true, new PreviewSource(assetId, result.SpoolKey, result.Size!.Value))
            : new(true, null, SourceUnavailable: true);
    }

    public Task<Dictionary<Guid, Guid>> GetActivePrimaryJpegIdsAsync(Guid[] captureIds, WorkspaceAccessContext access,
        CancellationToken cancellationToken) => ReadActivePrimaryJpegIdsAsync(database, captureIds, access, cancellationToken);

    internal static Task<Dictionary<Guid, Guid>> ReadActivePrimaryJpegIdsAsync(ShutterSpoolDbContext database,
        Guid[] captureIds, WorkspaceAccessContext? access, CancellationToken cancellationToken) =>
        VisibleAssets(database, access, includeTrash: false)
            .Where(item => captureIds.Contains(item.Member.CaptureId) && item.Member.IsPrimary && item.Member.Role == "JPEG")
            .Select(item => new { item.Member.CaptureId, item.Member.AssetId })
            .ToDictionaryAsync(item => item.CaptureId, item => item.AssetId, cancellationToken);

    public Task<DownloadSource?> ResolveAsync(Guid captureId, Guid? assetId, WorkspaceAccessContext access, CancellationToken token) =>
        VisibleAssets(captureId, assetId, access, includeTrash: false)
            .Select(asset => new DownloadSource(asset.Id, asset.SpoolKey, asset.Size, asset.OriginalName, asset.DetectedMediaType))
            .SingleOrDefaultAsync(token);

    private IQueryable<AssetEntity> VisibleAssets(Guid captureId, Guid? assetId, WorkspaceAccessContext access, bool includeTrash) =>
        VisibleAssets(database, access, includeTrash).Where(item => item.Member.CaptureId == captureId
            && (assetId.HasValue ? item.Member.AssetId == assetId : item.Member.IsPrimary && item.Member.Role == "JPEG"))
            .Select(item => item.Asset);

    private static IQueryable<VisibleAsset> VisibleAssets(ShutterSpoolDbContext database, WorkspaceAccessContext? access, bool includeTrash) =>
        from capture in WorkspaceCaptureVisibility.VisibleCaptures(database, access)
        join member in database.CaptureAssets on capture.Id equals member.CaptureId
        join asset in database.Assets on member.AssetId equals asset.Id
        where asset.State == "Spooled"
            && (capture.RetentionDisposition == "Active" || includeTrash && capture.RetentionDisposition == "Trash")
            && !database.AssetRemovalOperations.Any(operation => operation.AssetId == asset.Id)
        select new VisibleAsset { Member = member, Asset = asset };

    private sealed class VisibleAsset
    {
        public required CaptureAssetEntity Member { get; init; }
        public required AssetEntity Asset { get; init; }
    }
}
