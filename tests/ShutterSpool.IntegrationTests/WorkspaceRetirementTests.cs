using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ShutterSpool.Application.Security;
using ShutterSpool.Domain.Delivery;
using ShutterSpool.Infrastructure.Composition;
using ShutterSpool.Infrastructure.Persistence;
using ShutterSpool.Infrastructure.Workspaces;
using System.Security.Cryptography;

namespace ShutterSpool.IntegrationTests;

public sealed partial class WorkspaceTenancyPostgresTests
{
    [Fact]
    public async Task Retirement_checks_exact_targets_and_media_commitments_before_deregistering_one_workspace()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using var fixture = await WorkspaceFixture.CreateAsync(3);
        await WorkspaceOperator.RunAsync(["--workspace-control-init"], fixture.Configuration, token);
        await fixture.ProvisionWorkspaceAsync(0);
        await fixture.ProvisionWorkspaceAsync(1);
        var workspaces = await fixture.RegistryAsync();
        var target = workspaces[0];
        var neighbor = workspaces[1];
        string[] command = ["--workspace-retire", target.Name, target.Id.ToString(), target.StorageIdentity,
            new NpgsqlConnectionStringBuilder(fixture.Connection(0)).Database!, target.StorageRoot];
        Task Retire(string[] args) => WorkspaceOperator.RunAsync(args, fixture.Configuration, token);

        await using var control = fixture.ControlMigrationDatabase();
        foreach (var workspace in workspaces)
            control.IngressRoutes.Add(new IngressRouteRecord { Handle = workspace.Name, WorkspaceId = workspace.Id, SourceId = Guid.NewGuid() });
        await control.SaveChangesAsync(token);
        foreach (int i in new[] { 2, 3, 4, 5 })
        {
            string[] stale = (string[])command.Clone();
            stale[i] = i == 2 ? neighbor.Id.ToString() : "stale";
            await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() => Retire(stale));
        }
        using (var writers = new WorkspaceWriterLease())
        {
            writers.Acquire(neighbor);
            await Assert.ThrowsAsync<IOException>(() => Retire(command));
        }
        await using var tenant = fixture.MigrationDatabase(0);
        var hold = new PreservationHoldEntity
        {
            Id = Guid.NewGuid(), Authority = "synthetic", Reason = "preserve", CreatedAt = DateTimeOffset.UtcNow, ReviewAt = DateTimeOffset.UtcNow,
        };
        tenant.PreservationHolds.Add(hold);
        await tenant.SaveChangesAsync(token);
        await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() => Retire(command));
        Assert.Equal(2, await control.IngressRoutes.CountAsync(token));
        hold.ResolvedAt = DateTimeOffset.UtcNow;
        await tenant.SaveChangesAsync(token);
        var delivery = await AddUncertainDeliveryAsync(tenant, token);
        await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() => Retire(command));
        Assert.Equal(2, await control.IngressRoutes.CountAsync(token));
        delivery.State = DeliveryState.Delivered;
        delivery.ConfirmedAt = DateTimeOffset.UtcNow;
        delivery.ConfirmationEvidence = nameof(DeliveryConfirmationEvidenceLevel.ReadBackHash);
        await tenant.SaveChangesAsync(token);
        string[] check = ["--workspace-retire-check", .. command[1..]];
        await Retire(check);
        Assert.Equal(2, await control.IngressRoutes.CountAsync(token));
        await Retire(command);
        await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() => Retire(check));
        await Retire(command); // Lost response after the registration and routes were removed.
        Assert.Equal(neighbor, Assert.Single(await fixture.RegistryAsync()));
        Assert.Equal(neighbor.Id, await control.IngressRoutes.Select(route => route.WorkspaceId).SingleAsync(token));
        Assert.Equal(target.Id, await tenant.WorkspaceIdentities.Select(item => item.Id).SingleAsync(token));
        Assert.True(File.Exists(Path.Combine(target.StorageRoot, WorkspaceRuntime.Marker)));

        foreach (string key in new[] { "Runtime", "Migration" })
            fixture.Configuration[$"ConnectionStrings:Workspaces:{target.Name}:{key}"] = fixture.Configuration[$"ConnectionStrings:Workspaces:studio2:{key}"];
        fixture.Configuration[$"ShutterSpool:Workspaces:Definitions:{target.Name}:StorageRoot"] = fixture.Database(2).SpoolRoot;
        await fixture.ProvisionWorkspaceAsync(0);
        var replacement = (await fixture.RegistryAsync()).Single(item => item.Name == target.Name);
        Assert.NotEqual(target.Id, replacement.Id);
        Assert.NotEqual(target.StorageIdentity, replacement.StorageIdentity);
        await Assert.ThrowsAsync<WorkspaceOperator.RefusedException>(() => Retire(command));
        Assert.Contains(replacement, await fixture.RegistryAsync());
    }

    private static async Task<DeliveryEntity> AddUncertainDeliveryAsync(ShutterSpoolDbContext tenant, CancellationToken token)
    {
        Guid source = Guid.NewGuid(), asset = Guid.NewGuid(), capture = Guid.NewGuid(), destination = Guid.NewGuid(), decision = Guid.NewGuid();
        tenant.Sources.Add(new() { Id = source, Name = "Synthetic camera" });
        tenant.Assets.Add(new() { Id = asset, SourceId = source, OriginalName = "synthetic.jpg",
            SpoolKey = "spool/synthetic", Sha256 = new string('a', 64), State = "Spooled", RecoveryCorrelation = Guid.NewGuid() });
        tenant.Captures.Add(new() { Id = capture, SourceId = source, NormalizedStem = "synthetic" });
        tenant.RoutingDecisions.Add(new() { Id = decision, DestinationId = destination, AssetId = asset, CaptureId = capture,
            Kind = RoutingDecisionKindValue.Matched, IsCurrent = true, Explanation = "Synthetic delivery" });
        var delivery = new DeliveryEntity { Id = Guid.NewGuid(), DecisionId = decision, AssetId = asset, DestinationId = destination,
            TargetPath = "synthetic.jpg", State = DeliveryState.Ambiguous };
        tenant.Deliveries.Add(delivery);
        await tenant.SaveChangesAsync(token);
        return delivery;
    }

    [Fact]
    public async Task Workspace_key_is_used_for_provisioning_and_runtime_with_deployment_key_fallback()
    {
        await using var fixture = await WorkspaceFixture.CreateAsync();
        fixture.Configuration["ShutterSpool:Workspaces:Definitions:studio1:EncryptionKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        await fixture.ProvisionAsync();
        await using var provider = fixture.Services();
        await provider.InitializeShutterSpoolAsync(fixture.Configuration, TestContext.Current.CancellationToken);
        var workspaces = await fixture.RegistryAsync();
        await using var first = WorkspaceFixture.Scope(provider, workspaces[0]);
        await using var second = WorkspaceFixture.Scope(provider, workspaces[1]);
        var protector = first.ServiceProvider.GetRequiredService<ICredentialProtector>();
        var replacement = second.ServiceProvider.GetRequiredService<ICredentialProtector>();
        string protectedValue = replacement.Protect("synthetic-value");
        Assert.Equal("synthetic-value", replacement.Unprotect(protectedValue));
        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect(protectedValue));
    }
}
