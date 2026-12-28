using Microsoft.EntityFrameworkCore;
using ShutterSpool.Application.Preview;
using ShutterSpool.Application.Spool;
using ShutterSpool.Infrastructure.Persistence;
using ShutterSpool.Infrastructure.Spool;

namespace ShutterSpool.Infrastructure.Preview;

internal sealed class EfPreviewSourceResolver(ShutterSpoolDbContext database) : IPreviewSourceResolver
{
    public async Task<PreviewResolution> ResolveAsync(Guid captureId, CancellationToken cancellationToken)
    {
        if (!await database.Captures.AnyAsync(capture => capture.Id == captureId, cancellationToken))
            return new(false, null);

        var jpeg = await (from membership in database.CaptureAssets
                          join asset in database.Assets on membership.AssetId equals asset.Id
                          where membership.CaptureId == captureId && membership.IsPrimary && membership.Role == "JPEG"
                          select new
                          {
                              asset.Id, asset.SpoolKey, asset.Size,
                              Available = asset.State == "Spooled"
                                  && !database.AssetRemovalOperations.Any(operation => operation.AssetId == asset.Id)
                                  && !database.PrivacyErasureAssets.Any(erased => erased.AssetId == asset.Id),
                          })
            .SingleOrDefaultAsync(cancellationToken);
        if (jpeg is null) return new(true, null);
        if (!jpeg.Available) return new(true, null, true);
        return new(true, new PreviewSource(jpeg.Id, jpeg.SpoolKey, jpeg.Size));
    }

    public async Task<LockedPreviewSource> CheckLockedAsync(Guid captureId, IOriginalAssetLockLease sharedLease,
        CancellationToken cancellationToken)
    {
        await using var command = PostgresOriginalAssetLock.CreateAvailabilityCommand(sharedLease, $"""
            SELECT {PostgresOriginalAssetLock.OriginalAvailabilitySql}, capture."Id" IS NOT NULL, jpeg."State",
                   jpeg."Id" = @asset_id AND jpeg."SpoolKey" = @storage_key
            FROM (VALUES (@capture_id)) AS requested("Id")
            LEFT JOIN captures AS capture ON capture."Id" = requested."Id"
            LEFT JOIN capture_assets AS membership
                ON membership."CaptureId" = capture."Id" AND membership."IsPrimary" AND membership."Role" = 'JPEG'
            LEFT JOIN assets AS jpeg ON jpeg."Id" = membership."AssetId"
            """);
        command.Parameters.AddWithValue("capture_id", captureId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) throw new InvalidOperationException("The locked preview check returned no result.");
        if (!reader.GetBoolean(0)) return LockedPreviewSource.OriginalUnavailable;
        if (!reader.GetBoolean(1)) return LockedPreviewSource.CaptureMissing;
        if (reader.IsDBNull(2)) return LockedPreviewSource.SourceChanged;
        if (reader.GetString(2) != "Spooled") return LockedPreviewSource.SourceUnavailable;
        return reader.GetBoolean(3) ? LockedPreviewSource.Current : LockedPreviewSource.SourceChanged;
    }
}
