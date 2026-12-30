using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;
using ShutterSpool.Domain.Delivery;
using ShutterSpool.Infrastructure.Persistence;
using ShutterSpool.Infrastructure.Workspaces;

namespace ShutterSpool.Infrastructure.Composition;

public sealed record OperationsWorkspace(string Name, long AllocatedBytes, bool Ready, OperationsMetrics? Metrics);

public sealed record OperationsMetrics(long Accepted, long Delivered, long Queued, long Failures,
    long? QuotaBytes, long? UsedBytes, DateTimeOffset? ObservedAt);

public static class OperationsInventory
{
    public static async Task<List<OperationsWorkspace>> ReadAsync(IConfiguration configuration, CancellationToken token)
    {
        await using var control = WorkspaceControlDbContext.Create(WorkspaceControlDbContext.RuntimeConnection(configuration));
        var registry = await control.Workspaces.OrderBy(row => row.Name)
            .Select(row => new Entry(row.Name, row.AllocatedBytes, row.Ready, row.Id, row.StorageIdentity, row.OperationId))
            .Take(EfWorkspaceRegistry.MaximumWorkspaces + 1).ToArrayAsync(token);
        if (registry.Length > EfWorkspaceRegistry.MaximumWorkspaces)
            throw new WorkspaceOperator.RefusedException("The workspace registry exceeds the supported cohort limit.");

        var rows = registry.Select(entry => new OperationsWorkspace(entry.Name, entry.AllocatedBytes, entry.Ready, null)).ToArray();
        using var sample = CancellationTokenSource.CreateLinkedTokenSource(token);
        sample.CancelAfter(TimeSpan.FromSeconds(10));
        var options = new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = sample.Token };
        try
        {
            await Parallel.ForEachAsync(Enumerable.Range(0, registry.Length), options, async (index, cancellation) =>
            {
                if (rows[index].Ready)
                    rows[index] = rows[index] with { Metrics = await ReadTenantAsync(configuration, registry[index], cancellation) };
            });
        }
        catch (OperationCanceledException) when (sample.IsCancellationRequested && !token.IsCancellationRequested)
        {
            // Return the complete registry with missing readings for unfinished tenants.
        }
        return [.. rows];
    }

    private static async Task<OperationsMetrics?> ReadTenantAsync(IConfiguration configuration, Entry entry, CancellationToken token)
    {
        string? connection = configuration.GetConnectionString($"Workspaces:{entry.Name}:Runtime");
        if (string.IsNullOrWhiteSpace(connection)) return null;
        try
        {
            var runtime = new NpgsqlConnectionStringBuilder(connection)
            {
                MinPoolSize = 0, MaxPoolSize = 4, Timeout = 3, CommandTimeout = 3, IncludeErrorDetail = false,
            };
            await using var database = new ShutterSpoolDbContext(new DbContextOptionsBuilder<ShutterSpoolDbContext>()
                .UseNpgsql(runtime.ConnectionString).Options);
            await using var snapshot = await database.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            var identity = await database.WorkspaceIdentities.AsNoTracking().SingleOrDefaultAsync(token);
            if (identity is null || !identity.BootstrapComplete || identity.Id != entry.Id
                || identity.StorageIdentity != entry.StorageIdentity || identity.OperationId != entry.OperationId)
                return null;

            var quota = await EfSpoolQuotaStore.ReadCachedSnapshotAsync(database, token);
            long accepted = await database.Assets.LongCountAsync(token);
            var deliveries = await database.Deliveries.GroupBy(item => item.State)
                .Select(group => new { State = group.Key, Count = group.LongCount() })
                .ToDictionaryAsync(item => item.State, item => item.Count, token);
            long Count(DeliveryState state) => deliveries.GetValueOrDefault(state);
            return new OperationsMetrics(accepted, Count(DeliveryState.Delivered),
                Count(DeliveryState.Pending) + Count(DeliveryState.Running) + Count(DeliveryState.RetryWait),
                Count(DeliveryState.Failed) + Count(DeliveryState.Ambiguous),
                quota.Settings.IsActive ? quota.Settings.QuotaBytes : null, quota.IsKnown ? quota.UsedBytes : null,
                quota.ObservedAt == DateTimeOffset.MinValue ? null : quota.ObservedAt);
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or ArgumentException or TimeoutException)
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    private sealed record Entry(string Name, long AllocatedBytes, bool Ready, Guid Id, string StorageIdentity, Guid OperationId);
}
