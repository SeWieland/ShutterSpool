using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using ShutterSpool.Application.Security;
using ShutterSpool.Domain.Security;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ShutterSpool.Infrastructure.Persistence;

internal sealed partial class EfAccessGrantStore : IWorkspaceInvitationStore
{
    private const string Pending = "pending";
    private const string Expired = "expired";
    private const string Accepted = "accepted";
    private const string Invalidated = "invalidated";
    private const string ExistingMember = "existingMember";
    private const string NotFound = "notFound";
    private const string MembershipRemoved = "membershipRemoved";
    private const string Cancelled = "cancelled";

    public async Task<WorkspaceInvitation[]> ListInvitationsAsync(CancellationToken cancellationToken) =>
        await InvitationQuery(await DatabaseNowAsync(cancellationToken)).ToArrayAsync(cancellationToken);

    public async Task<WorkspaceInvitation[]> ListOwnInvitationsAsync(string issuer, string subject, CancellationToken cancellationToken)
    {
        WorkspaceInvitation[] offers = await InvitationQuery(await DatabaseNowAsync(cancellationToken), issuer, subject).ToArrayAsync(cancellationToken);
        if (offers.Length == 0) return offers;
        var terms = await CurrentTermsAsync(cancellationToken);
        return [.. offers.Select(offer => WithTerms(offer, terms))];
    }

    private Task<WorkspaceInvitationTermsEntity?> CurrentTermsAsync(CancellationToken token) =>
        database.Set<WorkspaceInvitationTermsEntity>().AsNoTracking().SingleOrDefaultAsync(token);

    private static WorkspaceInvitation WithTerms(WorkspaceInvitation offer, WorkspaceInvitationTermsEntity? terms) =>
        offer with { TermsRequired = terms is not null,
            Terms = terms is { Version: not null, Text: not null } ? new(terms.Version, terms.Text) : null };

    private IQueryable<WorkspaceInvitation> InvitationQuery(DateTimeOffset now, string? issuer = null, string? subject = null, Guid? id = null) =>
        from offer in database.Set<WorkspaceInvitationEntity>().AsNoTracking()
        where (issuer == null || offer.RecipientIssuer == issuer && offer.RecipientSubject == subject) && (id == null || offer.Id == id)
        orderby offer.CreatedAt, offer.Id
        select new WorkspaceInvitation(offer.Id, offer.RecipientIssuer, offer.RecipientSubject, offer.RecipientLabel, offer.Role,
            offer.Status == Pending && offer.ExpiresAt <= now ? Expired : offer.Status,
            offer.Revision, offer.CreatedAt, offer.ExpiresAt);

    public async Task<WorkspaceInvitationResult> ChangeInvitationAsync(WorkspaceInvitationChange change, CancellationToken cancellationToken)
    {
        var action = ValidateInvitationAction(change);
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        // Join and membership removal must share the existing access-change transaction boundary.
        await LockAsync(cancellationToken);
        database.ChangeTracker.Clear();
        DateTimeOffset now = await DatabaseNowAsync(cancellationToken);
        AuthorizationGrant? actor = null;
        if (recovery?.Enabled == true)
        {
            actor = await database.AuthorizationGrants.AsNoTracking().SingleOrDefaultAsync(item =>
                item.Issuer == change.ActorIssuer && item.Subject == change.ActorSubject, cancellationToken);
            if (change is not WorkspaceInvitationAccept && (actor?.IsActive != true || !WorkspaceAccessPolicy.CanAdminister(actor.Role)))
                return new(change.OperationId, Denied);
        }
        string request = SerializeInvitationRequest(change);
        WorkspaceAccessOperationEntity? recorded = await database.Set<WorkspaceAccessOperationEntity>().AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == change.OperationId, cancellationToken);
        if (recorded is not null)
        {
            if (recorded.Kind != "invitation-" + action.Kind || recorded.Request != request) return new(change.OperationId, Conflict);
            await checkpoint.AcknowledgeCommittedAsync(change.OperationId, cancellationToken);
            var prior = await ReplayInvitationAsync(change, JsonSerializer.Deserialize<WorkspaceInvitationResult>(recorded.Result)!, now, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return prior;
        }

        return await ApplyNewInvitationAsync(change, action, request, actor, now, transaction, cancellationToken);
    }

