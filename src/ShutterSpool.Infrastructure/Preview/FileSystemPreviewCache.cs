using MetadataExtractor;
using MetadataExtractor.Formats.Riff;
using MetadataExtractor.Formats.WebP;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ShutterSpool.Application.Preview;
using ShutterSpool.Application.Retention;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace ShutterSpool.Infrastructure.Preview;

internal sealed class FileSystemPreviewCache : IPreviewCache, IPreviewAssetCacheInvalidator, IPreviewCacheReclaimer
{
    private const int MaximumOutputBytes = PreviewCacheReclamation.MaximumOutputBytes;
    private readonly string _cacheRoot;
    private readonly IServiceScopeFactory? _scopeFactory;

    public FileSystemPreviewCache(IConfiguration configuration, IServiceScopeFactory? scopeFactory = null)
    {
        _cacheRoot = Path.GetFullPath(configuration["ShutterSpool:Preview:CacheRootPath"]
            ?? Path.Combine(configuration["ShutterSpool:Spool:RootPath"] ?? ".data/spool", "previews"));
        _scopeFactory = scopeFactory;
    }

    public async Task<byte[]?> ReadAsync(string key, PreviewSize size, CancellationToken cancellationToken)
    {
        string path = CachePath(key);
        try
        {
            EnsureSafePath(path);
            await using var file = OpenRead(path);
            if (file.Length is <= 0 or > MaximumOutputBytes) return null;
            byte[] bytes = new byte[(int)file.Length];
            await file.ReadExactlyAsync(bytes, cancellationToken);
            if (file.ReadByte() != -1) return null;
            return PreviewMediaValidation.IsWebP(bytes, size) ? bytes : null;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (EndOfStreamException) { return null; }
    }

    public async Task<bool> ContainsAsync(string key, PreviewSize size, CancellationToken cancellationToken)
    {
        string path = CachePath(key);
        try
        {
            EnsureSafePath(path);
            await using var file = OpenRead(path);
            long length = file.Length;
            if (length is < 30 or > MaximumOutputBytes) return false;
            byte[] header = new byte[30];
            await file.ReadExactlyAsync(header, cancellationToken);
            return PreviewMediaValidation.HasWebPHeader(header, length, size);
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (EndOfStreamException) { return false; }
    }

    private static FileStream OpenRead(string path) => new(path, FileMode.Open, FileAccess.Read,
        FileShare.Read | FileShare.Delete, 0, FileOptions.Asynchronous | FileOptions.SequentialScan);

    public async Task<bool> WriteAsync(string key, byte[] content, CancellationToken cancellationToken)
    {
        string path = CachePath(key);
        _ = PreviewCacheReclamation.TryGetDerivativeSize(Path.GetFileName(path), out var size);
        if (!PreviewMediaValidation.IsWebP(content, size)) throw new InvalidDataException("Invalid preview output.");
        SemaphoreSlim gate = PreviewCacheReclamation.MutationGate(path);
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (await ReadAsync(key, size, cancellationToken) is not null) return true;
            EnsureSafePath(path);
            DeleteIfPresent(path);
            return await WriteEntryAsync(key, path, content, cancellationToken);
        }
        finally { gate.Release(); }
    }

    private async Task<bool> WriteEntryAsync(string key, string path, byte[] content, CancellationToken cancellationToken)
    {
        string suffix = $".{Guid.NewGuid():N}.tmp";
        string temporary = path + suffix;
        QuotaReservation reservation = await ReserveQuotaAsync(key, suffix, cancellationToken);
        if (reservation.Rejected) return false;
        bool moved = false;
        try
        {
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            EnsureSafePath(path);
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                await output.WriteAsync(content, cancellationToken);
            if (reservation.Reserved)
                return await reservation.Quota!.PublishReservedPreviewAsync(reservation.Id, content.Length, Publish, cancellationToken);
            Publish();
            return true;
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
            reservation.Scope?.Dispose();
            // If publication renamed the file but its database commit failed, startup reconciles the reservation.
            if (reservation.Reserved && !moved) await ReleaseReservationAsync(key);
        }

        void Publish()
        {
            cancellationToken.ThrowIfCancellationRequested();
            EnsureSafePath(path);
            File.Move(temporary, path, overwrite: true);
            moved = true;
        }
    }

    private async Task<QuotaReservation> ReserveQuotaAsync(string key, string temporarySuffix, CancellationToken cancellationToken)
    {
        Guid reservationId = ReservationId(key);
        if (_scopeFactory is null) return new(reservationId, null, null, false, false);

        IServiceScope scope = _scopeFactory.CreateScope();
        try
        {
            ISpoolQuotaStore quota = scope.ServiceProvider.GetRequiredService<ISpoolQuotaStore>();
            if (!(await quota.GetSettingsAsync(cancellationToken)).IsActive)
                return new(reservationId, scope, quota, false, false);

            string quotaKey = $"previews/{key}";
            bool reserved = await quota.TryReserveAsync(new SpoolQuotaReservation(reservationId,
                AssetIdFromKey(key), MaximumOutputBytes, 0, [quotaKey, quotaKey + temporarySuffix], MaximumOutputBytes,
                SpoolQuotaReservationCategory.DiskPreview), cancellationToken);
            if (reserved) return new(reservationId, scope, quota, true, false);
        }
        catch
        {
            scope.Dispose();
            throw;
        }

        scope.Dispose();
        return new(reservationId, null, null, false, true);
    }

    public async Task RemoveAssetAsync(Guid assetId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!System.IO.Directory.Exists(_cacheRoot)) return;
        ValidateCacheAncestors();
        FileAttributes rootAttributes;
        try { rootAttributes = File.GetAttributes(_cacheRoot); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return; }
        if (rootAttributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Preview cache root is a linked directory.");

        foreach (string captureDirectory in System.IO.Directory.EnumerateDirectories(_cacheRoot))
        {
            if (File.GetAttributes(captureDirectory).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Preview cache contains a linked capture directory.");
            if (!Guid.TryParseExact(Path.GetFileName(captureDirectory), "N", out _)) continue;
            await RemoveAssetDerivativesAsync(captureDirectory, assetId, cancellationToken);
        }
    }

    private async Task RemoveAssetDerivativesAsync(string captureDirectory, Guid assetId, CancellationToken cancellationToken)
    {
        string assetDirectory = Path.Combine(captureDirectory, assetId.ToString("N"));
        try { _ = File.GetAttributes(assetDirectory); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return; }
        EnsureNoReparsePoints(assetDirectory);
        var reservationKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (string entry in System.IO.Directory.EnumerateFiles(assetDirectory))
        {
            string filename = Path.GetFileName(entry);
            bool derivative = PreviewCacheReclamation.IsDerivativeFilename(filename);
            if (!derivative && !IsTemporaryDerivativeFilename(filename)) continue;
            // Generation is drained by the caller. Coordinate exact debt cleanup with eviction.
            SemaphoreSlim gate = PreviewCacheReclamation.MutationGate(entry);
            await gate.WaitAsync(cancellationToken);
            try
            {
                EnsureSafePath(entry);
                File.Delete(entry);
                string finalName = derivative ? filename : filename[..filename.LastIndexOf('.', filename.Length - 5)];
                reservationKeys.Add($"{Path.GetFileName(captureDirectory)}/{assetId:N}/{finalName}");
            }
            finally { gate.Release(); }
        }
        foreach (string key in reservationKeys)
            await ReleaseReservationAsync(key);
        if (!System.IO.Directory.EnumerateFileSystemEntries(assetDirectory).Any())
            System.IO.Directory.Delete(assetDirectory);
    }

    internal bool RemoveInterruptedStage(Guid operationId, Guid? assetId, string[] keys)
    {
        const string prefix = "previews/";
        if (keys.Length is < 1 or > 2 || !keys[0].StartsWith(prefix, StringComparison.Ordinal)) return false;
        string key = keys[0][prefix.Length..];
        string final = CachePath(key);
        if (assetId != AssetIdFromKey(key) || operationId != ReservationId(key)) return false;
        EnsureSafePath(final);
        if (keys.Length == 2)
        {
            if (!keys[1].StartsWith(keys[0] + ".", StringComparison.Ordinal)) return false;
            string suffix = keys[1][keys[0].Length..];
            if (!IsTemporaryDerivativeFilename(Path.GetFileName(final) + suffix)) return false;
            string stage = final + suffix;
            EnsureSafePath(stage);
            DeleteIfPresent(stage);
        }
        return !File.Exists(final);
    }

    public Task<PreviewCacheReclaimResult> ReclaimAsync(long maximumBytes, int maximumEntries,
        CancellationToken cancellationToken) => Task.FromResult(Reclaim(maximumBytes, maximumEntries, cancellationToken));

    private PreviewCacheReclaimResult Reclaim(long maximumBytes, int maximumEntries,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumEntries);
        if (!System.IO.Directory.Exists(_cacheRoot)) return new(0, 0, false);

        var timer = Stopwatch.StartNew();
        PreviewCacheReclaimResult result = new(0, 0, false);
        try
        {
            string root = ValidateCacheRoot();
            result = PreviewCacheReclamation.Reclaim(root, maximumBytes, maximumEntries, timer, cancellationToken);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (IOException)
        {
            return new(result.RemovedBytes, result.RemovedEntries, true, "cache_reclaim_unavailable");
        }
        catch (UnauthorizedAccessException)
        {
            return new(result.RemovedBytes, result.RemovedEntries, true, "cache_reclaim_unavailable");
        }
        catch (SecurityException)
        {
            return new(result.RemovedBytes, result.RemovedEntries, true, "cache_reclaim_unavailable");
        }
    }

    private void ValidateCacheAncestors()
    {
        DirectoryInfo? parent = new(Path.GetDirectoryName(_cacheRoot)!);
        for (; parent is not null; parent = parent.Parent)
            RejectLinkedPath(parent.FullName);
    }

    private string ValidateCacheRoot()
    {
        var root = new DirectoryInfo(_cacheRoot);
        if (!root.Exists || root.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Preview cache root is unavailable or linked.");
        ValidateCacheAncestors();
        return Path.GetFullPath(root.FullName);
    }

    private sealed record QuotaReservation(Guid Id, IServiceScope? Scope, ISpoolQuotaStore? Quota,
        bool Reserved, bool Rejected);

    private static void EnsureNoReparsePoints(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out string? directory))
        {
            if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Preview cache contains a linked asset directory.");
            foreach (string entry in System.IO.Directory.EnumerateFileSystemEntries(directory))
            {
                if (File.GetAttributes(entry).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("Preview cache contains a linked derivative.");
                if (System.IO.Directory.Exists(entry)) pending.Push(entry);
            }
        }
    }

    private string CachePath(string key)
    {
        string[] segments = key.Split('/');
        if (segments.Length != 3 || !Guid.TryParseExact(segments[0], "N", out _)
            || !Guid.TryParseExact(segments[1], "N", out _)
            || !PreviewCacheReclamation.IsDerivativeFilename(segments[2]))
            throw new ArgumentException("The preview key is invalid.", nameof(key));
        string path = Path.GetFullPath(Path.Combine(_cacheRoot, segments[0], segments[1], segments[2]));
        string root = Path.TrimEndingDirectorySeparator(_cacheRoot);
        string rootPrefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        if (!path.StartsWith(rootPrefix, OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new ArgumentException("The preview key escapes the cache root.", nameof(key));
        return path;
    }

    private static bool IsTemporaryDerivativeFilename(string filename)
    {
        if (!filename.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) return false;
        ReadOnlySpan<char> stem = filename.AsSpan(0, filename.Length - 4);
        int separator = stem.LastIndexOf('.');
        return separator > 0 && PreviewCacheReclamation.IsDerivativeFilename(filename[..separator])
            && Guid.TryParseExact(stem[(separator + 1)..], "N", out _);
    }

    private static Guid? AssetIdFromKey(string key) => Guid.TryParseExact(key.Split('/')[1], "N", out Guid assetId) ? assetId : null;

    private static Guid ReservationId(string key)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"shutterspool-preview-quota:{key}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    private async Task ReleaseReservationAsync(string key)
    {
        if (_scopeFactory is null) return;
        using IServiceScope scope = _scopeFactory.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ISpoolQuotaStore>()
            .ReleaseReservationAsync(ReservationId(key), CancellationToken.None);
    }

    internal static void EnsureSafePath(string path)
    {
        for (string? part = path; part is not null; part = Path.GetDirectoryName(part))
            RejectLinkedPath(part);
    }

    private static void RejectLinkedPath(string path)
    {
        try
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Preview cache traverses a linked path.");
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            // A missing segment is expected during creation or reclamation. Its ancestors are still checked.
        }
    }

    private static void DeleteIfPresent(string path)
    {
        try { File.Delete(path); }
        catch (DirectoryNotFoundException)
        {
            // Reclamation can remove the parent after path validation. The file is already absent.
        }
    }
}

internal static class PreviewMediaValidation
{
    private const int MaximumOutputBytes = 4 * 1024 * 1024;

    // Imaginary publishes stripped WebP. This header check is only a readiness hint.
    public static bool HasWebPHeader(ReadOnlySpan<byte> header, long length, PreviewSize size)
    {
        if (!header.StartsWith("RIFF"u8) || BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) != length - 8
            || !header[8..].StartsWith("WEBP"u8)) return false;
        uint chunkLength = BinaryPrimitives.ReadUInt32LittleEndian(header[16..]);
        if (20L + chunkLength + (chunkLength & 1) > length) return false;

        ReadOnlySpan<byte> chunk = header[12..16], data = header[20..];
        int width, height;
        if (chunk.SequenceEqual("VP8 "u8) && chunkLength >= 10
            && data[3] == 0x9d && data[4] == 1 && data[5] == 0x2a)
        {
            width = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]) & 0x3fff;
            height = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]) & 0x3fff;
        }
        else if (chunk.SequenceEqual("VP8L"u8) && chunkLength >= 5 && data[0] == 0x2f)
        {
            uint dimensions = BinaryPrimitives.ReadUInt32LittleEndian(data[1..]);
            width = (int)(dimensions & 0x3fff) + 1;
            height = (int)((dimensions >> 14) & 0x3fff) + 1;
        }
        else if (chunk.SequenceEqual("VP8X"u8) && chunkLength == 10)
        {
            width = (int)(BinaryPrimitives.ReadUInt32LittleEndian(data[4..]) & 0xffffff) + 1;
            height = (data[7] | data[8] << 8 | data[9] << 16) + 1;
        }
        else return false;

        return width is > 0 and <= 4096 && height is > 0 and <= 4096 && width <= size.Width && height <= size.Height;
    }

    public static bool IsWebP(byte[] bytes, PreviewSize size)
    {
        if (bytes.Length < 20 || bytes.Length > MaximumOutputBytes
            || !bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8)
            || BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4, 4)) != bytes.Length - 8
            || !bytes.AsSpan(8, 4).SequenceEqual("WEBP"u8)) return false;
        try
        {
            using var input = new MemoryStream(bytes, writable: false);
            WebPDirectory? image = WebPMetadataReader.ReadMetadata(input).OfType<WebPDirectory>().FirstOrDefault();
            if (image is null || image.HasError) return false;
            int width = image.GetInt32(WebPDirectory.TagImageWidth);
            int height = image.GetInt32(WebPDirectory.TagImageHeight);
            return width is > 0 and <= 4096 && height is > 0 and <= 4096 && width <= size.Width && height <= size.Height;
        }
        catch (Exception error) when (error is IOException or RiffProcessingException or ImageProcessingException or ArgumentException)
        {
            return false;
        }
    }
}
