using Microsoft.EntityFrameworkCore;
using ShutterSpool.Application.Retention;
using ShutterSpool.Infrastructure.Persistence;
using ShutterSpool.Infrastructure.Spool;

namespace ShutterSpool.IntegrationTests;

public sealed class SpoolQuotaAdmissionPostgresTests
{
    [Fact]
    public async Task Reservation_can_fill_quota_but_must_leave_filesystem_headroom()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using var fixture = await ArchitectureTestDatabase.CreateAsync();
        await using var context = new ShutterSpoolDbContext(fixture.Options);
        await context.Database.MigrateAsync(token);
        var inventory = new SpoolQuotaInventory(DateTimeOffset.UtcNow, true, [], 200, 120, 20, StorageMarker: new('a', 32));
        var quota = new EfSpoolQuotaStore(context, new FixedAccounting(inventory), TimeProvider.System);
        SpoolQuotaSnapshot initial = await quota.GetSnapshotAsync(token);
        Assert.NotNull(await quota.UpdateSettingsAsync(initial.Settings.Revision,
            new(initial.Settings.Revision, true, 100, 80, 50), token));

        Assert.True(await quota.TryReserveAsync(new(Guid.NewGuid(), null, 1, 0, [], 1), token));
        var request = new SpoolQuotaReservation(Guid.NewGuid(), null, 99, 0, [], 99);
        Assert.False(await quota.TryReserveAsync(request, token));
        Assert.True(await quota.TryReserveAsync(request with { FilesystemReservedBytes = 98 }, token));
        Assert.Equal("quota_capacity", (await quota.GetSnapshotAsync(token)).AdmissionBlockedReason);