    private async Task<WorkspaceInvitationResult> ApplyNewInvitationAsync(WorkspaceInvitationChange change, (string Kind, Guid? Id) action,
        string request, AuthorizationGrant? actor, DateTimeOffset now, IDbContextTransaction transaction, CancellationToken cancellationToken)
    {
        WorkspaceInvitationTermsEntity? terms = change is WorkspaceInvitationAccept ? await CurrentTermsAsync(cancellationToken) : null;
        var (offer, member) = await LoadInvitationTargetAsync(change, action.Id, cancellationToken);
        string before = JsonSerializer.Serialize(new { Offer = offer, Membership = member is null ? null : Membership(member) });
        long? beforeRevision = offer?.Revision;
        WorkspaceInvitationResult result = change switch
        {
            WorkspaceInvitationCreate command => await CreateInvitationAsync(command, offer, member, now, cancellationToken),
            WorkspaceInvitationRenew command => RenewInvitation(command, offer, member, now),
            WorkspaceInvitationCancel command => CancelInvitation(command, offer, member, now),
            WorkspaceInvitationAccept command => AcceptInvitation(command, offer, member, now, terms),
            _ => throw new ArgumentException("Unknown invitation action."),
        };
        var assent = terms is not null && change is WorkspaceInvitationAccept && result.Status == Applied
            ? new { terms.WorkspaceId, terms.Version } : null;
        database.Set<WorkspaceAccessOperationEntity>().Add(new()
        {
            Id = change.OperationId, Request = request, Result = JsonSerializer.Serialize(result), Kind = "invitation-" + action.Kind,
            ActorIssuer = change.ActorIssuer, ActorSubject = change.ActorSubject, TargetId = result.Offer?.Id ?? action.Id ?? Guid.Empty,
            RecordedAt = now, BeforeState = before,
            AfterState = JsonSerializer.Serialize(new { result.Offer, result.Membership, TermsAcceptance = assent }),
        });
        if (result.Status == Applied || result.Status == ExistingMember && result.Offer?.Revision != beforeRevision)
            await CommitInvitationAccessAsync(change, action.Kind, request, actor, offer, cancellationToken);
        else
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        return result.Offer is not null && change is WorkspaceInvitationAccept
            ? result with { Offer = WithTerms(result.Offer, terms) } : result;
    }

    private async Task<(WorkspaceInvitationEntity? Offer, AuthorizationGrant? Member)> LoadInvitationTargetAsync(
        WorkspaceInvitationChange change, Guid? id, CancellationToken cancellationToken)
    {
        AccountEnrollmentIdentity? recipient = (change as WorkspaceInvitationCreate)?.Recipient;
        WorkspaceInvitationEntity? offer = recipient is not null
            ? await database.Set<WorkspaceInvitationEntity>().SingleOrDefaultAsync(item => item.RecipientIssuer == recipient.Issuer
                && item.RecipientSubject == recipient.Subject, cancellationToken)
            : await database.Set<WorkspaceInvitationEntity>().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        string? issuer = recipient?.Issuer ?? offer?.RecipientIssuer;
        string? subject = recipient?.Subject ?? offer?.RecipientSubject;
        AuthorizationGrant? member = issuer is null ? null : await database.AuthorizationGrants.SingleOrDefaultAsync(item =>
            item.Issuer == issuer && item.Subject == subject, cancellationToken);
        return (offer, member);
    }

