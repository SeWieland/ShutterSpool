using Microsoft.EntityFrameworkCore;
using ShutterSpool.Domain.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using ShutterSpool.Application.Workspaces;
using Microsoft.IdentityModel.Tokens;
using ShutterSpool.Application.Security;
using ShutterSpool.Infrastructure.Persistence;
using ShutterSpool.Server.Api.Workspaces;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using WorkspaceFixture = ShutterSpool.IntegrationTests.WorkspaceTenancyPostgresTests.WorkspaceFixture;

namespace ShutterSpool.IntegrationTests;

public sealed partial class WorkspaceTenancyHttpTests
{
    [Fact]
    public async Task Workspace_invitation_HTTP_discloses_only_exact_recipient_offer_then_joins_one_workspace_with_fresh_verified_access_token()
    {
        await using var fixture = await TenantHttpFixture.CreateAsync();
        var workspace = fixture.Workspaces[0];
        WorkspaceInvitation offer;
        await using (var scope = WorkspaceFixture.Scope(fixture.Server.Services, workspace))
        {
            var database = scope.ServiceProvider.GetRequiredService<ShutterSpoolDbContext>();
            var store = new EfAccessGrantStore(database);
            WorkspaceMembership owner = Assert.Single(await store.ListRosterAsync(Token)).Membership;
            offer = (await store.ChangeInvitationAsync(new WorkspaceInvitationCreate(Guid.NewGuid(), owner.Issuer, owner.Subject,
                new(Issuer, "invited-http", "private-contact-label")), Token)).Offer!;
        }
        using HttpClient anonymous = fixture.Server.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/workspace-offers", Token)).StatusCode);
        using HttpClient wrong = fixture.Client("wrong-http");
        Assert.Empty((await wrong.GetFromJsonAsync<WorkspaceOffersResponse>("/workspace-offers", Token))!.Items);
        var attempt = new WorkspaceInvitationChangeRequest(Guid.NewGuid(), offer.Revision);
        string join = $"/workspace-offers/{workspace.Id:D}/{offer.Id:D}/accept";
        using HttpResponseMessage wrongPrincipal = await wrong.PostAsJsonAsync(join, attempt with { OperationId = Guid.NewGuid() }, Token);
        Assert.Equal(HttpStatusCode.NotFound, wrongPrincipal.StatusCode);
        string wrongBody = await wrongPrincipal.Content.ReadAsStringAsync(Token);
        Assert.DoesNotContain(workspace.Name, wrongBody, StringComparison.Ordinal);
        Assert.DoesNotContain("private-contact-label", wrongBody, StringComparison.Ordinal);
        using HttpClient recipientClient = fixture.Client("invited-http");
        JsonElement discovery = await recipientClient.GetFromJsonAsync<JsonElement>("/workspace-offers", Token);
        JsonElement visible = Assert.Single(discovery.GetProperty("items").EnumerateArray());
        Assert.Equal(workspace.Id, visible.GetProperty("workspaceId").GetGuid());
        Assert.Equal("Viewer", visible.GetProperty("role").GetString());
        Assert.False(discovery.GetProperty("incomplete").GetBoolean());
        Assert.False(visible.TryGetProperty("recipientLabel", out _));
        Assert.False(visible.TryGetProperty("recipientId", out _));
        Assert.False(visible.TryGetProperty("issuer", out _));
        using HttpResponseMessage beforeMembership = await SendAsync(recipientClient, HttpMethod.Get, "/management/access", workspace.Id);
        Assert.Equal(HttpStatusCode.Forbidden, beforeMembership.StatusCode);
        using HttpResponseMessage ordinaryGet = await recipientClient.GetAsync(join, Token);
        await using (var scope = WorkspaceFixture.Scope(fixture.Server.Services, workspace))
            Assert.False(await scope.ServiceProvider.GetRequiredService<IAccessGrantStore>().IsActiveAsync(Issuer, "invited-http", Token));
        using HttpResponseMessage missing = await recipientClient.PostAsJsonAsync(join, attempt with { OperationId = Guid.NewGuid() }, Token);
        Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
        Assert.Equal("email-verification-required", (await missing.Content.ReadFromJsonAsync<WorkspaceOfferProblemDetails>(Token))!.ErrorCode);
        recipientClient.DefaultRequestHeaders.Authorization = new("Bearer", InvitationBearer("invited-http", "true", ClaimValueTypes.Boolean));
        using HttpResponseMessage joined = await recipientClient.PostAsJsonAsync(join, attempt, Token);
        Assert.Equal(HttpStatusCode.OK, joined.StatusCode);
        WorkspaceOfferAcceptanceResponse result = (await joined.Content.ReadFromJsonAsync<WorkspaceOfferAcceptanceResponse>(Token))!;
        Assert.Equal("accepted", result.Offer!.Status);
        Assert.Equal("Viewer", result.Membership!.Role);
        Assert.True(result.Membership.IsActive);
        Assert.Single((await recipientClient.GetFromJsonAsync<WorkspaceListResponse>("/workspaces", Token))!.Items);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(recipientClient, HttpMethod.Get, "/management/access", workspace.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(recipientClient, HttpMethod.Get, "/management/invitations", workspace.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(recipientClient, HttpMethod.Get, "/management/access", fixture.Workspaces[1].Id)).StatusCode);
        using HttpClient ownerClient = fixture.Client(workspace.Name);
        using HttpResponseMessage removal = await SendAsync(ownerClient, HttpMethod.Post, $"/management/members/{result.Membership.Id:D}/remove", workspace.Id,
            new WorkspaceMemberChangeRequest(Guid.NewGuid(), result.Membership.Revision));
        Assert.Equal(HttpStatusCode.OK, removal.StatusCode);
        using HttpResponseMessage replay = await recipientClient.PostAsJsonAsync(join, attempt, Token);
        Assert.Equal(HttpStatusCode.Conflict, replay.StatusCode);
        Assert.Equal("membership-revoked", (await replay.Content.ReadFromJsonAsync<WorkspaceOfferProblemDetails>(Token))!.ErrorCode);
        Assert.Empty((await recipientClient.GetFromJsonAsync<WorkspaceListResponse>("/workspaces", Token))!.Items);
    }

