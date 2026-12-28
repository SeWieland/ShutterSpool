using ShutterSpool.Application.Preview;
using System.Diagnostics;
using System.Security;

namespace ShutterSpool.Infrastructure.Preview;

internal static class PreviewCacheReclamation
{
    private const int MaximumVisitedEntries = 50_000;
    private const int MaximumReclaimEntries = 10_000;
    internal const int MaximumOutputBytes = 4 * 1024 * 1024;
    private const string LinkedPathFailureCode = "cache_reclaim_linked_path";
    private static readonly TimeSpan MaximumDuration = TimeSpan.FromSeconds(2);
    // Fixed stripes bound memory while coordinating mutation of the same path across scoped cache instances.
    // Readers never enter a stripe. The supported runtime owns this cache with one Server.
    private static readonly SemaphoreSlim[] MutationGates = [.. Enumerable.Range(0, 257).Select(_ => new SemaphoreSlim(1, 1))];

    public static SemaphoreSlim MutationGate(string path)
    {
        StringComparer comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        return MutationGates[(uint)comparer.GetHashCode(path) % MutationGates.Length];
    }

    public static PreviewCacheReclaimResult Reclaim(string root, long maximumBytes, int maximumEntries,
        Stopwatch timer, CancellationToken cancellationToken)
    {
        long removedBytes = 0;
        int removedEntries = 0;
        bool moreMayRemain = false;

        try
        {
            var scan = new CandidateScan(timer, cancellationToken);
            List<Candidate> candidates = CollectCandidates(root, scan);
            if (scan.FailureCode is not null)
                return new(removedBytes, removedEntries, true, scan.FailureCode);
            moreMayRemain = scan.MoreMayRemain;

            foreach (Candidate candidate in candidates.OrderBy(item => item.LastWriteUtc)
                         .ThenBy(item => item.Path, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (timer.Elapsed >= MaximumDuration || removedEntries >= Math.Min(maximumEntries, MaximumReclaimEntries)
                    || removedBytes >= maximumBytes)
                {
                    moreMayRemain = true;
                    break;
                }

                string? failure = TryRemove(candidate, ref removedBytes, ref removedEntries, ref moreMayRemain);
                if (failure is not null) return new(removedBytes, removedEntries, true, failure);
            }

            return new(removedBytes, removedEntries, moreMayRemain);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (IOException)
        {
            return new(removedBytes, removedEntries, true, "cache_reclaim_unavailable");
        }
        catch (UnauthorizedAccessException)
        {
            return new(removedBytes, removedEntries, true, "cache_reclaim_unavailable");
        }
        catch (SecurityException)
        {
            return new(removedBytes, removedEntries, true, "cache_reclaim_unavailable");
        }
    }

    private static List<Candidate> CollectCandidates(string root, CandidateScan scan)
    {
        var candidates = new List<Candidate>();
        foreach (string captureDirectory in Directory.EnumerateDirectories(root))
        {
            scan.ThrowIfCancelled();
            if (scan.ReachedBound()) break;
            if (IsLinked(captureDirectory))
            {
                scan.FailureCode = LinkedPathFailureCode;
                break;
            }
            if (!Guid.TryParseExact(Path.GetFileName(captureDirectory), "N", out _)) continue;

            candidates.AddRange(CollectCaptureCandidates(captureDirectory, scan));
            if (scan.FailureCode is not null || scan.MoreMayRemain) break;
        }

        return candidates;
    }

    private static List<Candidate> CollectCaptureCandidates(string captureDirectory, CandidateScan scan)
    {
        var candidates = new List<Candidate>();
        foreach (string assetDirectory in Directory.EnumerateDirectories(captureDirectory))
        {
            scan.ThrowIfCancelled();
            if (scan.ReachedBound()) break;
            if (IsLinked(assetDirectory))
            {
                scan.FailureCode = LinkedPathFailureCode;
                break;
            }
            if (!Guid.TryParseExact(Path.GetFileName(assetDirectory), "N", out _)) continue;

            candidates.AddRange(CollectAssetCandidates(assetDirectory, scan));
            if (scan.FailureCode is not null || scan.MoreMayRemain) break;
        }
        return candidates;
    }

    private static List<Candidate> CollectAssetCandidates(string assetDirectory, CandidateScan scan)
    {
        var candidates = new List<Candidate>();
        foreach (string entry in Directory.EnumerateFileSystemEntries(assetDirectory))
        {
            scan.ThrowIfCancelled();
            if (scan.ReachedBound()) break;
            FileAttributes attributes;
            try { attributes = File.GetAttributes(entry); }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { continue; }
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                scan.FailureCode = LinkedPathFailureCode;
                break;
            }
            if (attributes.HasFlag(FileAttributes.Directory)) continue;

            string filename = Path.GetFileName(entry);
            if (!IsDerivativeFilename(filename)) continue;
            Candidate? candidate = ReadStableCandidate(entry, scan);
            if (scan.FailureCode is not null) break;
            if (candidate is not null) candidates.Add(candidate);
        }
        return candidates;
    }

    private static Candidate? ReadStableCandidate(string path, CandidateScan scan)
    {
        var info = new FileInfo(path);
        if (!info.Exists) return null;
        long size = info.Length;
        if (size > MaximumOutputBytes)
        {
            scan.FailureCode = "cache_reclaim_oversized_derivative";
            return null;
        }

        DateTime lastWriteUtc = info.LastWriteTimeUtc;
        info.Refresh();
        if (info.Exists && info.Length == size && info.LastWriteTimeUtc == lastWriteUtc)
            return new(path, size, lastWriteUtc);

        scan.MoreMayRemain = true;
        return null;
    }

    private static bool IsLinked(string path) => File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    private static string? TryRemove(Candidate candidate, ref long removedBytes, ref int removedEntries,
        ref bool moreMayRemain)
    {
        SemaphoreSlim gate = MutationGate(candidate.Path);
        if (!gate.Wait(0))
        {
            moreMayRemain = true;
            return null;
        }
        try { return TryRemoveCurrent(candidate, ref removedBytes, ref removedEntries, ref moreMayRemain); }
        finally { gate.Release(); }
    }

    private static string? TryRemoveCurrent(Candidate candidate, ref long removedBytes, ref int removedEntries,
        ref bool moreMayRemain)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(candidate.Path); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            moreMayRemain = true;
            return null;
        }
        if (attributes.HasFlag(FileAttributes.ReparsePoint) || attributes.HasFlag(FileAttributes.Directory))
            return LinkedPathFailureCode;