    private async Task CommitInvitationAccessAsync(WorkspaceInvitationChange change, string kind, string request, AuthorizationGrant? actor,
        WorkspaceInvitationEntity? offer, CancellationToken cancellationToken)
    {
        // A protected-record exchange can outlast the remaining offer lifetime.
        Func<CancellationToken, Task>? verifyExpiry = recovery?.Enabled == true && change is WorkspaceInvitationAccept && offer is not null
            ? async ct =>
            {
                if (await DatabaseNowAsync(ct) >= offer.ExpiresAt)
                    throw new InvalidOperationException("The invitation expired while confirming access. Reconcile the pending operation.");
            } : null;
        await checkpoint.CommitAsync(change.OperationId, "invitation-" + kind, SerializeAccessIntent(request, actor), cancellationToken, verifyExpiry);
    }

    private static string SerializeInvitationRequest(WorkspaceInvitationChange change)
    {
        if (change is not WorkspaceInvitationAccept accept) return JsonSerializer.Serialize(change, change.GetType());
        // Audit replays and pending access intents compare the original persisted request byte for byte.
        JsonObject request = JsonSerializer.SerializeToNode(accept)!.AsObject();
        if (accept.TermsVersion is null) request.Remove(nameof(accept.TermsVersion));
        if (!accept.AcceptTerms) request.Remove(nameof(accept.AcceptTerms));
        return request.ToJsonString();
    }

    internal async Task<bool> ResumeAccessAsync(Guid operationId, string kind, string request, CancellationToken token)
    {
        var authorized = JsonSerializer.Deserialize<AccessIntentPayload>(request)!;
        if (authorized.ActorId is Guid actor && !await database.AuthorizationGrants.AsNoTracking()
            .AnyAsync(item => item.Id == actor && item.Revision == authorized.ActorRevision, token))
            return false;
        request = authorized.Request;
        if (kind == "membership")
        {
            var change = JsonSerializer.Deserialize<AccessChange>(request)!;
            if (change.OperationId != operationId) throw new InvalidOperationException("Membership intent identity is inconsistent.");
            return (await ChangeAsync(change, token)).Status == Applied;
        }
        WorkspaceInvitationChange invitation = kind switch
        {
            "invitation-create" => JsonSerializer.Deserialize<WorkspaceInvitationCreate>(request)!,
            "invitation-renew" => JsonSerializer.Deserialize<WorkspaceInvitationRenew>(request)!,
            "invitation-cancel" => JsonSerializer.Deserialize<WorkspaceInvitationCancel>(request)!,
            "invitation-accept" => JsonSerializer.Deserialize<WorkspaceInvitationAccept>(request)!,
            _ => throw new InvalidOperationException("Unknown workspace access intent."),
        };
        if (invitation.OperationId != operationId) throw new InvalidOperationException("Invitation intent identity is inconsistent.");
        if (authorized.ActorId is null && await database.AuthorizationGrants.AnyAsync(item =>
            item.Issuer == invitation.ActorIssuer && item.Subject == invitation.ActorSubject, token))
            return false;
        var result = await ChangeInvitationAsync(invitation, token);
        return result.Status == Applied || result.Status == ExistingMember && await database.Set<RecoveryAccessIntent>()
            .AsNoTracking().AnyAsync(item => item.Id == operationId && item.Applied == true, token);
    }

    private static (string Kind, Guid? Id) ValidateInvitationAction(WorkspaceInvitationChange change)
    {
        if (change.OperationId == Guid.Empty || !Bounded(change.ActorIssuer, 2048) || !Bounded(change.ActorSubject, 512))
            throw new ArgumentException("Provide an operation ID and authenticated principal.");
        (string Kind, Guid? Id, long Revision) action = change switch
        {
            WorkspaceInvitationCreate create when Bounded(create.Recipient.Issuer, 2048) && Bounded(create.Recipient.Subject, 512)
                && Bounded(create.Recipient.Email, 256) && WorkspaceAccessPolicy.IsInvitationRole(create.Role) => ("create", (Guid?)null, 0),
            WorkspaceInvitationRenew renew when WorkspaceAccessPolicy.IsInvitationRole(renew.Role) => ("renew", renew.InvitationId, renew.ExpectedRevision),
            WorkspaceInvitationCancel cancel => ("cancel", cancel.InvitationId, cancel.ExpectedRevision),
            WorkspaceInvitationAccept accept => ("accept", accept.InvitationId, accept.ExpectedRevision),
            _ => throw new ArgumentException("Provide a valid invitation action, recipient and non-Owner role."),
        };
        if (action.Id == Guid.Empty || action.Revision < 0) throw new ArgumentException("Provide an invitation ID and current revision.");
        return (action.Kind, action.Id);
    }

