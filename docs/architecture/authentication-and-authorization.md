# Authentication and authorization

A valid sign-in and permission to use this deployment are separate decisions.
That lets an operator revoke local access without waiting for every previously issued token to expire.
The [Server reference](../../src/ShutterSpool.Server/README.md#local-security-configuration) owns concrete settings; this guide explains the implemented trust boundary.

## The short version

- An external OpenID Connect (OIDC) issuer authenticates a person. ShutterSpool does not store or check management passwords.
- The Server validates the issuer, audience, signature and expiry. Provider roles do not grant workspace access.
- The Server checks current local permission for the token's stable issuer and subject: workspace operations require active membership and the allowed role; viewing or accepting an invitation requires its exact recipient binding. Media reads also apply the member's current visibility scope.
- PostgreSQL is the authority for grants and credential state. Valkey is not in the authorization path and cannot make stale or revoked access valid.

```mermaid
flowchart TD
    Client[Client with bearer token] --> Token{Token valid?}
    Token -->|No| Deny[Deny private access]
    Token -->|Yes| Grant{Current local permission?}
    DB[(PostgreSQL)] --> Grant
    Grant -->|No or unavailable| Deny
    Grant -->|Yes| Scope{Resource visible?}
    Scope -->|No| Deny
    Scope -->|Yes| Data[Authorized private response]
```

The web client is outside the trusted authorization boundary. It may hide or show controls, but it cannot authorize access; the Server does that for every protected request.

## Why there are two decisions

OIDC answers **who presented this token**, while local authorization determines **which workspace or invitation operations this person may currently perform**. Keeping those separate makes revocation and recovery local, without making ShutterSpool a password store or coupling media/workflow ownership to an identity-provider database.

| Decision | Authority | What it proves | Failure result |
| --- | --- | --- | --- |
| Authentication | Configured OIDC issuer, verified by Server | A token is from the allowed issuer, for this audience and unexpired. | No principal; protected endpoint returns no private data. |
| Authorization | PostgreSQL, checked by Server | The `(issuer, subject)` has the operation's required membership/role or recipient binding, with its resource visibility. | Access is denied, including if the database cannot make a safe decision. |

Keycloak is an identity provider here, not the owner of photographic permissions. It does not contain individual Assets, Captures, Routes, Destinations, or Delivery permissions. Those records and workspace grants remain ShutterSpool workflow truth in PostgreSQL.

## Protected request and revocation

Every protected HTTP request checks current authority before private reads or command execution; independently committed bulk items each receive a fresh check.
A valid token alone is insufficient, and removing a local membership denies subsequent admission while the token would otherwise remain valid.
Already admitted work may finish and commit after revocation or a policy change returns. An admitted release can therefore still queue delivery.
Ordinary workflow transactions do not share an authorization lock with membership changes; existing lifecycle, revision and media-custody checks still apply.

Signing metadata and keys come from the configured issuer as needed; token validation does not mean asking the issuer to authorize each photograph.
The Server verifies signature, issuer, audience and expiry, then reads the selected workspace's current membership, permission and media visibility before returning private data.
Server-cached derivatives follow the same admission checks. Personal filters can only narrow the authorized media query.

The Android companion keeps app-private derivatives of viewed previews, scoped by instance, verified identity and workspace.
Offline reads use the last confirmed scope and unlock policy. Server requests still require a valid token and current workspace permission.
On reconnect the companion rechecks both membership and photo eligibility, including the primary JPEG that produced each cached rendition.
See [source-bound preview requests](../../src/ShutterSpool.Server/README.md#private-capture-previews) and [offline viewing limits](../gallery.md#browse-saved-photos-offline-on-android).

Live status is a long-lived exception only in transport, not in policy. The Server closes the hub connection at token expiry and rechecks its local grant every 30 seconds; a revoked principal therefore loses hub access at the next check. The legacy live-status event stream also checks expiry and authorization every 30 seconds. A cache miss, stale cache entry, or lost cache invalidation notification must never preserve access.

## Roles and access changes

The fixed Owner, Administrator, Curator and Viewer roles belong to each workspace membership.
The [user guide](../workspaces.md#understand-your-role) owns their capability comparison and Viewer visibility rules.
Named ASP.NET authorization policies attached to endpoints enforce workspace permissions; unclassified private operations deny access. Domain policies own pure role/access and media-visibility decisions; Infrastructure applies visibility predicates before projection and paging.
Operational/configuration diagnostics remain administrative. Nonadministrative media reads use safe outcomes without provider paths or raw attempt diagnostics.

Membership, Owner and Viewer-policy changes serialize in a short transaction inside the selected tenant database.
After acquiring that boundary, the operation rechecks the current actor, target role, expected revision and remaining active Owner count.
The change, operation result and audit commit together. An earlier request check cannot authorize a later access change after the actor loses that authority.
Owner promotion is a separate confirmed action; an Administrator cannot alter an Owner, and the last active Owner cannot leave or be removed/demoted.
Only Owners can change the offline device unlock requirement. The setting shares the policy revision and audit boundary with the Viewer controls and applies to every workspace role.
These ordinary access changes retain operation UUIDs for retry reconciliation. Clients use the capability flags returned by the Server to gate controls; the Server remains authoritative.

## Invited membership

The identity provider owns account setup, email verification, passwords and recovery. The supported Keycloak companion disables public registration and supplies the API's boolean `email_verified` claim. Fresh realms default automatic email verification to off, so an initial Owner without email can sign in and restore the issuer session. Reconciliation preserves the operator's later verification and recovery policy; enabling mandatory verification may intentionally require that Owner to provide and verify email.
Owners/Administrators enter an email address and non-Owner role. A focused backend Keycloak adapter resolves or creates the native account, then binds a tenant-local offer directly to its trusted issuer/subject. Email is an onboarding address, never the durable membership identity. The dedicated service credential remains in the backend and native reconciler; workspace users receive no administrative credential or global user directory.
The exact signed-in issuer/subject must explicitly accept using a fresh verified API access token. A browser profile, matching email or provider role cannot substitute for that check.
See the [operator procedure](../../deploy/operations/README.md#prepare-invited-accounts-and-recipients) and [recipient guide](../workspaces.md#join-an-invited-workspace). External OIDC sign-in remains supported; automated account enrollment is Keycloak-specific.

Creation, renewal and cancellation check current invitation authority at endpoint admission. On an ordinary installation, admitted work may finish after the actor loses authority. With the [independent recovery checkpoint](../../src/ShutterSpool.Infrastructure/README.md#independent-recovery-checkpoint) enabled, the tenant transaction also verifies that the actor is still an active Owner or Administrator and records the actor's grant identity and revision for recovery.
Local offer changes, minimal audit and operation result commit together. Acceptance checks the exact recipient, current revision/state and PostgreSQL time under the tenant consistency boundary, then commits membership and accepted offer together.
An issued offer survives its inviter's later demotion, removal or departure. Removing the recipient still invalidates their pending offers atomically.
Acceptance/replay cannot change an existing role or undo later removal. A cancelled offer does not revoke a membership that already joined.

Native account resolution/creation, local offer persistence and setup-email submission are separate outcomes. A native account can remain after local persistence fails; a saved invitation can remain pending after email submission fails. An explicit retry may resend needed native setup mail without duplicating membership; there is no compensating account deletion, mail queue or exactly-once email guarantee.
New accounts use native verification/password setup with a 24-hour link. Existing credentials and other security controls are preserved; already verified accounts need no setup email. Native links and local offers have independent lifetimes. Completing one does not complete the other, and local cancellation never deletes the identity-provider account.
Ordinary enrollment uses native email/account control; a stolen setup link may enable control of the intended account. Initial Owner setup remains explicit and locally audited; Owner login recovery uses native IdP facilities, with rare manual grant repair as a trusted maintenance responsibility.

## Bootstrap and recovery

[Explicit workspace provisioning](../../deploy/operations/README.md#workspace-provisioning) creates the initial Owner membership and its operator-attributed audit once, against a verified issuer/subject.
An ordinary restart never replays that grant or substitutes the deployment operator as a workspace member.
Initial provisioning works without SMTP or a verified email. There is no default password, automatic first-login enrollment or unauthenticated recovery endpoint.

Recover the same existing Owner identity through native IdP self-service or trusted administration, then use normal local Owner management. If no Owner identity is recoverable, follow [Owner login recovery](../../deploy/operations/README.md#owner-login-recovery) for exceptional grant repair and any independent checkpoint requirements. Provider administration and attribution belong to the operator; a Server audit entry identifies the authenticated principal and does not prove which operator used IdP impersonation.

Member names are display-only claims cached when the member calls authenticated `GET /management/access`. Missing names fall back to the subject and may remain absent until that person accesses the workspace. There is no identity directory lookup, and names never authorize a grant.

For an operator without an existing issuer, the supported profile supplies a Keycloak companion. Deployment secrets create its operational bootstrap and initial ShutterSpool administrator; versioned realm, client and audience-mapper configuration is reconciled without requiring a Keycloak-console visit. Keycloak’s own master administrator is deployment plumbing, not a ShutterSpool login.

The companion preserves the explicitly configured subject when provisioning a fresh administrator. For an existing exact username, reconciliation verifies its Keycloak ID against that subject and fails before account changes if they differ. Correcting initial account setup requires the verified intended subject; it never replaces the existing account or changes an already provisioned workspace grant.

## Workspace selection

A verified identity may discover only workspaces where it has a current local grant.
When discovery is complete and exactly one workspace is accessible, a page without a selection opens it automatically. Explicit invalid/unavailable selections and incomplete discovery never trigger a fallback.
The URL selects the workspace for that browser page, and each API request carries its explicit workspace identity.
The Server resolves the tenant before checking that tenant's local grant; missing or invalid selection never falls back to another database.
Separate tabs can use separate workspaces under the same OIDC login, without a mutable global workspace session.
Switching workspaces reloads the page so selections, drafts, private previews and live subscriptions do not carry into the new scope.

The control registry grants no media access. Camera usernames are unique on the shared ingress endpoint and resolve through opaque routing handles, followed by current Source credential/generation checks inside the selected tenant.
Camera credentials grant only Source ingress and cannot establish human membership.

For browser requests, JWT authentication runs first. `WorkspaceSelectionMiddleware` resolves and binds the requested workspace before endpoint authorization reads that tenant's current membership and permissions.
This order is required because the grant store itself needs the selected tenant database. A valid selector alone grants no access.

`WorkspaceIngressMiddleware` handles private camera callbacks instead: it checks the private listener and callback key, reads the bounded routing identity, then binds the workspace found in the control registry.
The camera endpoint subsequently validates the Source credential or durable admission. Routing does not revoke an already admitted transfer when credentials change.

In a mesh-managed deployment the attached proxy enforces mutual TLS and workload identity before forwarding over loopback to the callback listener. Server still enforces the listener boundary and callback key. [Mesh-managed callback configuration](../../src/ShutterSpool.Server/README.md#mesh-managed-camera-callbacks)

`WorkspaceLiveTokenMiddleware` binds SignalR negotiation tokens to the selected workspace using data protection, and unwraps them before native SignalR transport handling.
SignalR knows its connection token, but not ShutterSpool's workspace boundary; the wrapper prevents polling a connection under another selected workspace.
Token expiry and current membership/visibility checks remain separate responsibilities.

## Credentials and encryption

Management identity is not source ingress authentication. Each logical Source has its own generated or custom credentials and a distinct virtual ingress root; several devices may share that Source.
Source credentials cannot become management or destination credentials. A source secret is stored only as a fixed-time verifier, so it cannot be recovered.
Destination/provider credentials need recovery for delivery and are encrypted in PostgreSQL with AES-GCM.

### Source credentials: verify, never recover

This sequence shows generated credentials. Custom passwords are supplied by the operator and omitted from the response.

```mermaid
sequenceDiagram
    participant Admin
    participant Server
    participant DB as PostgreSQL
    participant Edge as Camera edge
    Admin->>Server: Create or regenerate Source
    Server->>DB: Store HMAC verifier
    Server-->>Admin: Show secret once
    Edge->>Server: Private login callback
    Server->>DB: Read verifier
    Server->>Server: Fixed-time verification
    Server-->>Edge: Login result
```

### Destination credentials: encrypt, recover only for delivery

```mermaid
flowchart TD
    Admin[Destination secret] --> Encrypt[AES-GCM encryption]
    Key[Deployment key outside DB] --> Encrypt
    Encrypt --> DB[(Encrypted credential)]
    DB -->|delivery operation| Decrypt[AES-GCM decryption]
    Key --> Decrypt
    Decrypt --> Memory[Operation-scoped plaintext]
```

The encryption key is a persistent deployment secret outside the database. It must accompany a backup/restore; a missing or mismatched key fails closed for the dependent operation. Secrets are never placed in Valkey, telemetry, logs, errors, or routine fixtures.
APIs return a generated Source password only at creation or explicit credential replacement; custom passwords are never returned, and stored passwords cannot be read back.

## Constraints for changes

- Authorize request admission in `ShutterSpool.Server`. Recheck current authority inside atomic membership, Owner and Viewer-policy updates. Apply the transactional invitation authority check when the independent recovery checkpoint is enabled.
- Treat the client, preview service, cache, and identity-provider roles as supporting layers, never as an independent authorization authority.
- Keep local grants and credential state durable in PostgreSQL; tolerate cache loss safely.
- Preserve issuer and subject as the stable person reference. Do not make provider-specific identities durable owners of media or workflow records.
- Keep source credentials isolated by source and virtual root; do not reuse them for management or delivery.
- Redact credentials, token material, and private media locations while retaining non-secret audit information for successful and failed attempts.

## Current limits

Shared-workspace isolation is limited to one Server and separate tenant databases/filesystem allocations.
Custom roles, individual Viewer rules, public links, Keycloak UMA/object resources, external key management and key rotation are not implemented by this boundary.
Hosted processing, storage enforcement and recovery still need qualification for the selected deployment.
An external OIDC provider still needs the documented client, claim and local-grant configuration; discovery alone does not prove compatibility.

For concrete current configuration, see the [Server security configuration](../../src/ShutterSpool.Server/README.md#local-security-configuration).
