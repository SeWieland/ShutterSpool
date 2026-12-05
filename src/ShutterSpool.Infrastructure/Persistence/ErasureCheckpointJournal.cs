using Microsoft.EntityFrameworkCore;
using ShutterSpool.Application.Retention;
using ShutterSpool.Application.Security;
using ShutterSpool.Application.Workspaces;
using ShutterSpool.Infrastructure.Workspaces;
using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace ShutterSpool.Infrastructure.Persistence;

internal sealed partial class ErasureCheckpointJournal(ShutterSpoolDbContext database,
    RecoveryCheckpoint checkpoint, WorkspaceContext workspace,
    WorkspaceAccessContext access)
{
    internal bool Enabled => checkpoint.Enabled;
    internal bool SealedRecovery { get; set; }
    internal const string Marker = ".shutterspool-erasure-generation";

    internal async Task<bool> PrepareBeginAsync(PrivacyErasureRequest request, CancellationToken token)
    {
        RecoveryErasureIntent? prior = await database.Set<RecoveryErasureIntent>().AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == request.OperationId, token);
        var actor = access.Membership;
        Guid? actorId = SealedRecovery ? prior?.ActorId : actor?.Id;
        long? revision = SealedRecovery ? prior?.ActorRevision : actor?.Revision;
        if (actorId is null || revision is null ||
            !await RecoveryCheckpoint.IsCurrentAdministratorAsync(database, actorId.Value, revision.Value, token)) return false;
        string scope = JsonSerializer.Serialize(request with { Selections = request.Selections.OrderBy(x => x.CaptureId)
            .Select(x => x with { AssetIds = x.AssetIds.Order().ToArray() }).ToArray() });
        await PrepareAsync(request.OperationId, "begin", scope, actorId, revision, token);
        return true;
    }

    internal Task PrepareImportAsync(Guid id, Guid snapshotId, string manifestHash, CancellationToken token) =>
        PrepareAsync(id, "import", JsonSerializer.Serialize(new ImportScope(snapshotId, manifestHash)), null, null, token);

    internal async Task<Guid> RequireContinuationAsync(PrivacyErasureOperationEntity operation, CancellationToken token)
    {
        if (operation.CheckpointOperationId is not Guid id)
        {
            if (!SealedRecovery) throw new InvalidOperationException("Existing erasures require sealed checkpoint reconciliation.");
            await PrepareAsync(operation.Id, "continue", operation.Id.ToString("D"), null, null, token);
            operation.CheckpointOperationId = operation.Id;
            return operation.Id;
        }
        var intent = await database.Set<RecoveryErasureIntent>().AsNoTracking().SingleAsync(item => item.Id == id, token);
        if (intent.State != "Active" || intent.Confirmed) throw Unresolved();
        await checkpoint.ReserveAsync(id, "erasure", intent.ExpectedGeneration, token);
        return id;
    }

    private async Task PrepareAsync(Guid id, string kind, string scope, Guid? actor, long? revision, CancellationToken token)
    {
        var state = await LockStateAsync(token);
        await using var independent = database.IndependentJournal();
        var intent = await independent.Set<RecoveryErasureIntent>().AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, token);
        if (intent is null)
        {
            if (await independent.Set<RecoveryErasureIntent>().AnyAsync(item => !item.Confirmed, token)) throw Unresolved();
            intent = new() { Id = id, Kind = kind, Request = scope, ActorId = actor, ActorRevision = revision,
                ExpectedGeneration = state.ErasureGeneration };
            independent.Add(intent);
            // Commit the authorized request before its independent receipt can invalidate earlier recovery sets.
            await independent.SaveChangesAsync(token);
        }
        if (intent.Kind != kind || intent.Request != scope || intent.ActorId != actor || intent.ActorRevision != revision
            || intent.ExpectedGeneration != state.ErasureGeneration || intent.State != "Prepared") throw Unresolved();
        await checkpoint.ReserveAsync(id, "erasure", intent.ExpectedGeneration, token);
        await database.Set<RecoveryErasureIntent>().Where(item => item.Id == id)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.State, "Active"), token);
    }

    private Task<WorkspaceRecoveryStateEntity> LockStateAsync(CancellationToken token) => database.Set<WorkspaceRecoveryStateEntity>()
        .FromSqlRaw("SELECT * FROM workspace_recovery_state WHERE \"Id\" = 1 FOR UPDATE").AsNoTracking().SingleAsync(token);

    internal async Task FinishAsync(Guid id, CancellationToken token)
    {
        await using (var transaction = await database.Database.BeginTransactionAsync(token))
        {
            var state = await LockStateAsync(token);
            var intent = await database.Set<RecoveryErasureIntent>().AsNoTracking().SingleAsync(item => item.Id == id, token);
            if (intent.Confirmed) return;
            if (intent.State == "Active")
            {
                if (await database.PrivacyErasureOperations.AnyAsync(x => x.CheckpointOperationId == id && x.State != "Completed", token))
                    return;
                if (state.ErasureGeneration != intent.ExpectedGeneration) throw Unresolved();
                await database.Set<WorkspaceRecoveryStateEntity>().Where(x => x.Id == 1)
                    .ExecuteUpdateAsync(set => set.SetProperty(x => x.ErasureGeneration, checked(intent.ExpectedGeneration + 1)), token);
                await database.Set<RecoveryErasureIntent>().Where(x => x.Id == id)
                    .ExecuteUpdateAsync(set => set.SetProperty(x => x.State, "Applied"), token);
            }
            else if (intent.State != "Applied" && intent.State != "NotApplied") throw Unresolved();
            await transaction.CommitAsync(token);
        }
        await using var confirming = await database.Database.BeginTransactionAsync(token);
        await LockStateAsync(token);
        var completed = await database.Set<RecoveryErasureIntent>().AsNoTracking().SingleAsync(x => x.Id == id, token);
        if (completed.Confirmed) return;
        bool applied = completed.State == "Applied";
        if (applied) WriteStorageGeneration(workspace.Required, id, completed.ExpectedGeneration);
        await checkpoint.CompleteAsync(id, "erasure", completed.ExpectedGeneration, applied, token);
        await database.Set<RecoveryErasureIntent>().Where(x => x.Id == id)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Confirmed, true), token);
        await confirming.CommitAsync(token);
    }

    internal static void WriteStorageGeneration(WorkspaceDefinition target, Guid id, long previous)
    {
        WorkspaceRuntime.ValidateRoot(target);
        long generation;
        using (var stream = OpenMarker(target, FileAccess.Read)) generation = ReadGeneration(stream);
        long next = checked(previous + 1);
        if (generation != previous && generation != next) throw Unresolved();
        string destination = Path.Combine(target.StorageRoot, Marker);
        string pending = destination + "." + id.ToString("N") + ".tmp";
        File.Delete(pending); // An interruption before the rename may leave this operation's temporary file.
        using (var file = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            file.Write(Encoding.ASCII.GetBytes(next.ToString(CultureInfo.InvariantCulture)));
            file.Flush(flushToDisk: true);
        }
        if (OperatingSystem.IsWindows())
        {
            const int replaceExistingAndWriteThrough = 0x1 | 0x8;
            if (!MoveFileEx(pending, destination, replaceExistingAndWriteThrough)) throw new IOException("Marker replacement failed.", new Win32Exception());
        }
        else
        {
            File.Move(pending, destination, overwrite: true);
            using var directory = new SafeFileHandle(new IntPtr(OpenDirectory(target.StorageRoot, 0)), ownsHandle: true);
            if (directory.IsInvalid || Fsync(directory) != 0) throw new IOException("Workspace directory sync failed.", new Win32Exception());
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "MoveFileExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MoveFileEx(string existing, string replacement, int flags);
    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenDirectory(string path, int flags);
    [LibraryImport("libc", EntryPoint = "fsync", SetLastError = true)]
    private static partial int Fsync(SafeFileHandle file);

    internal static void RequireStorageGeneration(WorkspaceDefinition target, long expected)
    {
        using var stream = OpenMarker(target, FileAccess.Read);
        if (ReadGeneration(stream) != expected) throw Unresolved();
    }

    private static FileStream OpenMarker(WorkspaceDefinition target, FileAccess access)
    {
        string path = Path.Combine(target.StorageRoot, Marker);
        var info = new FileInfo(path);
        if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0) throw Unresolved();
        return new FileStream(path, FileMode.Open, access, FileShare.Read);
    }

    private static long ReadGeneration(FileStream stream)
    {
        if (stream.Length is < 1 or > 32) throw Unresolved();
        byte[] current = new byte[stream.Length];
        stream.ReadExactly(current);
        return long.TryParse(Encoding.ASCII.GetString(current).TrimEnd('\n'), NumberStyles.None, CultureInfo.InvariantCulture,
            out long generation) ? generation : throw Unresolved();
    }

    internal async Task ReconcileAsync(PrivacyErasureService erasure, PrivacyErasureSuppressionPersistence suppression, CancellationToken token)
    {
        if (!Enabled || !SealedRecovery) throw Unresolved();
        var intent = await database.Set<RecoveryErasureIntent>().AsNoTracking().SingleOrDefaultAsync(x => !x.Confirmed, token);
        if (intent is not null)
        {
            if (intent.State == "Prepared") await ReplayPreparedIntentAsync(intent, erasure, suppression, token);
            while (await database.PrivacyErasureOperations.AsNoTracking()
                .Where(x => x.CheckpointOperationId == intent.Id && x.State != "Completed").OrderBy(x => x.Id)
                .Select(x => (Guid?)x.Id).FirstOrDefaultAsync(token) is Guid operation)
            {
                if ((await erasure.ContinueAsync(operation, true, token)).Status != PrivacyErasureStatus.Completed)
                    throw Unresolved();
            }
            await FinishAsync(intent.Id, token);
        }
        // Each existing operation requires its own reservation before any pre-checkpoint work can resume.
        while (await database.PrivacyErasureOperations.AsNoTracking().Where(x => x.State != "Completed")
            .OrderBy(x => x.Id).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(token) is Guid legacy)
            if ((await erasure.ContinueAsync(legacy, true, token)).Status != PrivacyErasureStatus.Completed) throw Unresolved();
    }

    private async Task ReplayPreparedIntentAsync(RecoveryErasureIntent intent, PrivacyErasureService erasure,
        PrivacyErasureSuppressionPersistence suppression, CancellationToken token)
    {
        // Recover a lost reserve reply before deciding whether the exact request can still apply.
        await checkpoint.ReserveAsync(intent.Id, "erasure", intent.ExpectedGeneration, token);
        bool applied = intent.Kind switch
        {
            "begin" => ResolveReplay(await erasure.EraseAsync(JsonSerializer.Deserialize<PrivacyErasureRequest>(intent.Request)!, token)),
            "import" => await ResumeImportAsync(intent, suppression, token),
            "continue" => ResolveReplay(await erasure.ContinueAsync(intent.Id, true, token)),
            _ => throw Unresolved(),
        };
        if (!applied) await RecordRejectedIntentAsync(intent, token);
    }

    private async Task RecordRejectedIntentAsync(RecoveryErasureIntent intent, CancellationToken token)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(token);
        var state = await LockStateAsync(token);
        if (state.ErasureGeneration != intent.ExpectedGeneration || await database.PrivacyErasureOperations.AnyAsync(x =>
            x.CheckpointOperationId == intent.Id || intent.Kind == "begin" && x.Id == intent.Id, token)) throw Unresolved();
        int changed = await database.Set<RecoveryErasureIntent>().Where(x => x.Id == intent.Id && x.State == "Prepared")
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.State, "NotApplied"), token);
        if (changed != 1) throw Unresolved();
        await transaction.CommitAsync(token);
    }

    private async Task<bool> ResumeImportAsync(RecoveryErasureIntent intent, PrivacyErasureSuppressionPersistence suppression, CancellationToken token)
    {
        var scope = JsonSerializer.Deserialize<ImportScope>(intent.Request)!;
        if (!await database.PrivacyErasureImports.AnyAsync(x => x.SnapshotId == scope.SnapshotId &&
            x.CheckpointOperationId == intent.Id && x.ManifestHash == scope.ManifestHash, token)) throw Unresolved();
        if (!(await suppression.CompleteSuppressionReconciliationAsync(scope.SnapshotId, token)).Ready) throw Unresolved();
        return true;
    }

    private sealed record ImportScope(Guid SnapshotId, string ManifestHash);
    private static bool ResolveReplay(PrivacyErasureResult result) => result.Status switch
    {
        PrivacyErasureStatus.Pending or PrivacyErasureStatus.Completed => true,
        PrivacyErasureStatus.Conflict => false,
        PrivacyErasureStatus.Blocked when result.ErrorCode == "ERASURE_AUTHORITY_CHANGED" => false,
        _ => throw Unresolved(),
    };
    private static InvalidOperationException Unresolved() => new("Workspace erasure requires sealed recovery reconciliation.");
}