    [Fact]
    public async Task Required_terms_follow_the_current_workspace_and_only_the_assented_version_grants_membership()
    {
        await using var fixture = await TenantHttpFixture.CreateAsync();
        var workspace = fixture.Workspaces[0];
        await using var database = fixture.Storage.MigrationDatabase(0);
        database.Add(new WorkspaceInvitationTermsEntity { WorkspaceId = workspace.Id });
        await database.SaveChangesAsync(Token);
        var store = new EfAccessGrantStore(database);
        WorkspaceMembership owner = Assert.Single(await store.ListRosterAsync(Token)).Membership;
        WorkspaceInvitation offer = (await store.ChangeInvitationAsync(new WorkspaceInvitationCreate(Guid.NewGuid(), owner.Issuer, owner.Subject,
            new(Issuer, "trial-http", "synthetic tester"), WorkspaceRole.Administrator), Token)).Offer!;
        using HttpClient client = fixture.Client("trial-http");
        client.DefaultRequestHeaders.Authorization = new("Bearer", InvitationBearer("trial-http", "true", ClaimValueTypes.Boolean));
        string path = $"/workspace-offers/{workspace.Id:D}/{offer.Id:D}/accept";
        var oldClient = new WorkspaceInvitationChangeRequest(Guid.NewGuid(), offer.Revision);
        using var unpublished = await client.PostAsJsonAsync(path, oldClient, Token);
        Assert.Equal(HttpStatusCode.Conflict, unpublished.StatusCode);
        var problem = (await unpublished.Content.ReadFromJsonAsync<WorkspaceOfferProblemDetails>(Token))!;
        Assert.Equal("workspace-terms-required", problem.ErrorCode);
        Assert.True(problem.Offer!.TermsRequired);
        Assert.Null(problem.Offer.Terms);

        var terms = await database.Set<WorkspaceInvitationTermsEntity>().SingleAsync(Token);
        terms.Publish("Keep your originals. Synthetic version one.");
        await database.SaveChangesAsync(Token);
        var published = Assert.Single((await client.GetFromJsonAsync<WorkspaceOffersResponse>("/workspace-offers", Token))!.Items);
        Assert.Equal(terms.Text, published.Terms!.Text);
        var accept = new WorkspaceOfferAcceptRequest(Guid.NewGuid(), offer.Revision, published.Terms.Version, true);
        terms.Publish("Synthetic version two.");
        await database.SaveChangesAsync(Token);
        foreach (object request in new object[] { oldClient, accept, accept with { OperationId = Guid.NewGuid(), TermsVersion = terms.Version, AcceptTerms = false } })
        {
            using var refused = await client.PostAsJsonAsync(path, request, Token);
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            var refusal = (await refused.Content.ReadFromJsonAsync<WorkspaceOfferProblemDetails>(Token))!;
            Assert.Equal(terms.Version, refusal.Offer!.Terms!.Version);
            Assert.Null(await store.GetAsync(Issuer, "trial-http", Token));
        }
        accept = accept with { OperationId = Guid.NewGuid(), TermsVersion = terms.Version };
        using var accepted = await client.PostAsJsonAsync(path, accept, Token);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        var audit = await database.Set<WorkspaceAccessOperationEntity>().AsNoTracking().SingleAsync(item => item.Id == accept.OperationId, Token);
        using var evidence = JsonDocument.Parse(audit.AfterState!);
        Assert.Equal(workspace.Id, evidence.RootElement.GetProperty("TermsAcceptance").GetProperty("WorkspaceId").GetGuid());
        Assert.Equal(terms.Version, evidence.RootElement.GetProperty("TermsAcceptance").GetProperty("Version").GetString());
        Assert.Equal(Issuer, audit.ActorIssuer);
        Assert.Equal("trial-http", audit.ActorSubject);
        terms.Publish("Synthetic version three.");
        await database.SaveChangesAsync(Token);
        using var replay = await client.PostAsJsonAsync(path, accept, Token);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var original = await database.Set<WorkspaceAccessOperationEntity>().AsNoTracking().SingleAsync(item => item.Id == accept.OperationId, Token);
        Assert.Equal(audit.RecordedAt, original.RecordedAt);
        Assert.Equal(audit.AfterState, original.AfterState);
        Assert.True((await store.GetAsync(Issuer, "trial-http", Token))!.IsActive);
        var delegated = await store.ChangeInvitationAsync(new WorkspaceInvitationCreate(Guid.NewGuid(), Issuer, "trial-http",
            new(Issuer, "collaborator", "Synthetic collaborator")), Token);
        Assert.Equal("applied", delegated.Status);
        using var collaborator = fixture.Client("collaborator");
        collaborator.DefaultRequestHeaders.Authorization = new("Bearer", InvitationBearer("collaborator", "true", ClaimValueTypes.Boolean));
        using var missingAssent = await collaborator.PostAsJsonAsync($"/workspace-offers/{workspace.Id}/{delegated.Offer!.Id}/accept",
            new WorkspaceInvitationChangeRequest(Guid.NewGuid(), delegated.Offer.Revision), Token);
        Assert.Equal(HttpStatusCode.Conflict, missingAssent.StatusCode);
        Assert.Equal(terms.Version, (await missingAssent.Content.ReadFromJsonAsync<WorkspaceOfferProblemDetails>(Token))!.Offer!.Terms!.Version);
    }

