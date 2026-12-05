using Microsoft.EntityFrameworkCore;
using ShutterSpool.Application.Security;
using ShutterSpool.Application.Sources;
using ShutterSpool.Application.Workspaces;
using ShutterSpool.Domain.Security;
using ShutterSpool.Infrastructure.Workspaces;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShutterSpool.Infrastructure.Persistence;

internal sealed partial class EfSourceConfigurationStore
{
    internal const string CredentialKind = "source-credential";

    private sealed record SourceChange(string Action, Guid Id, long ExpectedRevision, SourceSettings? Settings = null,
        string? Username = null, byte[]? Verifier = null, bool? Enabled = null, SourceProvisioning? Provisioning = null);
    private sealed record AuthorizedSourceChange(Guid ActorId, long ActorRevision, SourceChange Change,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? NewRoute = null);

    private async Task CommitSourceAsync(SourceChange? change, CancellationToken token, string? registerUsername = null)
    {
        if (checkpoint?.Enabled == true && change is not null)
        {
            await CommitProtectedSourceAsync(change, registerUsername, token);
            return;
        }
        if (registry is not null && registerUsername is not null)
            await registry.RegisterIngressAsync(WorkspaceIngressHandle.Username(registerUsername), change!.Id, token);
        await database.SaveChangesAsync(token);
        if (database.Database.CurrentTransaction is { } transaction) await transaction.CommitAsync(token);
    }

    private async Task CommitProtectedSourceAsync(SourceChange change, string? registerUsername, CancellationToken token)
    {
        var actor = access?.Membership;
        if (actor is null || !await RecoveryCheckpoint.IsCurrentAdministratorAsync(database, actor.Id, actor.Revision, token))
            throw new InvalidOperationException("The credential change requires current workspace administration authority.");
        try
        {
            var request = new AuthorizedSourceChange(actor.Id, actor.Revision, change);
            Guid operationId = CredentialOperationId(JsonSerializer.Serialize(request));
            // Check tenant uniqueness while all changes are still invisible and the transaction can roll back.
            await database.SaveChangesAsync(token);
            await using var control = registerUsername is null ? null : await controlFactory!.CreateDbContextAsync(token);
            await using var reservation = control is null ? null : await control.Database.BeginTransactionAsync(token);
            if (control is not null)
            {
                string? newRoute = await StageCredentialRouteAsync(control, registerUsername!, change.Id, operationId, token);
                request = request with { NewRoute = newRoute };
            }
            await revisions!.CommitAsync(operationId, CredentialKind, JsonSerializer.Serialize(request), token,
                reservation is null ? null : reservation.CommitAsync);
        }
        catch
        {
            database.ChangeTracker.Clear();
            throw;
        }
    }

    private async Task<string?> StageCredentialRouteAsync(WorkspaceControlDbContext control, string username, Guid sourceId,
        Guid operationId, CancellationToken token)
    {
        string handle = WorkspaceIngressHandle.Username(username);
        bool inserted = await EfWorkspaceRegistry.StageIngressAsync(control, workspace!.Required.Id, handle, sourceId, token);
        string? recorded = await database.Set<RecoveryAccessIntent>().Where(i => i.Id == operationId && !i.Confirmed)
            .Select(i => i.Request).SingleOrDefaultAsync(token);
        if (recorded is not null) return JsonSerializer.Deserialize<AuthorizedSourceChange>(recorded)!.NewRoute;
        return inserted ? handle : null;
    }

    private static Guid CredentialOperationId(string payload) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes(payload)).AsSpan(0, 16));

    internal async Task<bool> ResumeCredentialAsync(Guid operationId, string payload, CancellationToken token,
        WorkspaceControlDbContext? control = null)
    {
        var request = JsonSerializer.Deserialize<AuthorizedSourceChange>(payload)!;
        if (CredentialOperationId(JsonSerializer.Serialize(request with { NewRoute = null })) != operationId)
            throw new InvalidOperationException("Credential intent identity mismatch.");
        if (await ApplyPreparedCredentialAsync(request, token)) return true;
        if (request.NewRoute is { } handle)
        {
            if (control is null) throw new InvalidOperationException("A prepared ingress claim requires sealed control reconciliation.");
            if (!await database.Set<RecoveryAccessIntent>().AnyAsync(i => i.Id == operationId && i.Applied == null && !i.Confirmed
                && database.Set<WorkspaceRecoveryStateEntity>().Any(s => s.Id == 1 && s.AccessRevision == i.ExpectedRevision), token))
                throw new InvalidOperationException("The prepared credential outcome is ambiguous.");
            // Only a new handle from this exact aborted change can be released under the whole-instance lease.
            await control.IngressRoutes.Where(x => x.Handle == handle && x.WorkspaceId == workspace!.Required.Id && x.SourceId == request.Change.Id)
                .ExecuteDeleteAsync(token);
        }
        return false;
    }

    private async Task<bool> ApplyPreparedCredentialAsync(AuthorizedSourceChange request, CancellationToken token)
    {
        var actor = await database.AuthorizationGrants.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.ActorId, token);
        if (actor is null || !actor.IsActive || actor.Revision != request.ActorRevision || !WorkspaceAccessPolicy.CanAdminister(actor.Role))
            return false;
        access!.Membership = new(actor.Id, actor.Issuer, actor.Subject, actor.Role, actor.Revision, actor.IsActive);
        SourceChange change = request.Change;
        try
        {
            if (change.Action == "create")
            {
                if (await database.Sources.AnyAsync(x => x.Id == change.Id, token) ||
                    !await database.Collections.AnyAsync(x => x.Id == change.Provisioning!.Settings.CollectionId, token)) return false;
                await CreateAsync(change.Provisioning!, token);
                return true;
            }
            return change.Action switch
            {
                "profile" => (await UpdateConfigurationAsync(change.Id, change.ExpectedRevision, change.Settings!, token)).Applied,
                "replace" => (await ReplaceCredentialAsync(change.Id, change.ExpectedRevision, change.Username!, change.Verifier!, token)).Applied,
                "enable" => (await SetIngressEnabledAsync(change.Id, change.ExpectedRevision, change.Enabled!.Value, token)).Applied,
                "remove" => (await RemoveAsync(change.Id, change.ExpectedRevision, token)).Applied,
                _ => throw new InvalidOperationException("Unknown credential intent."),
            };
        }
        catch (Exception ex) when (ex is SourceUsernameConflictException or ConfigurationConflictException)
        {
            // The unique constraint rejected this transaction. No credential was committed.
            database.ChangeTracker.Clear();
            return false;
        }
        finally
        {
            access.Membership = null;
        }
    }
}
