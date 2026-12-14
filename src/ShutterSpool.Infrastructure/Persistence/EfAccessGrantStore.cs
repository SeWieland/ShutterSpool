using Microsoft.EntityFrameworkCore;
using ShutterSpool.Application.Security;
using ShutterSpool.Domain.Security;
using System.Text.Json;

namespace ShutterSpool.Infrastructure.Persistence;

internal sealed partial class EfAccessGrantStore(ShutterSpoolDbContext database, RecoveryCheckpoint? recovery = null) : IAccessGrantStore
{
    private readonly WorkspaceAccessCheckpoint checkpoint = new(database, recovery);
    private sealed record AccessIntentPayload(string Request, Guid? ActorId, long? ActorRevision);
    private const string Applied = "applied";
    private const string Conflict = "conflict";
    private const string Denied = "denied";

    public async Task<WorkspaceMembership?> GetAsync(string issuer, string subject, CancellationToken cancellationToken)
    {
        AuthorizationGrant? grant = await database.AuthorizationGrants.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Issuer == issuer && item.Subject == subject, cancellationToken);
        return grant is null ? null : Membership(grant);
    }

    public async Task<WorkspaceRosterEntry[]> ListRosterAsync(CancellationToken cancellationToken) =>
        [.. (await database.AuthorizationGrants.AsNoTracking().OrderBy(item => item.Subject).ThenBy(item => item.Id).ToArrayAsync(cancellationToken))
            .Select(item => new WorkspaceRosterEntry(Membership(item), item.IsActive ? item.VerifiedEmail : null, item.JoinedAt))];

    public async Task UpdateRosterProfileAsync(Guid membershipId, long expectedRevision, string? displayName, string? verifiedEmail,
        CancellationToken cancellationToken)
    {
        if (displayName?.Length > 256) throw new ArgumentException("Display names must be at most 256 characters.", nameof(displayName));
        if (verifiedEmail?.Length > 254) throw new ArgumentException("Email addresses must be at most 254 characters.", nameof(verifiedEmail));
        // A request admitted before removal or rejoining cannot repopulate stale profile data.
        await database.AuthorizationGrants.Where(item => item.Id == membershipId && item.Revision == expectedRevision && item.IsActive
                && (item.DisplayName != displayName || item.VerifiedEmail != verifiedEmail))
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.DisplayName, displayName)
                .SetProperty(item => item.VerifiedEmail, verifiedEmail), cancellationToken);
    }

    public async Task<WorkspaceViewerPolicy> GetViewerPolicyAsync(CancellationToken cancellationToken)
    {
        WorkspaceViewerPolicyEntity? row = await database.Set<WorkspaceViewerPolicyEntity>().AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (row is null && database.Database.IsRelational()) throw new InvalidOperationException("The workspace access policy is unavailable.");
        return row is null ? new(false, 0) : ViewerPolicy(row);
    }

    public async Task<AccessChangeResult> ChangeAsync(AccessChange change, CancellationToken cancellationToken)
    {
        if (change.OperationId == Guid.Empty || change.ExpectedRevision < 0)
            throw new ArgumentException("Provide an operation ID and current revision.");
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(cancellationToken);
        string request = JsonSerializer.Serialize(change);
        WorkspaceAccessOperationEntity? recorded = await database.Set<WorkspaceAccessOperationEntity>().AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == change.OperationId, cancellationToken);
        if (recorded is not null)
        {
            if (recorded.Kind != change.Kind.ToString() || JsonSerializer.Deserialize<AccessChange>(recorded.Request) != change)
                return new(change.OperationId, Conflict);
            await checkpoint.AcknowledgeCommittedAsync(change.OperationId, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return JsonSerializer.Deserialize<AccessChangeResult>(recorded.Result)! with { IsReplay = true };
        }

        // Always read current authority inside the tenant serialization boundary.
        database.ChangeTracker.Clear();
        AuthorizationGrant? actor = await database.AuthorizationGrants.SingleOrDefaultAsync(item =>
            item.Issuer == change.ActorIssuer && item.Subject == change.ActorSubject && item.IsActive, cancellationToken);
        AuthorizationGrant? target = change.Kind == AccessChangeKind.Leave ? actor
            : await database.AuthorizationGrants.SingleOrDefaultAsync(item => item.Id == change.TargetId, cancellationToken);
        WorkspaceViewerPolicyEntity policy = await database.Set<WorkspaceViewerPolicyEntity>().SingleAsync(cancellationToken);
        string beforeState = JsonSerializer.Serialize(new { Actor = actor is null ? null : Membership(actor),
            Target = target is null ? null : Membership(target), Policy = ViewerPolicy(policy) });
        string accessIntentPayload = SerializeAccessIntent(request, actor);
        AccessChangeResult result = await ApplyChangeAsync(change, actor, target, policy, cancellationToken);
        Guid[] invalidatedOffers = result.Status == Applied && change.Kind != AccessChangeKind.ViewerPolicy
            ? await InvalidateRemovedMemberInvitationsAsync(target!, cancellationToken) : [];
        RecordChange(change, request, result, target, policy, beforeState, invalidatedOffers);
        if (result.Status == Applied)
            await checkpoint.CommitAsync(change.OperationId, "membership", accessIntentPayload, cancellationToken);
        else
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        return result;
    }

    private async Task<AccessChangeResult> ApplyChangeAsync(AccessChange change, AuthorizationGrant? actor,
        AuthorizationGrant? target, WorkspaceViewerPolicyEntity policy, CancellationToken token)
    {
        if (actor is null || !Enum.IsDefined(actor.Role)) return new(change.OperationId, Denied);
        if (change.Kind == AccessChangeKind.ViewerPolicy) return ChangeViewerPolicy(change, actor, policy);
        if (target is null || !target.IsActive) return new(change.OperationId, "notFound");
        if (change.Kind != AccessChangeKind.Leave && !WorkspaceAccessPolicy.CanManageMember(actor.Role, target.Role))
            return new(change.OperationId, Denied);
        return change.Kind switch
        {
            AccessChangeKind.Role => await ChangeRoleAsync(change, actor, target, token),
            AccessChangeKind.PromoteOwner => PromoteOwner(change, actor, target),
            AccessChangeKind.Remove or AccessChangeKind.Leave => await RemoveOrLeaveAsync(change, target, token),
            _ => new(change.OperationId, Denied),
        };
    }

    private static AccessChangeResult ChangeViewerPolicy(AccessChange change, AuthorizationGrant actor, WorkspaceViewerPolicyEntity policy)
    {
        if (!WorkspaceAccessPolicy.CanAdminister(actor.Role)) return new(change.OperationId, Denied);
        if (change.RequireDeviceUnlockForOfflineBrowsing.HasValue && actor.Role != WorkspaceRole.Owner)
            return new(change.OperationId, Denied);
        if (policy.Revision != change.ExpectedRevision)
            return new(change.OperationId, Conflict, ViewerPolicy: ViewerPolicy(policy));
        policy.IncludeUnreleased = change.IncludeUnreleased ?? policy.IncludeUnreleased;
        policy.AllowViewerJpegDownloadsAndSharing = change.AllowViewerJpegDownloadsAndSharing ?? policy.AllowViewerJpegDownloadsAndSharing;
        policy.RequireDeviceUnlockForOfflineBrowsing = change.RequireDeviceUnlockForOfflineBrowsing
            ?? policy.RequireDeviceUnlockForOfflineBrowsing;
        policy.Revision++;
        return new(change.OperationId, Applied, ViewerPolicy: ViewerPolicy(policy));
    }

    private async Task<AccessChangeResult> ChangeRoleAsync(AccessChange change, AuthorizationGrant actor, AuthorizationGrant target, CancellationToken token)
    {
        if (!WorkspaceAccessPolicy.CanChangeRole(actor.Role, target.Role, change.Role)) return new(change.OperationId, Denied);
        if (target.Revision != change.ExpectedRevision) return new(change.OperationId, Conflict, Membership(target));
        if (target.Role == WorkspaceRole.Owner && !await HasOtherOwnerAsync(target.Id, token))
            return new(change.OperationId, "lastOwner", Membership(target));
        target.Role = change.Role!.Value;
        target.Revision++;
        return new(change.OperationId, Applied, Membership(target));
    }

    private static AccessChangeResult PromoteOwner(AccessChange change, AuthorizationGrant actor, AuthorizationGrant target)
    {
        if (!WorkspaceAccessPolicy.CanPromoteOwner(actor.Role, change.Confirmed)) return new(change.OperationId, Denied);
        if (target.Revision != change.ExpectedRevision) return new(change.OperationId, Conflict, Membership(target));
        target.Role = WorkspaceRole.Owner;
        target.Revision++;
        return new(change.OperationId, Applied, Membership(target));
    }

    private async Task<AccessChangeResult> RemoveOrLeaveAsync(AccessChange change, AuthorizationGrant target, CancellationToken token)
    {
        if (target.Revision != change.ExpectedRevision) return new(change.OperationId, Conflict, Membership(target));
        if (target.Role == WorkspaceRole.Owner && !await HasOtherOwnerAsync(target.Id, token))
            return new(change.OperationId, "lastOwner", Membership(target));
        target.IsActive = false;
        target.VerifiedEmail = null;
        // A profile write can commit after the target was read with a null email.
        database.Entry(target).Property(item => item.VerifiedEmail).IsModified = true;
        target.Revision++;
        return new(change.OperationId, Applied, Membership(target));
    }

    private Task<bool> HasOtherOwnerAsync(Guid target, CancellationToken token) => database.AuthorizationGrants
        .AnyAsync(item => item.IsActive && item.Role == WorkspaceRole.Owner && item.Id != target, token);

    private void RecordChange(AccessChange change, string request, AccessChangeResult result, AuthorizationGrant? target,
        WorkspaceViewerPolicyEntity policy, string beforeState, Guid[] invalidatedOffers) => database.Set<WorkspaceAccessOperationEntity>().Add(new()
        {
            Id = change.OperationId, Request = request, Result = JsonSerializer.Serialize(result),
            ActorIssuer = change.ActorIssuer, ActorSubject = change.ActorSubject, Kind = change.Kind.ToString(),
            TargetId = target?.Id ?? change.TargetId, RecordedAt = DateTimeOffset.UtcNow,
            BeforeState = beforeState, AfterState = JsonSerializer.Serialize(new { Target = target is null ? null : Membership(target),
                Policy = ViewerPolicy(policy), InvalidatedOffers = invalidatedOffers }),
        });

    private Task<int> LockAsync(CancellationToken token) => database.Database.ExecuteSqlRawAsync(
        "SELECT pg_advisory_xact_lock(hashtextextended('shutterspool-workspace-access', 0))", token);
    private static string SerializeAccessIntent(string request, AuthorizationGrant? actor) =>
        JsonSerializer.Serialize(new AccessIntentPayload(request, actor?.Id, actor?.Revision));

    private static WorkspaceMembership Membership(AuthorizationGrant grant) =>
        new(grant.Id, grant.Issuer, grant.Subject, grant.Role, grant.Revision, grant.IsActive, grant.DisplayName);
    private static WorkspaceViewerPolicy ViewerPolicy(WorkspaceViewerPolicyEntity policy) =>
        new(policy.IncludeUnreleased, policy.Revision, policy.AllowViewerJpegDownloadsAndSharing, policy.RequireDeviceUnlockForOfflineBrowsing);

    public Task<bool> IsActiveAsync(string issuer, string subject, CancellationToken cancellationToken) =>
        database.AuthorizationGrants.AsNoTracking().AnyAsync(grant => grant.IsActive && grant.Issuer == issuer && grant.Subject == subject
            && (grant.Role == WorkspaceRole.Owner || grant.Role == WorkspaceRole.Administrator
                || grant.Role == WorkspaceRole.Curator || grant.Role == WorkspaceRole.Viewer), cancellationToken);

    internal async Task PrepareInitialOwnerAsync(Guid operation, string issuer, string subject,
        string? operatorIdentity, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(operatorIdentity) || operatorIdentity.Length > 512)
            throw new ArgumentException("Initial Owner setup requires a trusted host operator identity of at most 512 characters.");
        if (database.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Initial Owner setup must share the tenant provisioning transaction.");
        await LockAsync(token);
        WorkspaceViewerPolicyEntity policy = await database.Set<WorkspaceViewerPolicyEntity>().SingleAsync(token);
        if (await database.AuthorizationGrants.AnyAsync(token)
            || await database.Set<WorkspaceAccessOperationEntity>().AnyAsync(item => item.Id == operation, token))
            throw new InvalidOperationException("An uncompleted initial setup cannot replace existing workspace authority or its operation record.");
        DateTimeOffset now = await DatabaseNowAsync(token);
        var owner = new AuthorizationGrant
        {
            Issuer = issuer, Subject = subject, Role = WorkspaceRole.Owner, IsActive = true, IsBootstrap = true, JoinedAt = now,
        };
        string beforeState = JsonSerializer.Serialize(new { Target = (WorkspaceMembership?)null,
            Policy = ViewerPolicy(policy) });
        database.AuthorizationGrants.Add(owner);
        var result = new AccessChangeResult(operation, Applied, Membership(owner));
        database.Set<WorkspaceAccessOperationEntity>().Add(new()
        {
            Id = operation, Kind = "operator-setup", ActorIssuer = "host-operator", ActorSubject = operatorIdentity,
            TargetId = owner.Id, RecordedAt = now,
            Request = JsonSerializer.Serialize(new { TargetIssuer = issuer, TargetSubject = subject, OperatorIdentity = operatorIdentity }),
            Result = JsonSerializer.Serialize(result), BeforeState = beforeState,
            AfterState = JsonSerializer.Serialize(new { Target = Membership(owner),
                Policy = ViewerPolicy(policy) }),
        });
    }

}
