using Microsoft.Extensions.Configuration;
using ShutterSpool.Application.Workspaces;
using ShutterSpool.Infrastructure.Composition;
using ShutterSpool.Infrastructure.Persistence;
using ShutterSpool.Infrastructure.Workspaces;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace ShutterSpool.IntegrationTests;

public sealed class RecoveryCheckpointTransportTests
{
    [Fact]
    public async Task Recovery_checkpoint_operator_checks_live_storage_generation_under_exclusive_writer_lease()
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await WorkspaceTenancyPostgresTests.WorkspaceFixture.CreateAsync(1);
        const string storageRoot = "ShutterSpool:Workspaces:Definitions:studio0:StorageRoot";
        fixture.Configuration[storageRoot] = Directory.CreateDirectory(Path.Combine(fixture.Configuration[storageRoot]!, "Übergabe")).FullName;
        await fixture.ProvisionAsync();
        fixture.Configuration["ShutterSpool:RecoveryCheckpoint:Enabled"] = "true";
        var workspace = Assert.Single(await fixture.RegistryAsync());
        var marker = Path.Combine(workspace.StorageRoot, ErasureCheckpointJournal.Marker);
        Task Reconcile() => WorkspaceOperator.RunAsync(["--workspace-reconcile-checkpoints"], fixture.Configuration, token);
        using (var writers = new WorkspaceWriterLease())
        {
            writers.Acquire(workspace);
            await Assert.ThrowsAsync<IOException>(Reconcile);
        }
        await File.WriteAllTextAsync(marker, "1", token);
        await Assert.ThrowsAsync<InvalidOperationException>(Reconcile);
        await File.WriteAllTextAsync(marker, "0", token);
        await Reconcile();
        Guid operation = Guid.NewGuid();
        string temporary = marker + "." + operation.ToString("N") + ".tmp";
        await File.WriteAllTextAsync(marker, "9", token);
        await File.WriteAllTextAsync(temporary, "1", token);
        ErasureCheckpointJournal.RequireStorageGeneration(workspace, 9);
        ErasureCheckpointJournal.WriteStorageGeneration(workspace, operation, 9);
        Assert.False(File.Exists(temporary));
        ErasureCheckpointJournal.RequireStorageGeneration(workspace, 10);
        ErasureCheckpointJournal.WriteStorageGeneration(workspace, operation, 9);
        ErasureCheckpointJournal.RequireStorageGeneration(workspace, 10);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Recovery_checkpoint_socket_binds_receipt_to_target_and_reserved_revision(bool matching)
    {
        var token = TestContext.Current.CancellationToken;
        Guid installation = Guid.NewGuid(), operation = Guid.NewGuid();
        var workspace = new WorkspaceDefinition(Guid.NewGuid(), "fixture", Guid.NewGuid().ToString("N"), "unused", 4096);
        var context = new WorkspaceContext();
        context.Bind(workspace);
        string path = Path.Combine(Path.GetTempPath(), $"ss-{Guid.NewGuid():N}.sock");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ShutterSpool:RecoveryCheckpoint:Enabled"] = "true",
            ["ShutterSpool:RecoveryCheckpoint:InstallationId"] = installation.ToString("D"),
            ["ShutterSpool:RecoveryCheckpoint:UnixSocketPath"] = path,
        }).Build();
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen(1);
        var checkpoint = new RecoveryCheckpoint(configuration, context);
        var call = checkpoint.CompleteAsync(operation, "access", 4, true, token);
        using var client = await listener.AcceptAsync(token);
        using var stream = new NetworkStream(client);
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        using var request = JsonDocument.Parse((await reader.ReadLineAsync(token))!);
        var value = request.RootElement;
        Assert.Equal(8, value.EnumerateObject().Count());
        Assert.Equal("complete", value.GetProperty("action").GetString());
        Assert.Equal(installation, value.GetProperty("installationId").GetGuid());
        Assert.Equal(workspace.Id, value.GetProperty("workspaceId").GetGuid());
        Assert.Equal(Guid.Parse(workspace.StorageIdentity), value.GetProperty("storageId").GetGuid());
        Assert.Equal(operation, value.GetProperty("operationId").GetGuid());
        Assert.Equal("access", value.GetProperty("kind").GetString());
        Assert.Equal(4, value.GetProperty("expectedRevision").GetInt64());
        Assert.Equal("applied", value.GetProperty("outcome").GetString());
        await stream.WriteAsync(Encoding.UTF8.GetBytes(matching ? "{\"revision\":5}\n" : "{\"revision\":6}\n"), token);
        if (matching) await call;
        else await Assert.ThrowsAsync<RecoveryCheckpointUnavailableException>(() => call);
    }
}