    private async Task<WorkspaceInvitationResult> ReplayInvitationAsync(WorkspaceInvitationChange change, WorkspaceInvitationResult prior,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        string? issuer = prior.Offer?.RecipientIssuer ?? prior.Membership?.Issuer;
        string? subject = prior.Offer?.RecipientSubject ?? prior.Membership?.Subject;
        WorkspaceMembership? member = issuer is null ? null : await GetAsync(issuer, subject!, cancellationToken);
        WorkspaceInvitation? current = prior.Offer is null ? null : await InvitationQuery(now, id: prior.Offer.Id).SingleOrDefaultAsync(cancellationToken);
        string status = prior.Status;
        if (prior.Status is Applied or ExistingMember && (change is WorkspaceInvitationAccept || prior.Status == ExistingMember) && member?.IsActive != true)
            status = MembershipRemoved;
        else if (change is not WorkspaceInvitationAccept && prior.Offer is not null && current?.Revision != prior.Offer.Revision)
            status = Conflict;
        if (change is WorkspaceInvitationAccept && current is not null) current = WithTerms(current, await CurrentTermsAsync(cancellationToken));
        return prior with { Status = status, Offer = current, Membership = member };
    }

    private async Task<WorkspaceInvitationResult> CreateInvitationAsync(WorkspaceInvitationCreate change, WorkspaceInvitationEntity? offer,
        AuthorizationGrant? member, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (member?.IsActive == true) return InvitationResult(change, ExistingMember, offer, member, now);
        if (offer is not null && offer.Status is not (Accepted or Invalidated)) return InvitationResult(change, Conflict, offer, member, now);
        if (offer is not null)
        {
            // Inviting a removed member requires a new offer identity; old offers never revive.
            database.Remove(offer);
            await database.SaveChangesAsync(cancellationToken);
        }
        offer = new()
        {
            RecipientIssuer = change.Recipient.Issuer, RecipientSubject = change.Recipient.Subject, RecipientLabel = change.Recipient.Email,
            Role = change.Role, Status = Pending, Revision = 1, CreatedAt = now, ExpiresAt = now.AddHours(24),
        };
        database.Add(offer);
        return InvitationResult(change, Applied, offer, member, now);
    }

    private static WorkspaceInvitationResult RenewInvitation(WorkspaceInvitationRenew change, WorkspaceInvitationEntity? offer,
        AuthorizationGrant? member, DateTimeOffset now)
    {
        if (offer is null) return new(change.OperationId, NotFound);
        if (offer.Status is Accepted or Invalidated) return InvitationResult(change, offer.Status, offer, member, now);
        if (offer.Revision != change.ExpectedRevision) return InvitationResult(change, Conflict, offer, member, now);
        if (member?.IsActive == true) return InvitationResult(change, ExistingMember, offer, member, now);
        offer.Revision++;
        offer.Status = Pending;
        offer.Role = change.Role;
        offer.CreatedAt = now;
        offer.ExpiresAt = now.AddHours(24);
        return InvitationResult(change, Applied, offer, member, now);
    }

    private static WorkspaceInvitationResult CancelInvitation(WorkspaceInvitationCancel change, WorkspaceInvitationEntity? offer,
        AuthorizationGrant? member, DateTimeOffset now)
    {
        if (offer is null) return new(change.OperationId, NotFound);
        if (offer.Status is Accepted or Invalidated) return InvitationResult(change, offer.Status, offer, member, now);
        if (offer.Revision != change.ExpectedRevision) return InvitationResult(change, Conflict, offer, member, now);
        offer.Status = Cancelled;
        offer.Revision++;
        return InvitationResult(change, Applied, offer, member, now);
    }

