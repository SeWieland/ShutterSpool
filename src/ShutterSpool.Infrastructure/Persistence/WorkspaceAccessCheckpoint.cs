using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ShutterSpool.Infrastructure.Persistence;

internal sealed class RecoveryAccessIntent
{
    public Guid Id { get; init; }
    public required string Kind { get; init; }
    public required string Request { get; init; }
    public long ExpectedRevision { get; init; }
    public bool? Applied { get; set; }
    public bool Confirmed { get; set; }
}

internal sealed class WorkspaceAccessCheckpoint(ShutterSpoolDbContext database, RecoveryCheckpoint? checkpoint = null)
{
    internal async Task CommitAsync(Guid operationId, string kind, string request, CancellationToken token,
        Func<CancellationToken, Task>? beforeSave = null)
    {
        var transaction = database.Database.CurrentTransaction ?? throw new InvalidOperationException("Access changes require a tenant transaction.");
        if (checkpoint?.Enabled != true)
        {
            if (beforeSave is not null) await beforeSave(token);
            await database.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return;
        }

        // Every protected access writer serializes on this row, including credential changes.
        var state = await database.Set<WorkspaceRecoveryStateEntity>()
            .FromSqlRaw("SELECT * FROM workspace_recovery_state WHERE \"Id\"=1 FOR UPDATE").AsNoTracking().SingleAsync(token);
        // Keep the intent even if the caller's validated mutation rolls back or loses its connection.
        await using var journal = database.IndependentJournal();
        var intent = await journal.Set<RecoveryAccessIntent>().AsNoTracking()
            .SingleOrDefaultAsync(item => !item.Confirmed, token);
        if (intent is null)
        {
            intent = new() { Id = operationId, Kind = kind, Request = request, ExpectedRevision = state.AccessRevision };
            journal.Add(intent);
            await journal.SaveChangesAsync(token);
        }
        else if (intent.Id != operationId || intent.Kind != kind || intent.Request != request
            || intent.ExpectedRevision != state.AccessRevision || intent.Applied.HasValue)
            throw new InvalidOperationException("A previous workspace access change requires reconciliation.");

        long next = await checkpoint.ReserveAsync(operationId, "access", state.AccessRevision, token);
        if (next != checked(state.AccessRevision + 1)) throw new InvalidOperationException("Unexpected workspace access revision.");
        if (beforeSave is not null) await beforeSave(token);
        await database.Set<WorkspaceRecoveryStateEntity>().Where(item => item.Id == 1)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.AccessRevision, next), token);
        if (await database.Set<RecoveryAccessIntent>().Where(item => item.Id == operationId && item.Applied == null)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.Applied, true), token) != 1)
            throw new InvalidOperationException("The prepared workspace access outcome is ambiguous.");
        await database.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        await ConfirmAsync(journal, intent, true, token);
    }

    internal async Task AcknowledgeCommittedAsync(Guid id, CancellationToken token)
    {
        if (checkpoint?.Enabled != true) return;
        var intent = await database.Set<RecoveryAccessIntent>().AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == id && !item.Confirmed && item.Applied != null, token);
        if (intent is not null) await ConfirmAsync(database, intent, intent.Applied!.Value, token);
    }

    internal async Task ReconcileAsync(Func<Guid, string, string, CancellationToken, Task<bool>> resume, CancellationToken token)
    {
        if (checkpoint?.Enabled != true) return;
        var intent = await database.Set<RecoveryAccessIntent>().AsNoTracking().SingleOrDefaultAsync(item => !item.Confirmed, token);
        if (intent is null) return;
        if (intent.Applied is bool applied)
        {
            await ConfirmAsync(database, intent, applied, token);
            return;
        }
        // Reconciliation runs under the operator's whole-instance writer fence.
        await checkpoint.ReserveAsync(intent.Id, "access", intent.ExpectedRevision, token);
        if (await resume(intent.Id, intent.Kind, intent.Request, token))
        {
            if (!await database.Set<RecoveryAccessIntent>().AsNoTracking()
                .AnyAsync(item => item.Id == intent.Id && item.Confirmed && item.Applied == true, token))
                throw new InvalidOperationException("The resumed workspace access change has no confirmed outcome.");
            return;
        }
        await using (var transaction = await database.Database.BeginTransactionAsync(token))
        {
            var state = await database.Set<WorkspaceRecoveryStateEntity>()
                .FromSqlRaw("SELECT * FROM workspace_recovery_state WHERE \"Id\"=1 FOR UPDATE").AsNoTracking().SingleAsync(token);
            if (state.AccessRevision != intent.ExpectedRevision || await database.Set<RecoveryAccessIntent>()
                .Where(item => item.Id == intent.Id && item.Applied == null)
                .ExecuteUpdateAsync(update => update.SetProperty(item => item.Applied, false), token) != 1)
                throw new InvalidOperationException("The prepared workspace access outcome is ambiguous.");
            await transaction.CommitAsync(token);
        }
        await ConfirmAsync(database, intent, false, token);
    }

    private async Task ConfirmAsync(ShutterSpoolDbContext context, RecoveryAccessIntent intent, bool applied, CancellationToken token)
    {
        await checkpoint!.CompleteAsync(intent.Id, "access", intent.ExpectedRevision, applied, token);
        await context.Set<RecoveryAccessIntent>().Where(item => item.Id == intent.Id && item.Applied == applied)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.Confirmed, true).SetProperty(item => item.Request, ""), token);
    }
}

internal sealed partial class ShutterSpoolDbContext
{
    internal ShutterSpoolDbContext IndependentJournal()
    {
        var source = (NpgsqlConnection)Database.GetDbConnection();
        var connection = source.CloneWith(new NpgsqlConnectionStringBuilder(source.ConnectionString) { Pooling = false }.ConnectionString);
        return new(new DbContextOptionsBuilder<ShutterSpoolDbContext>().UseNpgsql(connection, contextOwnsConnection: true).Options);
    }
}
