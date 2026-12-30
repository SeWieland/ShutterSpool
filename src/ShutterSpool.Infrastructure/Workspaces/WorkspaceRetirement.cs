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

internal sealed record WorkspaceRetirement(string Name, Guid WorkspaceId, string StorageIdentity, string DatabaseName,
    string StorageRoot, bool CheckOnly)
{
    internal async Task RunAsync(IConfiguration configuration, WorkspaceControlDbContext control,
        WorkspaceWriterLease writers, CancellationToken token)
    {
        string name = WorkspaceManifest.CanonicalName(configuration, Name);
        WorkspaceManifest manifest = WorkspaceManifest.Read(configuration, name);
        string runtimeTarget = WorkspaceManifest.Target(manifest.ConnectionString);
        if (DatabaseName != new NpgsqlConnectionStringBuilder(manifest.ConnectionString).Database || StorageRoot != manifest.StorageRoot)
            throw new WorkspaceOperator.RefusedException("The selected database or root differs from the intended retirement target.");

        WorkspaceRecord[] candidates = await control.Workspaces.Where(item => item.Id == WorkspaceId || item.Name == name
            || item.StorageIdentity == StorageIdentity || item.StorageRoot == StorageRoot || item.RuntimeTarget == runtimeTarget).ToArrayAsync(token);
        var expected = new WorkspaceDefinition(WorkspaceId, name, StorageIdentity, StorageRoot, manifest.AllocatedBytes);
        if (CheckOnly && candidates.Length == 0)
            throw new WorkspaceOperator.RefusedException("The selected registration is absent.");
        if (candidates.Length > 0 && !(candidates is [var match] && match.Ready && match.Definition == expected
            && match.RuntimeTarget == runtimeTarget && manifest.WithRecordedOwner(match.Provisioning).MatchesProof(match.Provisioning)))
            throw new WorkspaceOperator.RefusedException("The current registration differs from the authorized retirement target.");

        // A retry after deregistration must still prove the original tenant is present and quiescent.
        writers.Acquire(expected);
        await using var tenant = new ShutterSpoolDbContext(new DbContextOptionsBuilder<ShutterSpoolDbContext>()
            .UseNpgsql(manifest.ConnectionString).Options);
        await WorkspaceRuntime.ValidateDatabaseAsync(tenant, expected, token);
        if (candidates is [var registered] && WorkspaceRuntime.ValidateRoot(expected).ProvisionOperation != registered.OperationId)
            throw new WorkspaceOperator.RefusedException("The storage marker belongs to a different provisioning operation.");
        await RequireNoCommitmentsAsync(tenant, token);
        if (!CheckOnly && candidates is [var target])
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