    private WorkspaceInvitationResult AcceptInvitation(WorkspaceInvitationAccept change, WorkspaceInvitationEntity? offer,
        AuthorizationGrant? member, DateTimeOffset now, WorkspaceInvitationTermsEntity? terms)
    {
        if (offer is null || offer.RecipientIssuer != change.ActorIssuer || offer.RecipientSubject != change.ActorSubject)
            return new(change.OperationId, NotFound);
        if (!change.EmailVerified) return new(change.OperationId, "verificationRequired");
        if (offer.Status == Accepted) return InvitationResult(change, member?.IsActive == true ? ExistingMember : MembershipRemoved, offer, member, now);
        if (offer.Revision != change.ExpectedRevision) return InvitationResult(change, Conflict, offer, member, now);
        if (offer.Status != Pending) return InvitationResult(change, offer.Status, offer, member, now);
        if (now >= offer.ExpiresAt) return InvitationResult(change, Expired, offer, member, now);
        if (terms is not null && (terms.Version is null || terms.Text is null || !change.AcceptTerms || change.TermsVersion != terms.Version))
            return InvitationResult(change, "termsRequired", offer, member, now);
        bool existing = member?.IsActive == true;
        if (!existing) member = GrantInvitedRole(offer, member, now);
        offer.Status = Accepted;
        offer.Revision++;
        return InvitationResult(change, existing ? ExistingMember : Applied, offer, member, now);
    }

    private AuthorizationGrant GrantInvitedRole(WorkspaceInvitationEntity offer, AuthorizationGrant? member, DateTimeOffset now)
    {
        if (member is null)
        {
            member = new()
            {
                Issuer = offer.RecipientIssuer, Subject = offer.RecipientSubject, Role = offer.Role, IsActive = true, JoinedAt = now,
            };
            database.AuthorizationGrants.Add(member);
            return member;
        }
        member.IsActive = true;
        member.Role = offer.Role;
        member.Revision++;
        return member;
    }

    private static WorkspaceInvitationResult InvitationResult(WorkspaceInvitationChange change, string status,
        WorkspaceInvitationEntity? offer, AuthorizationGrant? member, DateTimeOffset now)
    {
        WorkspaceMembership? membership = member is null ? null : Membership(member);
        if (offer is null) return new(change.OperationId, status, null, membership);
        string offerStatus = offer.Status == Pending && now >= offer.ExpiresAt ? Expired : offer.Status;
        return new(change.OperationId, status, new(offer.Id, offer.RecipientIssuer, offer.RecipientSubject, offer.RecipientLabel,
            offer.Role, offerStatus, offer.Revision, offer.CreatedAt, offer.ExpiresAt), membership);
    }

    private Task<DateTimeOffset> DatabaseNowAsync(CancellationToken cancellationToken) =>
        database.Database.SqlQuery<DateTimeOffset>($"SELECT clock_timestamp() AS \"Value\"").SingleAsync(cancellationToken);
    private static bool Bounded(string? value, int length) => !string.IsNullOrWhiteSpace(value) && value.Length <= length && !value.Any(char.IsControl);

    private async Task<Guid[]> InvalidateRemovedMemberInvitationsAsync(AuthorizationGrant target, CancellationToken cancellationToken)
    {
        if (target.IsActive) return [];
        WorkspaceInvitationEntity[] offers = await database.Set<WorkspaceInvitationEntity>().Where(item => item.Status == Pending
            && item.RecipientIssuer == target.Issuer && item.RecipientSubject == target.Subject).ToArrayAsync(cancellationToken);
        foreach (WorkspaceInvitationEntity offer in offers) { offer.Status = Invalidated; offer.Revision++; }
        return [.. offers.Select(item => item.Id)];
    }
}
