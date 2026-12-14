using System.Net.Mime;
using ShutterSpool.Domain.Security;
using ShutterSpool.Application.Security;
using ShutterSpool.Server.Api.Live;
using ShutterSpool.Server.Security;
using System.Security.Claims;

namespace ShutterSpool.Server.Api.Workspaces;

public sealed record WorkspaceCapabilitiesResponse(bool CanCurate, bool CanAdminister, bool CanManageMembers, bool CanManageOwners);
/// <summary>Current Viewer permissions and device unlock policy for offline browsing.</summary>
public sealed record WorkspaceViewerPolicyResponse(bool IncludeUnreleased, long Revision, bool AllowViewerJpegDownloadsAndSharing,
    bool RequireDeviceUnlockForOfflineBrowsing)
{
    internal static WorkspaceViewerPolicyResponse From(WorkspaceViewerPolicy policy) =>
        new(policy.IncludeUnreleased, policy.Revision, policy.AllowViewerJpegDownloadsAndSharing, policy.RequireDeviceUnlockForOfflineBrowsing);
}
public sealed record WorkspaceAccessResponse(Guid MembershipId, string Role, long Revision,
    WorkspaceCapabilitiesResponse Capabilities, WorkspaceViewerPolicyResponse ViewerPolicy);
public sealed record WorkspaceMemberResponse(Guid Id, string Issuer, string Subject, string Role, long Revision, bool IsActive, string? DisplayName)
{
    internal static WorkspaceMemberResponse From(WorkspaceMembership item) => new(item.Id, item.Issuer, item.Subject,
        item.Role.ToString(), item.Revision, item.IsActive, ReadableDisplayName(item.DisplayName));

    internal static string? ReadableDisplayName(string? value)
    {
        string? name = value?.Trim();
        if (string.IsNullOrEmpty(name) || Guid.TryParse(name, out _)) return null;
        const int maxLength = 256;
        if (name.Length <= maxLength) return name;
        int length = char.IsHighSurrogate(name[maxLength - 1]) ? maxLength - 1 : maxLength;
        return name[..length];
    }
}
/// <summary>Member details available in the workspace administration roster.</summary>
public sealed record WorkspaceRosterEntryResponse(Guid Id, string Issuer, string Subject, string Role, long Revision, bool IsActive,
    string? DisplayName, string? VerifiedEmail, DateTimeOffset? JoinedAt)
{
    internal static WorkspaceRosterEntryResponse From(WorkspaceRosterEntry entry)
    {
        WorkspaceMemberResponse member = WorkspaceMemberResponse.From(entry.Membership);
        return new(member.Id, member.Issuer, member.Subject, member.Role, member.Revision, member.IsActive, member.DisplayName,
            entry.VerifiedEmail, entry.JoinedAt);
    }
}
public sealed record WorkspaceMembersResponse(WorkspaceRosterEntryResponse[] Items);
public sealed record SafeDeliveryResponse(Guid Id, Guid AssetId, string State, bool CanRetry);
public sealed record SafeDeliverySummaryResponse(SafeDeliveryResponse[] Items, bool Truncated);
public sealed record WorkspaceMemberChangeRequest(Guid OperationId, long ExpectedRevision);
public sealed record WorkspaceMemberRoleRequest(Guid OperationId, long ExpectedRevision, string Role);
public sealed record WorkspaceOwnerPromotionRequest(Guid OperationId, long ExpectedRevision, bool Confirmed);
/// <summary>Updates only the supplied policy fields. The offline device unlock field requires an Owner.</summary>
public sealed record WorkspaceViewerPolicyRequest(Guid OperationId, long ExpectedRevision, bool? IncludeUnreleased = null,
    bool? AllowViewerJpegDownloadsAndSharing = null, bool? RequireDeviceUnlockForOfflineBrowsing = null);
public sealed record WorkspaceAccessChangeResponse(Guid OperationId, string Status, WorkspaceMemberResponse? Membership,
    WorkspaceViewerPolicyResponse? ViewerPolicy, string? ErrorCode);
public sealed class WorkspaceAccessProblemDetails : Microsoft.AspNetCore.Mvc.ProblemDetails
{
    public required string ErrorCode { get; init; }
    public WorkspaceMemberResponse? Membership { get; init; }
    public WorkspaceViewerPolicyResponse? ViewerPolicy { get; init; }
}

