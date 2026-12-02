using ShutterSpool.Application.Security;
using ShutterSpool.Application.Spool;

namespace ShutterSpool.Application.Captures;

public sealed record DownloadSource(Guid AssetId, string SpoolKey, long Size, string OriginalName, string? MediaType);
public sealed record DownloadFile(DownloadSource Source, Stream Content, long Length);

public interface IDownloadSourceResolver
{
    // A null assetId selects the Active Capture's current primary JPEG.
    Task<DownloadSource?> ResolveAsync(Guid captureId, Guid? assetId, WorkspaceAccessContext access, CancellationToken token);
}

public interface IDownloadJpegGenerator
{
    Task<DownloadFile> GenerateAsync(Func<CancellationToken, Task<DownloadFile>> openOriginal,
        int maximumDimension, CancellationToken token);
}

public sealed class DownloadAccessException(string code) : Exception
{
    public string Code { get; } = code;
}
public sealed class DownloadBusyException : Exception;
public sealed class DownloadSizeException : Exception;

public sealed class CaptureDownloadService(IDownloadSourceResolver sources, ICommittedOriginalReader originals,
    IAccessGrantStore grants, WorkspaceAccessContext access)
{
    public async Task<DownloadSource> DescribeAsync(Guid captureId, Guid? assetId, CancellationToken token)
    {
        WorkspaceAccessContext current = await AuthorizeAsync(assetId, token);
        return await sources.ResolveAsync(captureId, assetId, current, token) ?? throw new FileNotFoundException();
    }

    public async Task<DownloadFile> OpenAsync(Guid captureId, Guid? assetId, CancellationToken token)
    {
        DownloadSource source = await sources.ResolveAsync(captureId, assetId, access, token) ?? throw new FileNotFoundException();
        Stream original = await originals.OpenReadAsync(source.AssetId, source.SpoolKey, token);
        try
        {
            // Lock acquisition can wait behind removal. Admit only the still-current member, Capture and variant.
            if (await DescribeAsync(captureId, assetId, token) != source || original.CanSeek && original.Length != source.Size)
                throw new FileNotFoundException();
            return new(source, original, source.Size);
        }
        catch
        {
            await original.DisposeAsync();
            throw;
        }
    }

    private async Task<WorkspaceAccessContext> AuthorizeAsync(Guid? assetId, CancellationToken token)
    {
        WorkspaceMembership prior = access.Membership ?? throw new DownloadAccessException("membership-revoked");
        var current = new WorkspaceAccessContext();
        try
        {
            current.Membership = await grants.GetAsync(prior.Issuer, prior.Subject, token);
            if (current.Membership?.IsActive == true && current.IsViewer && assetId is null)
                current.ViewerPolicy = await grants.GetViewerPolicyAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { throw new DownloadAccessException("authorization-unavailable"); }
        if (current.Membership?.IsActive != true) throw new DownloadAccessException("membership-revoked");
        if (!current.CanDownload(assetId)) throw new DownloadAccessException("permission-denied");
        return current;
    }
}
