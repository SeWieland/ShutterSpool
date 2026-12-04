using ShutterSpool.Application.Security;

namespace ShutterSpool.Application.Preview;

public sealed record FocusCrop(byte[] Png, PreviewSize Source, int Left, int Top);

public interface IVisiblePrimaryJpegResolver
{
    Task<PreviewSource?> ResolvePrimaryJpegAsync(Guid captureId, WorkspaceAccessContext access, bool includeTrash, CancellationToken token);
    Task<Dictionary<Guid, Guid>> GetActivePrimaryJpegIdsAsync(Guid[] captureIds, WorkspaceAccessContext access,
        CancellationToken cancellationToken);
}

public interface IFocusCropGenerator
{
    Task<FocusCrop> GenerateFocusAsync(PreviewSource source, int x, int y, CancellationToken cancellationToken);
}
