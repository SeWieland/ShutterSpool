using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ShutterSpool.Application.Retention;
using ShutterSpool.Application.Security;
using ShutterSpool.Application.Sources;
using ShutterSpool.Application.Workspaces;
using ShutterSpool.Infrastructure.Composition;
using ShutterSpool.Infrastructure.Persistence;

namespace ShutterSpool.Infrastructure.Workspaces;

internal static class WorkspaceCheckpointReconciliation
{
    internal static async Task RunAsync(IConfiguration configuration, WorkspaceControlDbContext control,
        WorkspaceDefinition[] workspaces, CancellationToken token)
    {
        await WorkspaceInventoryValidator.ValidateAsync(configuration, workspaces, token);
        var services = new ServiceCollection().AddLogging().AddShutterSpoolInfrastructure(configuration);
        await using var provider = services.BuildServiceProvider();
        foreach (var workspace in workspaces)
        {
            await using var scope = provider.CreateAsyncScope();
            var tenant = scope.ServiceProvider;
            tenant.GetRequiredService<WorkspaceContext>().Bind(workspace);
            var database = tenant.GetRequiredService<ShutterSpoolDbContext>();
            await WorkspaceRuntime.ValidateDatabaseAsync(database, workspace, token);
            await tenant.GetRequiredService<DatabaseInitializer>().ValidateSecretKeyAsync(
                tenant.GetRequiredService<ICredentialProtector>(), cancellationToken: token);
            var journal = tenant.GetRequiredService<ErasureCheckpointJournal>();
            if (!journal.Enabled) throw new WorkspaceOperator.RefusedException("Enable the recovery checkpoint before reconciling.");
            await tenant.GetRequiredService<WorkspaceAccessCheckpoint>().ReconcileAsync((id, kind, request, ct) =>
                kind == EfSourceConfigurationStore.CredentialKind
                    ? ((EfSourceConfigurationStore)tenant.GetRequiredService<ISourceConfigurationStore>()).ResumeCredentialAsync(id, request, ct, control)
                    : ((EfAccessGrantStore)tenant.GetRequiredService<IAccessGrantStore>()).ResumeAccessAsync(id, kind, request, ct), token);
            journal.SealedRecovery = true;
            await journal.ReconcileAsync(tenant.GetRequiredService<PrivacyErasureService>(),
                tenant.GetRequiredService<PrivacyErasureSuppressionPersistence>(), token);
            await RequireSettledAsync(tenant, token);
        }
    }

    internal static async Task RequireSettledAsync(IServiceProvider tenant, CancellationToken token)
    {
        if (!tenant.GetRequiredService<RecoveryCheckpoint>().Enabled) return;
        var database = tenant.GetRequiredService<ShutterSpoolDbContext>();
        if (await database.Set<RecoveryAccessIntent>().AnyAsync(x => !x.Confirmed, token)
            || await database.Set<RecoveryErasureIntent>().AnyAsync(x => !x.Confirmed, token)
            || await database.PrivacyErasureOperations.AnyAsync(x => x.State != "Completed", token))
            throw new WorkspaceOperator.RefusedException("Reconcile pending workspace checkpoints before starting writers.");
        long generation = await database.Set<WorkspaceRecoveryStateEntity>().Where(x => x.Id == 1)
            .Select(x => x.ErasureGeneration).SingleAsync(token);
        ErasureCheckpointJournal.RequireStorageGeneration(tenant.GetRequiredService<WorkspaceContext>().Required, generation);
    }
}
