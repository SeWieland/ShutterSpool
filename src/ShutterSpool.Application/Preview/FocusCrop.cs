using ShutterSpool.Application.Security;

namespace ShutterSpool.Application.Preview;

public sealed record FocusCrop(byte[] Png, PreviewSize Source, int Left, int Top);

public interface IVisiblePrimaryJpegResolver
{
    Task<PreviewResolution> ResolvePreviewAsync(Guid captureId, WorkspaceAccessContext access, bool includeTrash,
        CancellationToken cancellationToken);
    Task<Dictionary<Guid, Guid>> GetActivePrimaryJpegIdsAsync(Guid[] captureIds, WorkspaceAccessContext access,
        CancellationToken cancellationToken);
}

public interface IFocusCropGenerator
{
    Task<FocusCrop> GenerateFocusAsync(PreviewSource source, int x, int y, CancellationToken cancellationToken);
}
