using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;
using ShutterSpool.Application.Ingest;
using ShutterSpool.Application.Ingress;
using ShutterSpool.Application.Workspaces;
using ShutterSpool.Domain.Delivery;
using ShutterSpool.Infrastructure.Composition;
using ShutterSpool.Infrastructure.Persistence;

namespace ShutterSpool.Infrastructure.Workspaces;

internal static class WorkspaceRetirement
{
    internal static async Task RunAsync(IConfiguration configuration, WorkspaceControlDbContext control,
        WorkspaceWriterLease writers, string name, Guid workspaceId, string storageIdentity, string databaseName,
        string storageRoot, bool checkOnly, CancellationToken token)
    {
        name = WorkspaceManifest.CanonicalName(configuration, name);
        WorkspaceManifest manifest = WorkspaceManifest.Read(configuration, name);
        string runtimeTarget = WorkspaceManifest.Target(manifest.ConnectionString);
        if (databaseName != new NpgsqlConnectionStringBuilder(manifest.ConnectionString).Database || storageRoot != manifest.StorageRoot)
            throw new WorkspaceOperator.RefusedException("The selected database or root differs from the intended retirement target.");

        WorkspaceRecord[] candidates = await control.Workspaces.Where(item => item.Id == workspaceId || item.Name == name
            || item.StorageIdentity == storageIdentity || item.StorageRoot == storageRoot || item.RuntimeTarget == runtimeTarget).ToArrayAsync(token);
        var expected = new WorkspaceDefinition(workspaceId, name, storageIdentity, storageRoot, manifest.AllocatedBytes);
        if (checkOnly && candidates.Length == 0)
            throw new WorkspaceOperator.RefusedException("The selected registration is absent.");
        if (candidates.Length > 0 && !(candidates is [var match] && match.Ready && match.Definition == expected
            && match.RuntimeTarget == runtimeTarget && manifest.MatchesProof(match.Provisioning)))
            throw new WorkspaceOperator.RefusedException("The current registration differs from the authorized retirement target.");

        // A retry after deregistration must still prove the original tenant is present and quiescent.
        writers.Acquire(expected);
        await using var tenant = new ShutterSpoolDbContext(new DbContextOptionsBuilder<ShutterSpoolDbContext>()
            .UseNpgsql(manifest.ConnectionString).Options);
        await WorkspaceRuntime.ValidateDatabaseAsync(tenant, expected, token);
        if (candidates is [var registered] && WorkspaceRuntime.ValidateRoot(expected).ProvisionOperation != registered.OperationId)
            throw new WorkspaceOperator.RefusedException("The storage marker belongs to a different provisioning operation.");
        await RequireNoCommitmentsAsync(tenant, token);
        if (!checkOnly && candidates is [var target])
        {
            // The control foreign key removes only this registration's ingress routes in the same commit.
            control.Workspaces.Remove(target);
            await control.SaveChangesAsync(token);
        }
    }

    private static async Task RequireNoCommitmentsAsync(ShutterSpoolDbContext tenant, CancellationToken token)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (await tenant.PreservationHolds.AnyAsync(hold => hold.ResolvedAt == null, token)
            || await tenant.GalleryProtections.AnyAsync(protection => protection.ExpiresAt > now, token)
            || await tenant.Captures.AnyAsync(capture => capture.RestoreProtectedUntil > now, token))
            throw new WorkspaceOperator.RefusedException("Resolve outstanding preservation or availability commitments before retiring the workspace.");
        if (await tenant.Deliveries.AnyAsync(delivery => delivery.State != DeliveryState.Delivered && delivery.State != DeliveryState.Superseded, token)
            || await tenant.DeliveryAttempts.AnyAsync(attempt => attempt.FinishedAt == null, token))
            throw new WorkspaceOperator.RefusedException("Resolve outstanding delivery work before retiring the workspace.");
        if (await tenant.Set<RecoveryAccessIntent>().AnyAsync(intent => !intent.Confirmed, token)
            || await tenant.Set<RecoveryErasureIntent>().AnyAsync(intent => !intent.Confirmed, token))
            throw new WorkspaceOperator.RefusedException("Reconcile pending recovery checkpoints before retiring the workspace.");
        if (await tenant.PrivacyErasureOperations.AnyAsync(operation => operation.State != "Completed", token)
            || await tenant.AssetRemovalOperations.AnyAsync(operation => operation.State != "Removed", token))
            throw new WorkspaceOperator.RefusedException("Reconcile pending removals before retiring the workspace.");
        if (await tenant.Operations.AnyAsync(operation => operation.State != nameof(IngestOperationState.Committed), token)
            || await tenant.CameraUploadAdmissions.AnyAsync(admission => admission.State != CameraTransferState.Completed && admission.State != CameraTransferState.Failed, token)
            || await tenant.SpoolQuotaReservations.AnyAsync(reservation => reservation.State != "Committed", token))
            throw new WorkspaceOperator.RefusedException("Reconcile ingest, quarantine and outstanding reservations before retiring the workspace.");
    }
}
