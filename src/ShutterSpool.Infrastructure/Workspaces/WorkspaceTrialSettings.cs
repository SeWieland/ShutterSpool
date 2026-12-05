using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShutterSpool.Application.Retention;
using ShutterSpool.Application.Workspaces;
using ShutterSpool.Domain.Security;
using ShutterSpool.Infrastructure.Composition;
using ShutterSpool.Infrastructure.Persistence;

namespace ShutterSpool.Infrastructure.Workspaces;

internal sealed partial class WorkspaceMaintenance
{
    private static WorkspaceDefinition SelectWorkspace(WorkspaceDefinition[] ready, string name, Guid id) =>
        ready.SingleOrDefault(workspace => workspace.Id == id && workspace.Name == name)
        ?? throw new WorkspaceOperator.RefusedException("The selected workspace identity is no longer current.");

    private async Task PublishTermsAsync(WorkspaceDefinition workspace, string expected, CancellationToken token)
    {
        WorkspaceManifest manifest = WorkspaceManifest.Read(configuration, workspace.Name);
        await using var database = CreateDatabase(manifest.MigrationConnection);
        await WorkspaceRuntime.ValidateTenantIdentityAsync(database, workspace, token);
        var terms = await database.Set<WorkspaceInvitationTermsEntity>().SingleOrDefaultAsync(item => item.WorkspaceId == workspace.Id, token)
            ?? throw new WorkspaceOperator.RefusedException("This workspace does not require invitation terms.");
        string? previous = terms.Version;
        terms.Publish(manifest.InvitationTermsText);
        if (previous == terms.Version) return;
        if ((previous ?? "unpublished") != expected)
            throw new WorkspaceOperator.RefusedException("The current invitation terms have changed.");
        await database.SaveChangesAsync(token);
    }

    private async Task ConfigureEmptyRetentionAsync(WorkspaceDefinition workspace, long high, long target, int trashHours, CancellationToken token)
    {
        await using var services = new ServiceCollection().AddLogging().AddSingleton(configuration)
            .AddShutterSpoolInfrastructure(configuration).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<WorkspaceContext>().Bind(workspace);
        var database = scope.ServiceProvider.GetRequiredService<ShutterSpoolDbContext>();
        await WorkspaceRuntime.ValidateDatabaseAsync(database, workspace, token);
        if (!await database.Set<WorkspaceInvitationTermsEntity>().AnyAsync(item => item.WorkspaceId == workspace.Id && item.Version != null, token)
            || await database.Set<WorkspaceInvitationEntity>().AnyAsync(token)
            || await database.Set<WorkspaceAccessOperationEntity>().AnyAsync(item => item.Kind != "operator-setup", token)
            || await database.AuthorizationGrants.CountAsync(token) != 1
            || !await database.AuthorizationGrants.AnyAsync(item => item.IsBootstrap && item.IsActive && item.Role == WorkspaceRole.Owner, token)
            || await database.Assets.AnyAsync(token) || await database.Operations.AnyAsync(token)
            || await database.Sources.AnyAsync(token) || await database.Destinations.AnyAsync(token))
            throw new WorkspaceOperator.RefusedException("Retention defaults require an empty, unassigned workspace with published invitation terms.");
        var service = scope.ServiceProvider.GetRequiredService<RetentionSettingsService>();
        var current = await service.GetAsync(token);
        if (!current.Quota.IsActive || current.Quota.QuotaBytes != workspace.AllocatedBytes)
            throw new WorkspaceOperator.RefusedException("Verify the assigned quota before applying retention defaults.");
        var settings = current.Settings with { AutomaticRemovalEnabled = true, TrashRecoveryWindow = TimeSpan.FromHours(trashHours) };
        var quota = current.Quota with { HighWatermarkBytes = high, RecoveryTargetBytes = target };
        var impact = await service.PreviewAsync(settings, quota, current.PreviewCache, token);
        if (!impact.Complete || !impact.AccountingKnown || impact.UsedBytes != 0 || impact.ReservedBytes != 0 || impact.PlannedTrashCaptureCount != 0)
            throw new WorkspaceOperator.RefusedException("Retention impact is incomplete or the selected workspace has existing occupancy.");
        if (settings == current.Settings && quota == current.Quota) return;
        if (current.Settings.Revision != 1)
            throw new WorkspaceOperator.RefusedException("The workspace retention policy already has an independent revision.");
        var result = await service.UpdateAsync(current.Settings.Revision, current.Quota.Revision, settings, quota, current.PreviewCache, true, token);
        if (!result.Succeeded) throw new WorkspaceOperator.RefusedException("The reviewed retention defaults could not be applied.");
    }
}