        Assert.True(await quota.UpdateReservationAsync(request.OperationId, null, [], 99, 0, 99, token));
        Assert.Equal("filesystem_reserve", (await quota.GetSnapshotAsync(token)).AdmissionBlockedReason);
    }

    [Fact]
    public async Task Camera_growth_consumes_only_remaining_live_headroom_and_preserves_another_grant()
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await ArchitectureTestDatabase.CreateAsync();
        await using var db = new ShutterSpoolDbContext(fixture.Options);
        await db.Database.MigrateAsync(token);
        var accounting = new FixedAccounting(new(DateTimeOffset.UtcNow, true, [], 2000, 1000, 100, StorageMarker: new('b', 32)));
        var quota = new EfSpoolQuotaStore(db, accounting, TimeProvider.System);
        var initial = await quota.GetSnapshotAsync(token);
        Assert.NotNull(await quota.UpdateSettingsAsync(initial.Settings.Revision, new(0, true, 1000, 900, 750), token));
        var a = new SpoolQuotaReservation(Guid.NewGuid(), Guid.NewGuid(), 10, 0, ["spool/a"], 10);
        var b = new SpoolQuotaReservation(Guid.NewGuid(), Guid.NewGuid(), 20, 0, ["spool/b"], 20);
        Assert.True(await quota.TryReserveCameraAsync(a, null, token));
        Assert.True(await quota.TryReserveCameraAsync(b, null, token));
        accounting.LiveHeadroom = 35;
        Assert.Equal(25, await quota.GrowCameraGrantAsync(a.OperationId, 10, 50, token));
        accounting.LiveHeadroom = 20;
        Assert.Equal(0, await quota.GrowCameraGrantAsync(a.OperationId, 25, 50, token));
        Assert.Equal(20, await quota.GetCameraGrantAsync(b.OperationId, token));
        await quota.ReleaseUnadmittedReservationAsync(b.OperationId, token);
        Assert.Equal(45, await quota.GrowCameraGrantAsync(a.OperationId, 25, 50, token));
    }

    [Fact]
    public async Task Independent_workspaces_share_device_headroom_and_refresh_stale_growth_evidence()
    {
        var token = TestContext.Current.CancellationToken;
        await using var first = await ArchitectureTestDatabase.CreateAsync();
        await using var second = await ArchitectureTestDatabase.CreateAsync();
        await using var firstDb = new ShutterSpoolDbContext(first.Options);
        await using var secondDb = new ShutterSpoolDbContext(second.Options);
        var shared = new FileSystemCommitments();
        var inventory = new SpoolQuotaInventory(DateTimeOffset.UtcNow, true, [], 1000, 161, 0, StorageMarker: new('b', 32));
        var accounting = new FixedAccounting(inventory);
        var a = await InitializeWorkspaceQuotaAsync(firstDb, first.SpoolRoot, accounting, shared, token);
        var b = await InitializeWorkspaceQuotaAsync(secondDb, second.SpoolRoot, accounting, shared, token);
        var firstGrant = new SpoolQuotaReservation(Guid.NewGuid(), Guid.NewGuid(), 64, 0, ["spool/a"], 64);
        var secondGrant = new SpoolQuotaReservation(Guid.NewGuid(), Guid.NewGuid(), 64, 0, ["spool/b"], 64);
        Assert.All(await Task.WhenAll(a.TryReserveCameraAsync(firstGrant, 1, token), b.TryReserveCameraAsync(secondGrant, 1, token)), Assert.True);
        Assert.False(await b.TryReserveCameraAsync(secondGrant with { OperationId = Guid.NewGuid() }, 1, token));
        a.GetCameraWriteProgress(firstGrant.OperationId)(60);
        b.GetCameraWriteProgress(secondGrant.OperationId)(64);
        accounting.LiveHeadroom = 160 - 60 - 64;
        await secondDb.SpoolQuotaObservations.ExecuteUpdateAsync(update => update.SetProperty(row => row.ObservedAt, DateTimeOffset.UtcNow.AddMinutes(-3)), token);
        Assert.Equal(96, await b.GrowCameraGrantAsync(secondGrant.OperationId, 64, 128, token));
        Assert.Equal(0, await a.GrowCameraGrantAsync(firstGrant.OperationId, 60, 128, token));
        var current = await a.GetSettingsAsync(token);
        Assert.NotNull(await a.UpdateSettingsAsync(current.Revision, current with { CameraUploads = new(40, 1) }, token));
        await a.ReleaseUnadmittedReservationAsync(firstGrant.OperationId, token);
        await b.ReleaseUnadmittedReservationAsync(secondGrant.OperationId, token);
        Assert.False(await a.TryReserveCameraAsync(firstGrant with { ReservedBytes = 5, FilesystemReservedBytes = 5 }, current.Revision, token));
        Assert.True(await a.TryReserveCameraAsync(firstGrant with { ReservedBytes = 5, FilesystemReservedBytes = 5 }, current.Revision + 1, token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Confirmed_rollback_restores_only_the_failed_filesystem_grant(bool growth)
    {
        var token = TestContext.Current.CancellationToken;
        await using var first = await ArchitectureTestDatabase.CreateAsync();
        await using var second = await ArchitectureTestDatabase.CreateAsync();
        await using var firstDb = new ShutterSpoolDbContext(first.Options);
        await using var secondDb = new ShutterSpoolDbContext(second.Options);
        var shared = new FileSystemCommitments();
        var accounting = new FixedAccounting(new(DateTimeOffset.UtcNow, true, [], 1000, 97, 0, StorageMarker: new('b', 32)));
        var a = await InitializeWorkspaceQuotaAsync(firstDb, first.SpoolRoot, accounting, shared, token);
        var b = await InitializeWorkspaceQuotaAsync(secondDb, second.SpoolRoot, accounting, shared, token);
        await firstDb.Database.ExecuteSqlRawAsync("""
            ALTER TABLE spool_quota_reservations ADD CONSTRAINT test_reject_large_grant CHECK ("ReservedBytes" <= 64)
            """, token);
        var initial = new SpoolQuotaReservation(Guid.NewGuid(), Guid.NewGuid(), 64, 0, ["spool/a"], 64);
        var sibling = initial with { OperationId = Guid.NewGuid(), SpoolKeys = ["spool/b"] };
        if (growth)
        {
            Assert.True(await a.TryReserveCameraAsync(initial, 1, token));
            accounting.LiveHeadroom = 64;
            await Assert.ThrowsAsync<DbUpdateException>(() => a.GrowCameraGrantAsync(initial.OperationId, 32, 96, token));
            Assert.Equal(64, await a.GetCameraGrantAsync(initial.OperationId, token));
            Assert.False(await b.TryReserveCameraAsync(sibling with { ReservedBytes = 33, FilesystemReservedBytes = 33 }, 1, token));
            Assert.True(await b.TryReserveCameraAsync(sibling with { ReservedBytes = 32, FilesystemReservedBytes = 32 }, 1, token));
        }
        else
        {
            await Assert.ThrowsAsync<DbUpdateException>(() => a.TryReserveCameraAsync(
                initial with { ReservedBytes = 96, FilesystemReservedBytes = 96 }, 1, token));
            Assert.Equal(0, await a.GetCameraGrantAsync(initial.OperationId, token));
            Assert.True(await b.TryReserveCameraAsync(sibling with { ReservedBytes = 96, FilesystemReservedBytes = 96 }, 1, token));
        }
    }

    [Fact]
    public async Task Reused_observer_scope_cannot_shrink_a_grant_committed_by_an_independent_writer()
    {
        var token = TestContext.Current.CancellationToken;
        await using var fixture = await ArchitectureTestDatabase.CreateAsync();
        await using var readerDb = new ShutterSpoolDbContext(fixture.Options);
        await using var writerDb = new ShutterSpoolDbContext(fixture.Options);
        await readerDb.Database.MigrateAsync(token);
        var shared = new FileSystemCommitments();
        var accounting = new FixedAccounting(new(DateTimeOffset.UtcNow, true, [], 1000, 161, 0, StorageMarker: new('b', 32)));
        var reader = new EfSpoolQuotaStore(readerDb, accounting, TimeProvider.System, commitments: shared);
        var writer = new EfSpoolQuotaStore(writerDb, accounting, TimeProvider.System, commitments: shared);
        Assert.NotNull(await reader.UpdateSettingsAsync(0, new(0, true, 1000, 900, 750), token));
        var active = new SpoolQuotaReservation(Guid.NewGuid(), Guid.NewGuid(), 64, 0, ["spool/a"], 64);
        Assert.True(await writer.TryReserveCameraAsync(active, 1, token));
        Assert.Equal(64, (await reader.GetSnapshotAsync(token)).ReservedBytes);
        accounting.LiveHeadroom = 96;
        Assert.Equal(128, await writer.GrowCameraGrantAsync(active.OperationId, 64, 128, token));
        var latest = await reader.GetSnapshotAsync(token);
        Assert.Equal(64, latest.ReservedBytes);
        Assert.Equal(64, latest.PartialBytes);
        var contender = new SpoolQuotaReservation(Guid.NewGuid(), Guid.NewGuid(), 33, 0, ["spool/b"], 33);
        Assert.False(await reader.TryReserveCameraAsync(contender, 1, token));
        Assert.True(await reader.TryReserveCameraAsync(contender with { ReservedBytes = 32, FilesystemReservedBytes = 32 }, 1, token));
    }

    [Fact]
    public async Task Inactive_quota_keeps_a_bounded_reservation_when_inventory_is_unknown()
    {
        await using var fixture = await ArchitectureTestDatabase.CreateAsync();
        Directory.CreateDirectory(fixture.SpoolRoot);
        var accounting = new FileSystemSpoolAccounting(fixture.SpoolRoot, Path.Combine(fixture.SpoolRoot, "previews"),
            reserveBytes: 0, reservePercent: null, TimeProvider.System);
        await using var context = new ShutterSpoolDbContext(fixture.Options);
        await context.Database.MigrateAsync(TestContext.Current.CancellationToken);
        context.Assets.Add(new AssetEntity
        {
            Id = Guid.NewGuid(), SourceId = Guid.NewGuid(), OriginalName = "legacy.raw", SpoolKey = "spool/legacy.raw",
            Size = 1, Sha256 = new string('b', 64), State = "Spooled", IngestedAt = DateTimeOffset.UtcNow,
            RecoveryCorrelation = Guid.NewGuid(),
        });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var quota = new EfSpoolQuotaStore(context, accounting, TimeProvider.System);
        SpoolQuotaSnapshot snapshot = await quota.GetSnapshotAsync(TestContext.Current.CancellationToken);

        Assert.False(snapshot.IsKnown);
        Assert.False(snapshot.Settings.IsActive);
        Guid unusedId = Guid.NewGuid();
        Assert.True(await quota.TryReserveAsync(new(unusedId, Guid.NewGuid(), 32 * 1024 * 1024, 0,
            [$"spool/2026/10/{Guid.NewGuid():N}"], 32 * 1024 * 1024), TestContext.Current.CancellationToken));

        SpoolQuotaSnapshot afterReservation = await quota.GetSnapshotAsync(TestContext.Current.CancellationToken);

        Assert.False(afterReservation.IsKnown);
        Assert.Equal(32 * 1024 * 1024, afterReservation.ReservedBytes);
        await quota.ReleaseUnadmittedReservationAsync(unusedId, TestContext.Current.CancellationToken);
        Assert.Equal(0, (await quota.GetSnapshotAsync(TestContext.Current.CancellationToken)).ReservedBytes);

        Guid admittedId = Guid.NewGuid();
        Guid admittedSourceId = Guid.NewGuid();
        Guid admittedLoginId = Guid.NewGuid();
        context.Sources.Add(new SourceEntity
        {
            Id = admittedSourceId,
            Name = $"quota-admission-{admittedSourceId:N}",
        });
        context.CameraLogins.Add(new CameraLoginEntity
        {
            Id = admittedLoginId,
            SourceId = admittedSourceId,
            Username = "synthetic",
            VirtualRoot = "/",
            CredentialGeneration = 1,
            CreatedAt = DateTimeOffset.UtcNow,
        });
        Assert.True(await quota.TryReserveAsync(new(admittedId, Guid.NewGuid(), 64, 0,
            ["spool/2026/10/admitted"], 64), TestContext.Current.CancellationToken));
        context.CameraUploadAdmissions.Add(new CameraUploadAdmissionEntity
        {
            Id = admittedId, LoginId = admittedLoginId, SourceId = admittedSourceId, Username = "synthetic",
            SessionId = "session", VirtualPath = "/admitted.raw", AdmissionTimestamp = 1,
            State = ShutterSpool.Application.Ingress.CameraTransferState.Admitted,
            MaximumUploadBytes = 64, ReceiveKey = "spool/2026/10/admitted",
        });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        await quota.ReleaseUnadmittedReservationAsync(admittedId, TestContext.Current.CancellationToken);
        Assert.Equal(64, (await quota.GetSnapshotAsync(TestContext.Current.CancellationToken)).ReservedBytes);
    }

    [Fact]
    public async Task Existing_root_marker_requires_acknowledgement_and_exact_reconciliation()
    {
        await using var fixture = await ArchitectureTestDatabase.CreateAsync();
        Directory.CreateDirectory(Path.Combine(fixture.SpoolRoot, "spool"));
        Directory.CreateDirectory(Path.Combine(fixture.SpoolRoot, "incoming"));
        Directory.CreateDirectory(Path.Combine(fixture.SpoolRoot, "quarantine"));
        var accounting = new FileSystemSpoolAccounting(fixture.SpoolRoot, Path.Combine(fixture.SpoolRoot, "previews"),
            reserveBytes: 0, reservePercent: null, TimeProvider.System);
        Guid assetId = Guid.NewGuid(), sourceId = Guid.NewGuid();
        string spoolKey = $"spool/2026/10/{assetId:N}";
        string physicalPath = Path.Combine(fixture.SpoolRoot, spoolKey.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(physicalPath)!);
        await File.WriteAllBytesAsync(physicalPath, [1, 2, 3], TestContext.Current.CancellationToken);
        string untrackedKey = $"spool/2026/10/{Guid.NewGuid():N}";
        string untrackedPath = Path.Combine(fixture.SpoolRoot, untrackedKey.Replace('/', Path.DirectorySeparatorChar));
        await File.WriteAllBytesAsync(untrackedPath, [4], TestContext.Current.CancellationToken);

        await using var context = new ShutterSpoolDbContext(fixture.Options);
        await context.Database.MigrateAsync(TestContext.Current.CancellationToken);
        context.Assets.Add(new AssetEntity
        {
            Id = assetId, SourceId = sourceId, OriginalName = "legacy.raw", SpoolKey = spoolKey,
            Size = 3, Sha256 = new string('b', 64), State = "Spooled", IngestedAt = DateTimeOffset.UtcNow,
            RecoveryCorrelation = Guid.NewGuid(),
        });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var quota = new EfSpoolQuotaStore(context, accounting, TimeProvider.System);

        Assert.False((await quota.GetSnapshotAsync(TestContext.Current.CancellationToken)).IsKnown);
        Assert.False(File.Exists(Path.Combine(fixture.SpoolRoot, ".shutterspool-root.marker")));

        SpoolQuotaSettings settings = await quota.GetSettingsAsync(TestContext.Current.CancellationToken);
        await using (var transaction = await context.Database.BeginTransactionAsync(TestContext.Current.CancellationToken))
        {
            Assert.NotNull(await quota.StageSettingsUpdateAsync(settings.Revision,
                new(settings.Revision, true, 100, 80, 50), authorizeStorageMarkerAdoption: true,
                cancellationToken: TestContext.Current.CancellationToken));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            await transaction.CommitAsync(TestContext.Current.CancellationToken);
        }

        Assert.False((await quota.GetSnapshotAsync(TestContext.Current.CancellationToken)).IsKnown);
        Assert.False(File.Exists(Path.Combine(fixture.SpoolRoot, ".shutterspool-root.marker")));
        File.Delete(untrackedPath);

        SpoolQuotaSnapshot adopted = await quota.GetSnapshotAsync(TestContext.Current.CancellationToken);

        Assert.True(adopted.IsKnown);
        Assert.Equal(3, adopted.UsedBytes);
        string marker = await File.ReadAllTextAsync(Path.Combine(fixture.SpoolRoot, ".shutterspool-root.marker"),
            TestContext.Current.CancellationToken);
        Assert.Equal(32, marker.Length);

        File.Delete(Path.Combine(fixture.SpoolRoot, ".shutterspool-root.marker"));
        Assert.False((await quota.GetSnapshotAsync(TestContext.Current.CancellationToken)).IsKnown);
    }

    [Fact]
    public async Task Reservations_serialize_at_the_cap_and_committed_asset_replaces_reservation_once()
    {
        await using var fixture = await ArchitectureTestDatabase.CreateAsync();
        Directory.CreateDirectory(Path.Combine(fixture.SpoolRoot, "spool"));
        Directory.CreateDirectory(Path.Combine(fixture.SpoolRoot, "incoming"));
        Directory.CreateDirectory(Path.Combine(fixture.SpoolRoot, "quarantine"));
        var accounting = new FileSystemSpoolAccounting(fixture.SpoolRoot, Path.Combine(fixture.SpoolRoot, "previews"),
            reserveBytes: 0, reservePercent: null, TimeProvider.System);
        await using (var setup = new ShutterSpoolDbContext(fixture.Options))
        {
            await setup.Database.MigrateAsync(TestContext.Current.CancellationToken);
            var scanner = new EfSpoolQuotaStore(setup, accounting, TimeProvider.System);
            _ = await scanner.GetSnapshotAsync(TestContext.Current.CancellationToken);
            SpoolQuotaSettings settings = await scanner.GetSettingsAsync(TestContext.Current.CancellationToken);
            Assert.NotNull(await scanner.UpdateSettingsAsync(settings.Revision,
                new(settings.Revision, true, 100, 80, 50), TestContext.Current.CancellationToken));
        }

        Guid firstId = Guid.NewGuid(), secondId = Guid.NewGuid();
        await using var firstContext = new ShutterSpoolDbContext(fixture.Options);
        await using var secondContext = new ShutterSpoolDbContext(fixture.Options);
        var firstStore = new EfSpoolQuotaStore(firstContext, accounting, TimeProvider.System);
        var secondStore = new EfSpoolQuotaStore(secondContext, accounting, TimeProvider.System);
        Task<bool> first = firstStore.TryReserveAsync(new(firstId, Guid.NewGuid(), 60, 0, [], 1), TestContext.Current.CancellationToken);
        Task<bool> second = secondStore.TryReserveAsync(new(secondId, Guid.NewGuid(), 60, 0, [], 1), TestContext.Current.CancellationToken);

        bool[] admitted = await Task.WhenAll(first, second);

        Assert.Single(admitted, value => value);
        Assert.Single(admitted, value => !value);
        Guid winner = admitted[0] ? firstId : secondId;
        await (admitted[0] ? firstStore : secondStore).ReleaseReservationAsync(winner, TestContext.Current.CancellationToken);

        Guid assetId = Guid.NewGuid(), operationId = Guid.NewGuid();
        string spoolKey = $"spool/{assetId:N}.original";
        byte[] media = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];
        await using var context = new ShutterSpoolDbContext(fixture.Options);
        var quota = new EfSpoolQuotaStore(context, accounting, TimeProvider.System);
        SpoolQuotaSnapshot before = await quota.GetSnapshotAsync(TestContext.Current.CancellationToken);
        Assert.True(await quota.TryReserveAsync(new(operationId, assetId, 60, 0, [spoolKey], 60), TestContext.Current.CancellationToken));
        string physicalPath = Path.Combine(fixture.SpoolRoot, spoolKey.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(physicalPath)!);
        await File.WriteAllBytesAsync(physicalPath, media, TestContext.Current.CancellationToken);
        string partialKey = $"incoming/{Guid.NewGuid():N}/{assetId:N}.partial";
        string partialPath = Path.Combine(fixture.SpoolRoot, partialKey.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(partialPath)!);
        await File.WriteAllBytesAsync(partialPath, media, TestContext.Current.CancellationToken);
        Assert.True(await quota.UpdateReservationAsync(operationId, assetId, [partialKey, spoolKey], 60, media.Length * 2, 60,
            TestContext.Current.CancellationToken));
        await using (var transaction = await context.Database.BeginTransactionAsync(TestContext.Current.CancellationToken))
        {
            context.Assets.Add(new AssetEntity
            {
                Id = assetId, SourceId = Guid.NewGuid(), OriginalName = "synthetic.raw", SpoolKey = spoolKey,
                Size = media.Length, Sha256 = new string('a', 64), State = "Spooled", IngestedAt = DateTimeOffset.UtcNow,
                RecoveryCorrelation = operationId,
            });
            context.Operations.Add(new IngestOperationEntity
            {
                Id = operationId, AssetId = assetId, SourceId = Guid.NewGuid(), OriginalName = "synthetic.raw",
                PartialKey = partialKey, FinalKey = spoolKey, State = "Committed", Size = media.Length,
                Sha256 = new string('a', 64),
            });
            await quota.CompleteReservationAsync(operationId, TestContext.Current.CancellationToken);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            await transaction.CommitAsync(TestContext.Current.CancellationToken);
        }

        SpoolQuotaSnapshot after = await quota.GetSnapshotAsync(TestContext.Current.CancellationToken);

        Assert.True(before.IsKnown);
        Assert.True(after.IsKnown);
        Assert.Equal(media.Length, after.ActiveBytes);
        Assert.Equal(media.Length, after.PartialBytes);
        Assert.Equal(media.Length * 2, after.UsedBytes);
        Assert.Equal(0, after.ReservedBytes);
        Assert.False(await quota.TryReserveAsync(new(Guid.NewGuid(), Guid.NewGuid(), 91, 0, [], 1), TestContext.Current.CancellationToken));
    }

    private static async Task<EfSpoolQuotaStore> InitializeWorkspaceQuotaAsync(ShutterSpoolDbContext db, string root,
        FixedAccounting accounting, FileSystemCommitments shared, CancellationToken token)
    {
        await db.Database.MigrateAsync(token);
        var bootstrap = new EfSpoolQuotaStore(db, accounting, TimeProvider.System);
        Assert.NotNull(await bootstrap.UpdateSettingsAsync(0, new(0, true, 1000, 900, 750), token));
        var context = new ShutterSpool.Application.Workspaces.WorkspaceContext();
        context.Bind(new(Guid.NewGuid(), "synthetic", "synthetic", root, 1000));
        var quota = new EfSpoolQuotaStore(db, accounting, TimeProvider.System, context, shared);
        Assert.True((await quota.GetSnapshotAsync(token)).IsKnown);
        return quota;
    }

    private sealed class FixedAccounting(SpoolQuotaInventory inventory) : ISpoolAccounting
    {
        internal long? LiveHeadroom { get; set; }
        public string GetCapacityDevice(SpoolQuotaReservationCategory category) => "synthetic-device";
        public long GetFilesystemHeadroom(SpoolQuotaReservationCategory category) => LiveHeadroom ?? Math.Max(0, (inventory.DriveAvailableBytes ?? 0) - (inventory.FilesystemReserveBytes ?? 0) - 1);
        public Task<SpoolQuotaInventory> ObserveAsync(IReadOnlySet<string> reservedSpoolKeys, string? expectedStorageMarker,
            bool allowInitializeStorageMarker, CancellationToken cancellationToken) => Task.FromResult(inventory);

        public Task<bool> EstablishStorageMarkerAsync(string marker, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