public static class WorkspaceAccessEndpoints
{
    public static RouteGroupBuilder MapWorkspaceAccessEndpoints(this RouteGroupBuilder management)
    {
        management.MapGet("/captures/{id:guid}/delivery-summary", async (Guid id, IWorkspaceMediaScope media, CancellationToken token) =>
        {
            SafeDelivery[]? items = await media.GetDeliveriesAsync(id, token);
            return items is null ? Results.NotFound() : Results.Ok(new SafeDeliverySummaryResponse(
                [.. items.Take(1000).Select(item => new SafeDeliveryResponse(item.Id, item.AssetId, item.State, item.CanRetry))], items.Length > 1000));
        }).RequireAuthorization(WorkspacePolicies.Member).Produces<SafeDeliverySummaryResponse>().ProducesProblem(404);
        management.MapGet("/access", async (WorkspaceAccessContext access, HttpContext http, IAccessGrantStore store, CancellationToken token) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            WorkspaceMembership member = access.Membership!;
            WorkspaceViewerPolicy policy = access.ViewerPolicy!;
            string? displayName = WorkspaceMemberResponse.ReadableDisplayName(http.User.FindFirstValue("preferred_username"))
                ?? WorkspaceMemberResponse.ReadableDisplayName(http.User.FindFirstValue(ClaimTypes.Name))
                ?? WorkspaceMemberResponse.ReadableDisplayName(http.User.FindFirstValue("name"));
            await store.UpdateRosterProfileAsync(member.Id, member.Revision, displayName, WorkspaceIdentityClaims.VerifiedEmail(http.User), token);
            return Results.Ok(new WorkspaceAccessResponse(member.Id, member.Role.ToString(), member.Revision,
                new(member.Role != WorkspaceRole.Viewer, access.IsAdministrator, access.IsAdministrator,
                    member.Role == WorkspaceRole.Owner), WorkspaceViewerPolicyResponse.From(policy)));
        }).RequireAuthorization(WorkspacePolicies.Member).Produces<WorkspaceAccessResponse>()
            .Produces(401).ProducesProblem(403).ProducesProblem(503);
        management.MapGet("/members", async (HttpContext http, IAccessGrantStore store, CancellationToken token) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(new WorkspaceMembersResponse([.. (await store.ListRosterAsync(token)).Select(WorkspaceRosterEntryResponse.From)]));
        }).RequireAuthorization(WorkspacePolicies.Administer).Produces<WorkspaceMembersResponse>();
        management.MapGet("/viewer-policy", (WorkspaceAccessContext access, HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(WorkspaceViewerPolicyResponse.From(access.ViewerPolicy!));
        })
            .RequireAuthorization(WorkspacePolicies.Member).Produces<WorkspaceViewerPolicyResponse>();
        management.MapPut("/viewer-policy", (WorkspaceViewerPolicyRequest request, HttpContext http,
            IAccessGrantStore store, LiveChangeNotifier changes) =>
        {
            if (request.IncludeUnreleased is null && request.AllowViewerJpegDownloadsAndSharing is null
                && request.RequireDeviceUnlockForOfflineBrowsing is null)
                return Task.FromResult<IResult>(Results.ValidationProblem(new Dictionary<string, string[]> { ["request"] = ["Provide a policy field to update."] }));
            return ChangeAsync(new(request.OperationId, ActorIssuer(http), ActorSubject(http), Guid.Empty, request.ExpectedRevision,
                AccessChangeKind.ViewerPolicy, IncludeUnreleased: request.IncludeUnreleased,
                AllowViewerJpegDownloadsAndSharing: request.AllowViewerJpegDownloadsAndSharing,
                RequireDeviceUnlockForOfflineBrowsing: request.RequireDeviceUnlockForOfflineBrowsing), store, changes, http.RequestAborted);
        })
            .RequireAuthorization(WorkspacePolicies.Administer).Produces<WorkspaceAccessChangeResponse>().Produces<WorkspaceAccessProblemDetails>(409, MediaTypeNames.Application.ProblemJson).Produces<WorkspaceAccessProblemDetails>(403, MediaTypeNames.Application.ProblemJson).Produces<WorkspaceAccessProblemDetails>(404, MediaTypeNames.Application.ProblemJson).ProducesValidationProblem();
        management.MapPost("/members/{id:guid}/role", (Guid id, WorkspaceMemberRoleRequest request, HttpContext http,
            IAccessGrantStore store, LiveChangeNotifier changes) =>
        {
            if (!Enum.TryParse(request.Role, out WorkspaceRole role) || !Enum.IsDefined(role) || role.ToString() != request.Role)
                return Task.FromResult<IResult>(Results.ValidationProblem(new Dictionary<string, string[]> { ["role"] = ["Provide a fixed workspace role."] }));
            return ChangeAsync(new(request.OperationId, ActorIssuer(http), ActorSubject(http), id, request.ExpectedRevision,
                AccessChangeKind.Role, Role: role), store, changes, http.RequestAborted);
        }).RequireAuthorization(WorkspacePolicies.Administer).Produces<WorkspaceAccessChangeResponse>().Produces<WorkspaceAccessProblemDetails>(409, MediaTypeNames.Application.ProblemJson).Produces<WorkspaceAccessProblemDetails>(403, MediaTypeNames.Application.ProblemJson).Produces<WorkspaceAccessProblemDetails>(404, MediaTypeNames.Application.ProblemJson).ProducesValidationProblem();
        management.MapPost("/members/{id:guid}/promote-owner", (Guid id, WorkspaceOwnerPromotionRequest request,
            HttpContext http, IAccessGrantStore store, LiveChangeNotifier changes) => ChangeAsync(
                new(request.OperationId, ActorIssuer(http), ActorSubject(http), id, request.ExpectedRevision,
                    AccessChangeKind.PromoteOwner, Confirmed: request.Confirmed), store, changes, http.RequestAborted))
            .RequireAuthorization(WorkspacePolicies.ManageOwners).Produces<WorkspaceAccessChangeResponse>().Produces<WorkspaceAccessProblemDetails>(409, MediaTypeNames.Application.ProblemJson).Produces<WorkspaceAccessProblemDetails>(403, MediaTypeNames.Application.ProblemJson).Produces<WorkspaceAccessProblemDetails>(404, MediaTypeNames.Application.ProblemJson).ProducesValidationProblem();
        management.MapPost("/members/{id:guid}/remove", (Guid id, WorkspaceMemberChangeRequest request,
            HttpContext http, IAccessGrantStore store, LiveChangeNotifier changes) => ChangeAsync(
                new(request.OperationId, ActorIssuer(http), ActorSubject(http), id, request.ExpectedRevision,
                    AccessChangeKind.Remove), store, changes, http.RequestAborted))
            .RequireAuthorization(WorkspacePolicies.Administer).Produces<WorkspaceAccessChangeResponse>().Produces<WorkspaceAccessProblemDetails>(409, MediaTypeNames.Application.ProblemJson).Produces<WorkspaceAccessProblemDetails>(403, MediaTypeNames.Application.ProblemJson).Produces<WorkspaceAccessProblemDetails>(404, MediaTypeNames.Application.ProblemJson).ProducesValidationProblem();
        management.MapPost("/membership/leave", (WorkspaceMemberChangeRequest request,
            HttpContext http, IAccessGrantStore store, LiveChangeNotifier changes) => ChangeAsync(
                new(request.OperationId, ActorIssuer(http), ActorSubject(http), Guid.Empty, request.ExpectedRevision,
                    AccessChangeKind.Leave), store, changes, http.RequestAborted))
            .RequireAuthorization(WorkspacePolicies.Member).Produces<WorkspaceAccessChangeResponse>().Produces<WorkspaceAccessProblemDetails>(409, MediaTypeNames.Application.ProblemJson).Produces<WorkspaceAccessProblemDetails>(403, MediaTypeNames.Application.ProblemJson).Produces<WorkspaceAccessProblemDetails>(404, MediaTypeNames.Application.ProblemJson).ProducesValidationProblem();
        return management;
    }

    private static string ActorIssuer(HttpContext http) => http.User.FindFirstValue("iss")!;
    private static string ActorSubject(HttpContext http) =>
        (http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? http.User.FindFirstValue("sub"))!;

    private static async Task<IResult> ChangeAsync(AccessChange command, IAccessGrantStore store, LiveChangeNotifier changes,
        CancellationToken cancellationToken)
    {
        if (command.OperationId == Guid.Empty || command.ExpectedRevision < 0)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["request"] = ["Provide an operation ID and current revision."] });
        AccessChangeResult result = await store.ChangeAsync(command, cancellationToken);
        WorkspaceMemberResponse? member = result.Membership is null ? null : WorkspaceMemberResponse.From(result.Membership);
        WorkspaceViewerPolicyResponse? policy = result.ViewerPolicy is null ? null : WorkspaceViewerPolicyResponse.From(result.ViewerPolicy);
        if (result.Status == "applied")
        {
            if (!result.WasReplayed()) changes.RetentionChanged();
            return Results.Ok(new WorkspaceAccessChangeResponse(result.OperationId, result.Status, member, policy, null));
        }

        (int status, string code) = result.Status switch
        {
            "denied" => (403, "permission-denied"),
            "notFound" => (404, "membership-not-found"),
            "lastOwner" => (409, "last-owner"),
            _ => (409, "membership-conflict"),
        };
        return Results.Json(new WorkspaceAccessProblemDetails
        {
            Status = status, Title = "Workspace access could not be changed", ErrorCode = code,
            Membership = member, ViewerPolicy = policy,
        }, statusCode: status, contentType: MediaTypeNames.Application.ProblemJson);
    }
}