    [Theory]
    [InlineData("false", ClaimValueTypes.Boolean)]
    [InlineData("true", ClaimValueTypes.String)]
    [InlineData("TRUE", ClaimValueTypes.String)]
    [InlineData("1", ClaimValueTypes.Integer)]
    [InlineData("malformed", ClaimValueTypes.String)]
    public async Task Workspace_invitation_HTTP_rejects_false_or_malformed_email_verification_claim(string value, string valueType)
    {
        await using var fixture = await TenantHttpFixture.CreateAsync();
        var workspace = fixture.Workspaces[0];
        WorkspaceInvitation offer;
        await using (var scope = WorkspaceFixture.Scope(fixture.Server.Services, workspace))
        {
            var database = scope.ServiceProvider.GetRequiredService<ShutterSpoolDbContext>();
            var store = new EfAccessGrantStore(database);
            WorkspaceMembership owner = Assert.Single(await store.ListRosterAsync(Token)).Membership;
            offer = (await store.ChangeInvitationAsync(new WorkspaceInvitationCreate(Guid.NewGuid(), owner.Issuer, owner.Subject,
                new(Issuer, "unverified", "Synthetic unverified")), Token)).Offer!;
        }
        using HttpClient client = fixture.Client("unverified");
        client.DefaultRequestHeaders.Authorization = new("Bearer", InvitationBearer("unverified", value, valueType));
        using HttpResponseMessage result = await client.PostAsJsonAsync($"/workspace-offers/{workspace.Id:D}/{offer.Id:D}/accept",
            new WorkspaceInvitationChangeRequest(Guid.NewGuid(), offer.Revision), Token);
        Assert.Equal(HttpStatusCode.Forbidden, result.StatusCode);
        Assert.Equal("email-verification-required", (await result.Content.ReadFromJsonAsync<WorkspaceOfferProblemDetails>(Token))!.ErrorCode);
        await using var verify = WorkspaceFixture.Scope(fixture.Server.Services, workspace);
        Assert.False(await verify.ServiceProvider.GetRequiredService<IAccessGrantStore>().IsActiveAsync(Issuer, "unverified", Token));
    }

