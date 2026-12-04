using ShutterSpool.Infrastructure.Composition;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;
using ShutterSpool.Application.Workspaces;

namespace ShutterSpool.Infrastructure.Workspaces;

internal sealed class EfWorkspaceRegistry(IDbContextFactory<WorkspaceControlDbContext> databases,
    WorkspaceDeploymentConfiguration deployment, WorkspaceContext context, WorkspaceInventory inventory) : IWorkspaceRegistry
{
    internal const int MaximumWorkspaces = 32;

    public async Task<WorkspaceDefinition[]> ListReadyAsync(CancellationToken cancellationToken)
    {
        if (inventory.Ready is { } frozen) return frozen;
        await using var database = await databases.CreateDbContextAsync(cancellationToken);
        return await ReadReadyAsync(database, deployment.Value, cancellationToken);
    }

    internal static async Task<WorkspaceDefinition[]> ReadReadyAsync(WorkspaceControlDbContext database,
        IConfiguration configuration, CancellationToken cancellationToken)
    {
        string[] applied = [.. await database.Database.GetAppliedMigrationsAsync(cancellationToken)];
        if (!applied.SequenceEqual(database.Database.GetMigrations(), StringComparer.Ordinal))
            throw new WorkspaceOperator.RefusedException("The control schema is incompatible; run explicit maintenance.");
        WorkspaceRecord[] records = await database.Workspaces.AsNoTracking().Where(item => item.Ready)
            .OrderBy(item => item.Name).Take(MaximumWorkspaces + 1).ToArrayAsync(cancellationToken);
        if (records.Length > MaximumWorkspaces) throw new WorkspaceOperator.RefusedException("The workspace registry exceeds the supported cohort limit.");
        return [.. records.Select(item => item.Definition with { StorageRoot = WorkspaceManifest.Read(configuration, item.Name).StorageRoot })];
    }

    public async Task<WorkspaceDefinition?> FindReadyAsync(Guid id, CancellationToken cancellationToken) =>
        (await ListReadyAsync(cancellationToken)).SingleOrDefault(item => item.Id == id);

    public async Task<WorkspaceIngressRoute?> FindIngressAsync(string handle, CancellationToken cancellationToken)
    {
        if (handle.Length is < 1 or > 128) return null;
        await using var database = await databases.CreateDbContextAsync(cancellationToken);
        IngressRouteRecord? route = await database.IngressRoutes.AsNoTracking().SingleOrDefaultAsync(item => item.Handle == handle, cancellationToken);
        if (route is null) return null;
        WorkspaceDefinition? workspace = await FindReadyAsync(route.WorkspaceId, cancellationToken);
        return workspace is null ? null : new(workspace, route.SourceId);
    }

    public async Task RegisterIngressAsync(string handle, Guid sourceId, CancellationToken cancellationToken)
    {
        WorkspaceDefinition workspace = context.Required;
        await using var database = await databases.CreateDbContextAsync(cancellationToken);
        await StageIngressAsync(database, workspace.Id, handle, sourceId, cancellationToken);
    }

    internal static async Task<bool> StageIngressAsync(WorkspaceControlDbContext database, Guid workspaceId,
        string handle, Guid sourceId, CancellationToken token)
    {
        int created = await database.Database.ExecuteSqlAsync($"""
            INSERT INTO ingress_routes ("Handle", "WorkspaceId", "SourceId") VALUES ({handle}, {workspaceId}, {sourceId})
            ON CONFLICT ("Handle") DO NOTHING
            """, token);
        if (created == 1) return true;
        if (await database.IngressRoutes.AnyAsync(x => x.Handle == handle && x.WorkspaceId == workspaceId && x.SourceId == sourceId, token))
            return false;
        throw handle.StartsWith("u:", StringComparison.Ordinal)
            ? new ShutterSpool.Application.Sources.SourceUsernameConflictException()
            : new WorkspaceOperator.RefusedException("The ingress routing handle is unavailable.");
    }
}