        var current = new FileInfo(candidate.Path);
        if (!current.Exists || current.Length != candidate.Size || current.LastWriteTimeUtc != candidate.LastWriteUtc)
        {
            moreMayRemain = true;
            return null;
        }

        FileSystemPreviewCache.EnsureSafePath(candidate.Path);
        File.Delete(candidate.Path);
        try
        {
            _ = File.GetAttributes(candidate.Path);
            return "cache_reclaim_delete_incomplete";
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            removedBytes = checked(removedBytes + candidate.Size);
            removedEntries++;
            return null;
        }
    }

    public static bool IsDerivativeFilename(string filename) => TryGetDerivativeSize(filename, out _);

    public static bool TryGetDerivativeSize(string filename, out PreviewSize size)
    {
        size = new(0, 0);
        if (!filename.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)) return false;
        string stem = filename[..^5];
        int separator = stem.LastIndexOf('-');
        if (separator <= 0) return false;
        string profile = stem[..separator];
        string[] dimensions = stem[(separator + 1)..].Split('x');
        if (profile is "grid" or "detail" && dimensions.Length == 2
            && int.TryParse(dimensions[0], out int width) && width is >= 64 and <= 4096
            && int.TryParse(dimensions[1], out int height) && height is >= 64 and <= 4096)
        {
            size = new(width, height);
            return true;
        }
        return false;
    }

    private sealed record Candidate(string Path, long Size, DateTime LastWriteUtc);

    private sealed class CandidateScan(Stopwatch timer, CancellationToken cancellationToken)
    {
        private int _visited;

        public bool MoreMayRemain { get; set; }
        public string? FailureCode { get; set; }

        public void ThrowIfCancelled() => cancellationToken.ThrowIfCancellationRequested();

        public bool ReachedBound()
        {
            if (timer.Elapsed < MaximumDuration && ++_visited <= MaximumVisitedEntries) return false;
            MoreMayRemain = true;
            return true;
        }
    }
}