    [Theory]
    [InlineData(false, HttpStatusCode.OK)]
    [InlineData(true, HttpStatusCode.Forbidden)]
    public async Task Invitation_admitted_before_inviter_loses_access_observes_the_workspace_checkpoint_mode(bool protectedAccess, HttpStatusCode expected)
    {
        var enrollment = new InvitationEnrollment();
        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        await using var fixture = await TenantHttpFixture.CreateAsync(services =>
        {
            services.AddSingleton<IAccountEnrollment>(enrollment);
            services.AddScoped(provider => new RecoveryCheckpoint(config, provider.GetRequiredService<WorkspaceContext>()));
        });
        var workspace = fixture.Workspaces[0];
        await fixture.SetGrantAsync(workspace, "departing-inviter", true);
        enrollment.DuringResolution = () => fixture.SetGrantAsync(workspace, "departing-inviter", false);
        config["ShutterSpool:RecoveryCheckpoint:Enabled"] = protectedAccess.ToString();
        using var inviter = fixture.Client("departing-inviter");
        var request = new WorkspaceInvitationCreateRequest(Guid.NewGuid(), "selected@example.test");
        using var admitted = await SendAsync(inviter, HttpMethod.Post, "/management/invitations", workspace.Id, request);
        Assert.Equal(expected, admitted.StatusCode);
        Assert.Equal(protectedAccess ? 0 : 1, enrollment.SetupCalls);
        using var later = await SendAsync(inviter, HttpMethod.Post, "/management/invitations", workspace.Id, request with { OperationId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Forbidden, later.StatusCode);
        Assert.Equal(1, enrollment.ResolveCalls);
    }

    [Fact]
    public async Task Workspace_invitation_HTTP_authorizes_email_enrollment_and_retries_setup_without_duplicate_offer()
    {
        var enrollment = new InvitationEnrollment();
        await using var fixture = await TenantHttpFixture.CreateAsync(services => services.AddSingleton<IAccountEnrollment>(enrollment));
        var workspace = fixture.Workspaces[0];
        var request = new WorkspaceInvitationCreateRequest(Guid.NewGuid(), "selected@example.test");
        using HttpClient outsider = fixture.Client("outsider");
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(outsider, HttpMethod.Post, "/management/invitations", workspace.Id, request)).StatusCode);
        Assert.Equal(0, enrollment.ResolveCalls);
        using HttpClient owner = fixture.Client(workspace.Name);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(owner, HttpMethod.Post, "/management/invitations", workspace.Id,
            request with { Role = "Owner" })).StatusCode);
        Assert.Equal(0, enrollment.ResolveCalls);
        enrollment.SetupStatus = "setup-email-failed";
        using HttpResponseMessage create = await SendAsync(owner, HttpMethod.Post, "/management/invitations", workspace.Id, request);
        Assert.Equal(HttpStatusCode.OK, create.StatusCode);
        WorkspaceInvitationChangeResponse created = (await create.Content.ReadFromJsonAsync<WorkspaceInvitationChangeResponse>(Token))!;
        Assert.Equal("applied", created.Status);
        Assert.Equal("setup-email-failed", created.SetupEmailStatus);
        Assert.Equal("Viewer", created.Offer!.Role);
        await using (var saved = WorkspaceFixture.Scope(fixture.Server.Services, workspace))
        {
            var store = saved.ServiceProvider.GetRequiredService<IWorkspaceInvitationStore>();
            Assert.Equal(created.Offer.Id, Assert.Single(await store.ListInvitationsAsync(Token)).Id);
            Assert.False(await saved.ServiceProvider.GetRequiredService<IAccessGrantStore>().IsActiveAsync(Issuer, "selected-reference", Token));
        }
        enrollment.SetupStatus = "setup-email-sent";
        using HttpResponseMessage resend = await SendAsync(owner, HttpMethod.Post, "/management/invitations", workspace.Id, request);
        WorkspaceInvitationChangeResponse resent = (await resend.Content.ReadFromJsonAsync<WorkspaceInvitationChangeResponse>(Token))!;
        Assert.Equal(created.Offer, resent.Offer);
        Assert.Equal("setup-email-sent", resent.SetupEmailStatus);
        Assert.Equal(2, enrollment.SetupCalls);
        using HttpClient client = fixture.Client("selected-reference");
        client.DefaultRequestHeaders.Authorization = new("Bearer", InvitationBearer("selected-reference", "true", ClaimValueTypes.Boolean));
        string acceptPath = $"/workspace-offers/{workspace.Id:D}/{created.Offer.Id:D}/accept";
        var accept = new WorkspaceInvitationChangeRequest(Guid.NewGuid(), created.Offer.Revision);
        await fixture.Storage.SetDatabaseAvailableAsync(1, false);
        try
        {
            using HttpResponseMessage unavailable = await client.PostAsJsonAsync(acceptPath, accept, Token);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        }
        finally { await fixture.Storage.SetDatabaseAvailableAsync(1, true); }
        await using var verify = WorkspaceFixture.Scope(fixture.Server.Services, workspace);
        Assert.False(await verify.ServiceProvider.GetRequiredService<IAccessGrantStore>().IsActiveAsync(Issuer, "selected-reference", Token));
        Assert.Equal("pending", Assert.Single(await verify.ServiceProvider.GetRequiredService<IWorkspaceInvitationStore>().ListInvitationsAsync(Token)).Status);
        using HttpResponseMessage retry = await client.PostAsJsonAsync(acceptPath, accept, Token);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.True(await verify.ServiceProvider.GetRequiredService<IAccessGrantStore>().IsActiveAsync(Issuer, "selected-reference", Token));
    }

    [Theory]
    [InlineData("enrollment-unavailable", HttpStatusCode.ServiceUnavailable)]
    [InlineData("invalid-email", HttpStatusCode.BadRequest)]
    [InlineData("account-unavailable", HttpStatusCode.Conflict)]
    [InlineData("enrollment-rejected", HttpStatusCode.Conflict)]
    public async Task Workspace_invitation_HTTP_reports_enrollment_failure_without_saving_offer(string status, HttpStatusCode expected)
    {
        var enrollment = new InvitationEnrollment { ResolveStatus = status };
        await using var fixture = await TenantHttpFixture.CreateAsync(services => services.AddSingleton<IAccountEnrollment>(enrollment));
        var workspace = fixture.Workspaces[0];
        using HttpClient owner = fixture.Client(workspace.Name);
        using HttpResponseMessage result = await SendAsync(owner, HttpMethod.Post, "/management/invitations", workspace.Id,
            new WorkspaceInvitationCreateRequest(Guid.NewGuid(), "selected@example.test"));
        Assert.Equal(expected, result.StatusCode);
        Assert.Equal(status, (await result.Content.ReadFromJsonAsync<WorkspaceInvitationProblemDetails>(Token))!.ErrorCode);
        await using var scope = WorkspaceFixture.Scope(fixture.Server.Services, workspace);
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<IWorkspaceInvitationStore>().ListInvitationsAsync(Token));
        Assert.Equal(0, enrollment.SetupCalls);
    }

    private sealed class InvitationEnrollment : IAccountEnrollment
    {
        public int ResolveCalls { get; private set; }
        public int SetupCalls { get; private set; }
        public string ResolveStatus { get; set; } = "resolved";
        public string SetupStatus { get; set; } = "not-required";

        public Func<Task>? DuringResolution { get; set; }
        public async Task<AccountEnrollmentResult> ResolveAsync(string email, CancellationToken cancellationToken)
        {
            ResolveCalls++;
            if (DuringResolution is not null) await DuringResolution();
            Assert.Equal("selected@example.test", email);
            return new(ResolveStatus, ResolveStatus == "resolved" ? new(Issuer, "selected-reference", email) : null);
        }

        public Task<string> SendSetupEmailAsync(AccountEnrollmentIdentity account, CancellationToken cancellationToken)
        {
            SetupCalls++;
            Assert.Equal(new(Issuer, "selected-reference", "selected@example.test"), account);
            return Task.FromResult(SetupStatus);
        }
    }

    private static string InvitationBearer(string subject, string value, string valueType) => new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(Issuer,
        "shutterspool", [new Claim(ClaimTypes.NameIdentifier, subject), new Claim("email_verified", value, valueType)],
        expires: DateTime.UtcNow.AddMinutes(5), signingCredentials: new(new SymmetricSecurityKey(SigningKey), SecurityAlgorithms.HmacSha256)));
}
