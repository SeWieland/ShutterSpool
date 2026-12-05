using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using ShutterSpool.Application.Workspaces;
using ShutterSpool.Domain.Security;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShutterSpool.Infrastructure.Persistence;

// Only operation identity and revision information cross the deployment's restricted socket.
internal class RecoveryCheckpoint(IConfiguration configuration, WorkspaceContext workspace)
{
    private const string Section = "ShutterSpool:RecoveryCheckpoint:";
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    internal virtual bool Enabled => configuration.GetValue<bool>(Section + "Enabled");

    internal static async Task<bool> IsCurrentAdministratorAsync(ShutterSpoolDbContext database, Guid actorId, long revision,
        CancellationToken token)
    {
        await database.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock_shared(hashtextextended('shutterspool-workspace-access', 0))", token);
        return await database.AuthorizationGrants.AnyAsync(x => x.Id == actorId && x.IsActive && x.Revision == revision &&
            (x.Role == WorkspaceRole.Owner || x.Role == WorkspaceRole.Administrator), token);
    }

    internal virtual Task<long> ReserveAsync(Guid operationId, string kind, long expectedRevision, CancellationToken token) =>
        ExchangeAsync(operationId, kind, expectedRevision, null, token);

    internal virtual Task CompleteAsync(Guid operationId, string kind, long expectedRevision, bool applied, CancellationToken token) =>
        ExchangeAsync(operationId, kind, expectedRevision, applied ? "applied" : "notApplied", token);

    private async Task<long> ExchangeAsync(Guid operationId, string kind, long expectedRevision, string? outcome, CancellationToken token)
    {
        try { return await ExchangeCoreAsync(operationId, kind, expectedRevision, outcome, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is SocketException or IOException or OperationCanceledException or JsonException or InvalidOperationException)
        {
            throw new RecoveryCheckpointUnavailableException();
        }
    }

    private async Task<long> ExchangeCoreAsync(Guid operationId, string kind, long expectedRevision, string? outcome, CancellationToken token)
    {
        string? path = configuration[Section + "UnixSocketPath"];
        if (!Enabled || string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path) ||
            !Guid.TryParse(configuration[Section + "InstallationId"], out Guid installationId) || installationId == Guid.Empty)
            throw new InvalidOperationException("The recovery checkpoint is unavailable.");
        var target = workspace.Required;
        var message = new { action = outcome is null ? "reserve" : "complete", installationId, workspaceId = target.Id,
            storageId = Guid.Parse(target.StorageIdentity), operationId, kind, expectedRevision, outcome };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), timeout.Token);
        using var stream = new NetworkStream(socket);
        await stream.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message, Wire) + "\n"), timeout.Token);
        byte[] response = new byte[256];
        int length = 0;
        while (length < response.Length)
        {
            int read = await stream.ReadAsync(response.AsMemory(length), timeout.Token);
            if (read == 0) break;
            length += read;
            if (response[length - 1] != '\n') continue;
            using var reply = JsonDocument.Parse(response.AsMemory(0, length));
            if (reply.RootElement.TryGetProperty("revision", out var revision) && revision.TryGetInt64(out long next)
                && next == checked(expectedRevision + 1)) return next;
            break;
        }
        throw new InvalidOperationException("The recovery checkpoint did not acknowledge the operation.");
    }
}
