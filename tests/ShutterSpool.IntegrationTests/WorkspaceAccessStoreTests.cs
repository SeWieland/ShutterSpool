using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ShutterSpool.Application.Security;
using ShutterSpool.Domain.Security;
using ShutterSpool.Infrastructure.Persistence;

namespace ShutterSpool.IntegrationTests;

public sealed partial class ConfigurationApiTests
{
    [Fact]
    public async Task Roster_profile_updates_are_bounded_to_the_current_active_membership_without_permission_or_audit_changes()
    {
        await using var fixture = await ConfigurationApiFixture.CreateAsync();
        CancellationToken token = TestContext.Current.CancellationToken;
        await using var database = new ShutterSpoolDbContext(fixture.Database.Options);
        var store = new EfAccessGrantStore(database);
        WorkspaceMembership before = (await store.GetAsync("https://issuer.test", "operator", token))!;
        WorkspaceViewerPolicy policy = await store.GetViewerPolicyAsync(token);
        database.AuthorizationGrants.AddRange(
            new AuthorizationGrant { Issuer = "https://other.test", Subject = "operator", Role = WorkspaceRole.Viewer, IsActive = true },
            new AuthorizationGrant { Issuer = before.Issuer, Subject = "inactive", Role = WorkspaceRole.Curator, IsActive = false });
        await database.SaveChangesAsync(token);
        int audits = await database.Set<WorkspaceAccessOperationEntity>().CountAsync(token);

        string name = new('n', 256);
        await store.UpdateRosterProfileAsync(before.Id, before.Revision, name, "studio@example.test", token);
        Assert.Equal(before with { DisplayName = name }, await store.GetAsync(before.Issuer, before.Subject, token));
        WorkspaceRosterEntry current = Assert.Single(await store.ListRosterAsync(token), item => item.Membership.Id == before.Id);
        Assert.Equal(name, current.Membership.DisplayName);
        Assert.Equal("studio@example.test", current.VerifiedEmail);
        await Assert.ThrowsAsync<ArgumentException>(() => store.UpdateRosterProfileAsync(before.Id, before.Revision, new('n', 257), null, token));
        await Assert.ThrowsAsync<ArgumentException>(() => store.UpdateRosterProfileAsync(before.Id, before.Revision, name, new('e', 255), token));
        Assert.Equal(name, (await store.GetAsync(before.Issuer, before.Subject, token))!.DisplayName);

        Guid inactiveId = (await store.GetAsync(before.Issuer, "inactive", token))!.Id;
        await store.UpdateRosterProfileAsync(inactiveId, 0, "ignored", "ignored@example.test", token);
        await store.UpdateRosterProfileAsync(Guid.NewGuid(), 0, "ignored", "ignored@example.test", token);
        Assert.Null((await store.GetAsync("https://other.test", before.Subject, token))!.DisplayName);
        Assert.Equal(name, (await store.GetAsync(before.Issuer, before.Subject, token))!.DisplayName);
        WorkspaceMembership inactive = (await store.GetAsync(before.Issuer, "inactive", token))!;
        Assert.Null(inactive.DisplayName);
        Assert.False(inactive.IsActive);
        Assert.Equal(WorkspaceRole.Curator, inactive.Role);
        Assert.Equal(0, inactive.Revision);
        await store.UpdateRosterProfileAsync(before.Id, before.Revision, null, null, token);
        Assert.Equal(before, await store.GetAsync(before.Issuer, before.Subject, token));
        Assert.Equal(policy, await store.GetViewerPolicyAsync(token));
        Assert.Equal(audits, await database.Set<WorkspaceAccessOperationEntity>().CountAsync(token));
    }

    [Fact]
    public async Task Roster_email_is_cleared_even_if_a_profile_write_follows_the_removal_read()
    {
        await using var fixture = await ConfigurationApiFixture.CreateAsync();
        CancellationToken token = TestContext.Current.CancellationToken;
        await using var profileDatabase = new ShutterSpoolDbContext(fixture.Database.Options);
        var target = new AuthorizationGrant { Issuer = "https://issuer.test", Subject = "viewer", Role = WorkspaceRole.Viewer, IsActive = true };
        profileDatabase.AuthorizationGrants.Add(target);
        await profileDatabase.SaveChangesAsync(token);

        const string email = "concurrent@example.test";
        var profile = new EfAccessGrantStore(profileDatabase);
        var options = new DbContextOptionsBuilder<ShutterSpoolDbContext>(fixture.Database.Options)
            .AddInterceptors(new SaveAfterProfileUpdate(async ct =>
            {
                await profile.UpdateRosterProfileAsync(target.Id, target.Revision, null, email, ct);
                Assert.Equal(email, (await profileDatabase.AuthorizationGrants.AsNoTracking().SingleAsync(item => item.Id == target.Id, ct)).VerifiedEmail);
            })).Options;
        await using var removalDatabase = new ShutterSpoolDbContext(options);
        AccessChangeResult removed = await new EfAccessGrantStore(removalDatabase).ChangeAsync(
            new(Guid.NewGuid(), target.Issuer, "operator", target.Id, target.Revision, AccessChangeKind.Remove), token);

        Assert.Equal("applied", removed.Status);
        AuthorizationGrant retained = await profileDatabase.AuthorizationGrants.AsNoTracking().SingleAsync(item => item.Id == target.Id, token);
        Assert.False(retained.IsActive);
        Assert.Null(retained.VerifiedEmail);
    }

    private sealed class SaveAfterProfileUpdate(Func<CancellationToken, Task> update) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            await update(cancellationToken);
            return result;
        }
    }
}
