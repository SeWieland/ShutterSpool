using Microsoft.EntityFrameworkCore;
using ShutterSpool.Infrastructure.Composition;
using WorkspaceFixture = ShutterSpool.IntegrationTests.WorkspaceTenancyPostgresTests.WorkspaceFixture;

namespace ShutterSpool.IntegrationTests;

public sealed class OperationsInventoryTests
{
    [Fact]
    public async Task Inventory_withholds_stale_usage_and_isolates_a_misdirected_tenant_connection()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using var fixture = await WorkspaceFixture.CreateAsync(workspaceCount: 2);
        await fixture.ProvisionAsync();
        await using var tenant = fixture.MigrationDatabase(1);
        var storage = await tenant.SpoolQuotaObservations.SingleAsync(token);
        storage.IsKnown = true;
        storage.ObservedAt = DateTimeOffset.UtcNow;
        storage.ActiveBytes = 1200;
        storage.TrashBytes = 300;
        await tenant.SaveChangesAsync(token);

        fixture.Configuration[WorkspaceFixture.ConnectionKey(0)] = fixture.Connection(1);
        var inventory = await OperationsInventory.ReadAsync(fixture.Configuration, token);
        Assert.Null(inventory.Single(row => row.Name == WorkspaceFixture.WorkspaceName(0)).Metrics);
        var metrics = Assert.IsType<OperationsMetrics>(inventory.Single(row => row.Name == WorkspaceFixture.WorkspaceName(1)).Metrics);
        Assert.Equal(1500L, metrics.UsedBytes);
        Assert.Equal(1000000L, metrics.QuotaBytes);
        Assert.Equal(0L, metrics.Accepted);

        storage.ObservedAt = DateTimeOffset.UtcNow.AddMinutes(-10);
        await tenant.SaveChangesAsync(token);
        fixture.Configuration[WorkspaceFixture.ConnectionKey(0)] = "invalid connection";
        inventory = await OperationsInventory.ReadAsync(fixture.Configuration, token);
        Assert.Null(inventory.Single(row => row.Name == WorkspaceFixture.WorkspaceName(0)).Metrics);
        metrics = Assert.IsType<OperationsMetrics>(inventory.Single(row => row.Name == WorkspaceFixture.WorkspaceName(1)).Metrics);
        Assert.Null(metrics.UsedBytes);
        Assert.NotNull(metrics.ObservedAt);
    }
}
