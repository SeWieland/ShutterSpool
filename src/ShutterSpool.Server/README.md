# ShutterSpool.Server

Server is the entry point for authorized HTTP, private media, live updates and hosted workflow loops.
It translates requests into Application calls; PostgreSQL and Domain policies decide durable outcomes.
The Nuxt production build supplies the static SPA served from `wwwroot`.

Read the [architecture](../../docs/architecture/system-boundaries.md) and [core workflow](../../docs/core-workflow.md) before the configuration/API reference below.
`Api` owns endpoint-local DTOs, `Hosting` schedules work, `Security` enforces access, and only `Composition` imports Infrastructure.

## Build and generated contracts

From a clean checkout, run `dotnet tool restore`, `dotnet restore --locked-mode`, `dotnet build --no-restore`, and `dotnet test --no-build` from the repository root.
Run `npm run build` in `../ShutterSpool.Web` to generate the SPA into `wwwroot`.
The build emits `openapi/ShutterSpool_Server.json` for the generated TypeScript client; the build-time tool accepts only alphanumeric, underscore, space, and dash filenames.

## Local security configuration

Management endpoints require a verified OIDC bearer token and an active membership in the selected workspace's database and the operation's workspace permission.
Provider roles do not grant workspace access.
Set `ShutterSpool__Security__Authority` and `ShutterSpool__Security__Audience` through deployment configuration; provision the first member explicitly as described below.
Set `ShutterSpool__Security__EncryptionKey` to a persistent base64-encoded 32-byte deployment secret outside PostgreSQL; it must accompany backups and is never committed, logged, or stored in Valkey. Packaged deployments keep it in their private environment JSON files; preserve the same value for runtime and maintenance.
Packaged deployments set `ShutterSpool__Deployment__Packaged=true` and supply explicit HTTPS OIDC authority/audience, the encryption key and trusted proxy configuration.
For a new workspace with independent key custody, set `ShutterSpool:Workspaces:Definitions:<name>:EncryptionKey` in the private Server and maintenance environment configurations before provisioning. Use a fresh base64-encoded 32-byte key. Existing workspaces default to their deployment key. Restore each enrolled key with its database.
Every installation uses a control database and one or more workspace databases and storage allocations, configured below.
All connections use `ConnectionStrings`: `shutterspool-control`, `Workspaces:<name>:Runtime` and optional `valkey`. Maintenance additionally requires `shutterspool-control-migration` and `Workspaces:<name>:Migration`.
Provisioning enrolls a protected key-check marker before activation.
Normal startup requires that retained proof and rejects a missing marker or changed key before recovery or traffic.
There is no adoption or key enrollment path for an older installation.
The [recovery procedure](../../deploy/operations/README.md#supported-recovery-boundary) requires a complete matching backup and preserves privacy-erasure safeguards.

When camera ingress is enabled, set `ShutterSpool:CameraIngress:CallbackKey` in the private runtime configuration to the same value used by the trusted edges.
The package uses standard `appsettings.json` plus `appsettings.Production.json` or `appsettings.Maintenance.json`, with each environment JSON mounted as a native Compose secret only for its consumer.
These mounts restrict file access; they do not encrypt host files. See the [configuration guide](../../deploy/operations/README.md#configure-once).
For HTTPS proxy deployments, configure `ShutterSpool__ForwardedHeaders__KnownNetworks__0` with the proxy's private CIDR. Only those networks may supply forwarded host, scheme and client address headers.
The host shutdown deadline is configurable with `ShutterSpool__ShutdownTimeoutSeconds` (default 120 seconds); a clean process exit within the operator's deadline remains the shutdown evidence.
Provisioning establishes the initial grant once; ordinary restart never replays it.

Management HTTP DTOs are finite and endpoint-local. The management group caps request bodies at 2 MiB and rejects unknown JSON properties; list endpoints use validated keyset cursors (30 by default, 100 maximum). Configuration writes carry an expected revision and return the authorized current redacted representation on conflict. Capture curation accepts rating -1 through 5, optional fixed-vocabulary label and tags; selection is response-only and derived. Batch actions require 1–100 distinct Capture IDs and recheck current permission before each independently committed item.

## Workspace permissions and membership

The [workspace guide](../../docs/workspaces.md) owns the fixed role matrix and Viewer policy. The [authorization guide](../../docs/architecture/authentication-and-authorization.md#protected-request-and-revocation) explains admission and revocation.
Requests check current membership and permission before execution. Already admitted ordinary work may finish after revocation; membership, Owner and Viewer-policy mutations recheck authority inside their atomic tenant transaction.

| Endpoint | Purpose |
| --- | --- |
| `GET /management/access` | Current `membershipId`, `role`, `revision`, capability flags and `viewerPolicy`, including offline device unlock. Available to every active member. |
| `GET /management/members` | Workspace membership records for an Owner or Administrator. |
| `POST /management/members/{id}/role` | Change an existing member's role, respecting actor/target Owner restrictions. |
| `POST /management/members/{id}/promote-owner` | Separately confirmed Owner promotion by an Owner. |
| `POST /management/members/{id}/remove` | Remove a membership under role and last-Owner safeguards. |
| `POST /management/membership/leave` | Leave the caller's own membership under the last-Owner safeguard. |
| `GET /management/viewer-policy` | Read `includeUnreleased`, `allowViewerJpegDownloadsAndSharing`, `requireDeviceUnlockForOfflineBrowsing` and the current policy `revision` as any active member. |
| `PUT /management/viewer-policy` | Owners and Administrators can update the Viewer controls. Only Owners can supply `requireDeviceUnlockForOfflineBrowsing`. Omitted fields keep their current values. |

Capabilities are `canCurate`, `canAdminister`, `canManageMembers` and `canManageOwners`; clients use these returned flags for control availability, while Server authorization remains authoritative.
Each endpoint selects a named ASP.NET workspace policy; unclassified management endpoints deny access.
Authenticated `GET /management/access` caches the caller's IdP display name for member lists. Names are optional, display-only and fall back to the subject; no directory lookup is performed.
Access mutations carry `operationId` and `expectedRevision`. Promotion also requires `confirmed: true`. Policy updates use the current policy revision and require at least one editable field.
The store commits the change, operation result and audit together. Reuse the same operation identity and inputs to reconcile an uncertain result; use current revisions for a new decision.
Problem Details distinguish `last-owner` and `membership-conflict` (409), `permission-denied` (403) and `membership-not-found` (404).
A forbidden action differs from revoked membership: it does not by itself require discarding a still-valid sign-in or workspace membership.
Ordinary membership activation uses the recipient-bound invitation flow below; there is no unrestricted create-member endpoint.
Owner login recovery uses [native identity-provider facilities](../../deploy/operations/README.md#owner-login-recovery). A provider role never grants local ownership; irrecoverable identity loss requires exceptional manual operator maintenance, with no custom recovery command.

`GET /management/captures/{id}/delivery-summary` returns authorized safe outcomes: delivery `id`, `assetId`, `state` and `canRetry`, with at most 1,000 items and an explicit `truncated` flag.
It exposes no provider paths or diagnostics. Raw decisions, delivery/attempt history and operational configuration require Owner or Administrator authority.
Viewer scope applies before private media lists, detail, counts, tags, Collection projections, previews and primary JPEG export. Filters cannot broaden it.

## Workspace invitations

The [workspace guide](../../docs/workspaces.md#join-an-invited-workspace) explains the user flow; the [operator procedure](../../deploy/operations/README.md#configure-the-enrollment-service) owns native service-client configuration, setup email and failure handling.
Owners/Administrators invite by email and non-Owner role. A focused Keycloak adapter resolves or creates the account, and the local offer binds its trusted issuer/subject directly. Signing in or completing account setup alone does not create a membership.

| Endpoint | Purpose |
| --- | --- |
| `GET /management/invitations` | Owner/Administrator reads local offer state and revisions. |
| `POST /management/invitations` | Resolve the entered `email` and create an offer with `operationId` and optional `role` (default `Viewer`). |
| `POST /management/invitations/{id}/renew` | Renew a pending, expired or cancelled offer using `operationId`, `expectedRevision` and optional non-Owner `role`. |
| `POST /management/invitations/{id}/cancel` | Cancel an unused offer using `operationId` and `expectedRevision`. |
| `GET /workspace-offers` | Authenticated discovery of only the caller's offers, without requiring membership. Returns `items` and `incomplete`. |
| `POST /workspace-offers/{workspaceId}/{id}/accept` | Explicit recipient Join with `operationId` and `expectedRevision`; requires the exact principal and a signed boolean `email_verified=true` access-token claim. |

Recipient discovery exposes only its own offer ID, workspace ID/name, role, status, revision and creation/expiry times. It does not expose media, configuration or other members.
An incomplete discovery is retryable and cannot prove an omitted offer does not exist.
Allowed offered roles are Viewer, Curator and Administrator. Native account resolution/creation, local offer persistence and setup-email submission are separate outcomes, without a distributed transaction.
Create/renew responses report `setupEmailStatus` separately: `not-required`, `setup-email-sent` or `setup-email-failed`. A saved pending offer remains valid after setup-email failure; explicitly repeating its operation may resend still-needed native mail. Submission does not prove mailbox delivery, and retries provide no exactly-once email guarantee.
New accounts receive native verification/password setup; existing credentials and security controls are preserved. Automated enrollment is Keycloak-specific; external OIDC sign-in remains supported.

Creation, renewal and cancellation use the endpoint's current workspace Administrator policy at admission. On an ordinary installation, admitted work may finish after actor authority changes. With the [independent recovery checkpoint](../ShutterSpool.Infrastructure/README.md#independent-recovery-checkpoint) enabled, the tenant transaction also rechecks the acting member's authority and records the actor's grant identity and revision for recovery. The transaction preserves offer revision/state, retry, recipient and membership consistency in both profiles.
Acceptance checks the exact verified recipient, current offer revision/state and database time under the consistency boundary. An offer is valid only before its expiry, 24 hours after creation.
Renewal keeps the pending, expired or cancelled offer ID but advances its revision and starts a fresh lifetime; stale versions cannot be accepted. Accepted or recipient-invalidated offers cannot be renewed. After removal, a fresh Create operation creates a new offer identity.
Acceptance and its audit/result commit with membership activation. Replays report current membership without overwriting a later role change or restoring a removed membership.
Recipient membership removal invalidates prior pending offers in the same transaction. An inviter's later demotion, removal or departure does not invalidate issued offers or prevent their acceptance.

Problem Details distinguish `email-verification-required` and `permission-denied` (403), `invitation-not-found` (404), and expired/cancelled/invalidated/accepted/conflicting offer states (409).
Enrollment errors distinguish invalid email (400), unavailable enrollment configuration/provider (503), and unavailable accounts or native policy rejection (409).
Use the same operation identity and inputs to reconcile an uncertain change; reread current offer/membership state before making a new decision.

## Workspace configuration

One Server serves up to 32 workspaces, each with a separate PostgreSQL database, restricted runtime role and fixed filesystem allocation.
A personal installation uses the same setup with one workspace.
The [operator guide](../../deploy/operations/README.md#workspace-provisioning) owns the configuration example, provisioning commands, upgrades and allocation changes.
Operators use unique workspace names; provisioning generates the stable internal IDs.
Normal startup validates database identity, privileges, schema, keys and storage before starting recovery or traffic.
The resulting mappings stay fixed for the process lifetime; changing a database target or storage root requires stopped-writer maintenance and restart.
There is no per-connection identity interceptor and no automatic migration or initial-grant replay during normal startup.

### Request and worker scope

`GET /workspaces` requires authenticated OIDC and returns only the caller's current grants as `items: [{ id, name }]`, plus `incomplete`.
An incomplete result means discovery could not establish every eligible workspace; it is not proof that an omitted membership does not exist.
Workspace requests require `X-ShutterSpool-Workspace` with the selected workspace ID. Only the live transport endpoints accept the equivalent `workspace` query parameter.
Live negotiation tokens are bound to that workspace; reusing one with a different selector is denied even when the caller belongs to both workspaces.
Missing, conflicting or unavailable scope fails closed. The Server never substitutes another workspace or stores a mutable workspace selection in the login session.
The Web client keeps selection in its page URL and reloads on switching; fetched private preview blobs use the same authenticated scope.
With complete discovery and no explicit selection, it opens the sole accessible workspace automatically.
Invalid or unavailable explicit selections and incomplete discovery never cause an automatic fallback.

Each worker pass has a fresh immutable tenant context. Workers rotate across eligible tenants with bounded work per turn and skip unavailable/idle tenants.
Delivery and preview have two shared slots per work type; the other workflow loops have one. A tenant has at most one active pass per work type.
Tenant connection pools have a maximum of four and no minimum idle connections. These bounds do not promise a per-tenant throughput or availability level.

### Camera request scope

Camera callbacks arrive without a human's workspace selection.
`WorkspaceIngressMiddleware` first checks the private callback port and shared edge key, then resolves the username or opaque login handle through the control registry.
It binds the workspace before endpoint services resolve their database and filesystem dependencies.

```mermaid
flowchart LR
    Edge[Camera edge] --> Trust[Verify private callback]
    Trust --> Route[Resolve workspace from handle]
    Route --> Bind[Bind immutable workspace]
    Bind --> Ingress[Tenant ingress workflow]
```

Routing is not permission to upload. The tenant ingress workflow verifies Source credentials and current admission policy.
An already admitted upload may finish through its exact persisted admission even after a credential or profile change; new work must pass the current checks.
Unknown routes and untrusted callbacks fail before tenant services are resolved.

## Camera credentials

Set `ShutterSpool:CameraCredentials:MinimumPasswordLength` (environment `ShutterSpool__CameraCredentials__MinimumPasswordLength`)
through administrator-controlled deployment configuration. The default is 12; allowed minimums are 1–128 and the fixed maximum is 128.
Passwords accept exact non-space printable ASCII (`!` through `~`), without trimming or normalization.
A minimum below 12 deliberately permits weaker protection. Invalid configuration fails startup; changing it governs subsequent
creation/replacement and does not revoke existing credentials. AppHost forwards the same key.

Authorized `GET /management/source-capabilities` includes the effective `passwordPolicy` requirements.
Source creation and revision-guarded `POST /management/sources/{id}/regenerate-secret` accept optional `username`,
`passwordMode` (`Generated` or `Custom`) and `password`. Omission preserves generated provisioning;
custom mode requires a supplied valid password. A supplied username uses 1–64 ASCII letters/digits/underscore/hyphen,
beginning with a letter or digit, and is unique with exact case across retained Sources, including archived Sources.
For an unarchived Source at the current configuration revision, a valid custom replacement using the current username
and password returns HTTP `400` with a `password` validation error. Choose a different username or password.
Successful replacement retains the username when omitted and atomically advances configuration revision and credential generation.
It affects every sharing device and blocks new work from stale sessions; previously admitted transfers retain completion guarantees.
The Source identity, root, connection profile, media and history remain intact.

Generated usernames combine two short photography-themed words, such as `softglow` or `tinyzoom`: 6–8 lowercase letters,
with no prefix, separator or digits. The database enforces uniqueness and creation retries a collision up to five total attempts.
Shared ingress usernames, including custom names, must be unique across workspaces.
Existing usernames stay unchanged. Generated passwords use at least 20 characters
from `ABCDEFGHJKLMNPQRSTUVWXYZ23456789` (or the configured minimum, if greater).
Only generated passwords appear once in successful responses; custom passwords remain write-only and ordinary reads expose neither.
After an uncertain mutation, reread configuration before deliberately replacing a lost generated password; reads cannot recover it.
Successful FTP authentication initializes/checks the guarded virtual root before exposing the login; no manual root creation is needed.

## Private Capture previews

Previews support browsing; the [workflow guide](../../docs/core-workflow.md#3-let-the-photograph-lead-curation) explains why they never gate acceptance or release. The values below are the runtime reference.

`GET /media/previews/{captureId}/grid` and `/detail` require the same verified OIDC token, current membership and Capture visibility as other private media, including the selected workspace. Cached bytes and an ETag never bypass these checks. The one-segment route uses `grid`. Ready WebP responses use `Cache-Control: private, no-cache` and an ETag: the browser may store the bytes but must revalidate, and an authorized unchanged request receives `304`. Pending, unavailable, retryable and missing responses use `private, no-store`. RAW-only Captures return a static SVG with `X-Preview-State: pending`. An inaccessible original or permanently failed generation returns the SVG with `unavailable`. Temporary preview failures return it with `retry` so the web client can keep the image it already displays until the next refresh.

Use `GET /media/previews/{captureId}/detail?maximumDimension=4096` for the larger fullscreen overview.
The optional `maximumDimension` on the `grid` and `detail` routes accepts an integer from 64 to 4,096 and overrides both dimensions for that request. The requested size forms part of the cache key.
The WebP honors the JPEG's display orientation, preserves its proportions and fits within those bounds without upscaling. Ordinary preview cache rules apply.
Pass the optional `sourceAssetId` UUID on either preview profile to bind the returned pixels to the specified primary JPEG of an Active Capture.
The Server rechecks current access and the primary JPEG before returning bytes or an unchanged response. A changed, withdrawn or unavailable source returns `404`.
For a preview bound with `sourceAssetId`, including a focus crop, a `503` problem with `errorCode` set to `preview-access-unverified` means the Server could not confirm access to that JPEG. Hide the affected preview until a fresh authorized read succeeds.

Capture inbox and detail expose `offlinePreviewSourceAssetId` for the currently eligible primary JPEG.
Use `POST /management/captures/offline-preview-access` with a `captureIds` array of 1–100 UUIDs to check other Captures in the workspace.
The response contains one `items` entry per distinct ID with `captureId` and `sourceAssetId`. A null source means the Capture or its primary JPEG is unavailable for offline browsing under current workspace visibility.
The lookup returns metadata only. Viewer JPEG export permission has no effect on eligibility.

A `403` with `X-ShutterSpool-Access-Denial: membership-revoked` confirms loss of access to the selected workspace. The Server sends this header on confirmed membership loss even when the request is for a narrower operation such as a mutation or JPEG download.
A `403` based solely on role or export permission leaves workspace membership intact and omits the header.

For native-resolution inspection, `GET /media/previews/{captureId}/focus?sourceAssetId={primaryJpegAssetId}&x=5000&y=5000` selects the center of the visually oriented source JPEG.
For `sourceAssetId`, pass the `previewAssetId` UUID from `GET /management/captures/{captureId}` for the primary JPEG used by the overview. This parameter is required. Both coordinates are integers from 0 to 10,000.
The Server returns a lossless, metadata-stripped PNG with a square side of up to 1,024 source pixels and clamps the region at image edges.
`X-Source-Width` and `X-Source-Height` give the oriented JPEG dimensions. `X-Crop-Left` and `X-Crop-Top` give the returned region's origin in that coordinate system.

The focus endpoint requires current preview access to the Active Capture and its retained primary JPEG. Viewers can use it with JPEG export disabled.
A missing, changed or withdrawn JPEG returns `404`. A busy service returns `503` with `errorCode` set to `DEPENDENCY_UNAVAILABLE`. A rendering failure returns the same code after the Server reconfirms access. The client can keep the authorized overview visible and retry focus detail.
Focus responses use `private, no-store` and each PNG is capped at 5 MiB.

The Server resolves the current primary JPEG from PostgreSQL and sends only its committed bytes to private Imaginary.
It uses `/thumbnail` with one limiting edge in display orientation to generate grid and detail WebP previews, including the 4,096-pixel overview. Focus uses `/extract` for each requested region. Both share the configured generation limit.
Set `ShutterSpool:Preview:ImaginaryUrl` to the private service URL. Each workspace fixes its cache at `<workspace-storage-root>/previews` inside its assigned allocation; a deployment-level cache path does not override that boundary. Cache files are disposable; deleting them regenerates derivatives while the JPEG original remains. Keep the cache root writable only by the Server. Imaginary needs neither a spool mount nor remote URL fetching.
Within each workspace, interactive preview reads, prewarming and focus crops share one slot. Requests wait up to `GenerationQueueTimeoutSeconds` for that slot before acquiring an original-file lock, so queued preview work leaves PostgreSQL connections available.
Preview reads and prewarming confirm both the primary JPEG and original availability using the PostgreSQL session that holds the original-file lock.
After upgrading to this renderer, older grid and detail derivatives stay out of use. The Server generates new derivatives on request or through pending prewarm work.

`ShutterSpool:Preview:PrewarmMode` defaults to `GridOnly`. `Off` leaves generation to authorized requests; `GridOnly` prepares the grid after a primary JPEG is grouped; `Full` prepares grid and detail. PostgreSQL holds pending work and retry leases so Server restarts and Imaginary outages do not lose prewarming. Invalid JPEG input stops background retries; temporary failures back off. An authorized request still generates a missing derivative on demand.

Set `ShutterSpool:Preview:GridWidth`, `GridHeight`, `DetailWidth`, and `DetailHeight` to change the WebP maximum dimensions. Defaults are 480×480 and 2048×2048; each dimension must be 64–4096 pixels. JPEG input is capped at 64 MiB and 60 megapixels, and WebP output at 4 MiB. `MaxConcurrentGenerations` defaults to 32 per Server replica (valid range 1–128); `GenerationQueueTimeoutSeconds` and `GenerationTimeoutSeconds` default to 60 and 90 (valid range 1–600). The AppHost exposes corresponding parameters and separate Imaginary throttle, CPU and HTTP-timeout parameters. Preview faults never change Capture or Asset state.

## Private Capture downloads

`GET /media/captures/{captureId}/downloads/{choice}` checks current workspace access and Active Capture availability for every file. `HEAD` checks the same selection and reports the authorized attachment name, plus the byte length for an original. GET opens the committed original under its shared lock. At admission, the Server rechecks permission and availability after waiting for generation capacity or the shared original lock.

Owners, Administrators and Curators can request `default-jpeg`, `hq-jpeg` and `original-jpeg`. Viewers can request those choices for visible Captures when the [workspace setting](../../docs/workspaces.md#allow-viewer-jpeg-downloads-and-sharing) allows it. The `asset` choice requires an `assetId` and Owner or Administrator authority.

Each Server replica allows one active download request per workspace and four total. A full slot returns `429` with `Retry-After`. A ten-minute deadline covers opening and sending, and disconnecting releases the slot. Default and HQ JPEGs share Imaginary admission, input and generation limits with previews. They are generated on demand, with a separate 32 MiB JPEG output cap.

## Capture inbox and live updates

Gallery slideshow reads can pass `startAt=<Capture ID>` on the first inbox page to begin inclusively at a matching Active Capture.
If that Capture does not match the authorized query, paging starts at the first match instead.
Use the returned cursor for subsequent pages; `startAt` and `cursor` together are rejected.
This keeps slideshow startup bounded without a persisted playlist or an up-front enumeration of the Gallery.

The authorized `/management/sources/{id}/display` route uses a local HybridCache for a bounded, non-secret Source projection (30-second absolute expiry, at most 256 identities and 4 KiB payloads). Successful Source mutations invalidate after commit. Configuration editor reads and workflow decisions remain PostgreSQL-authoritative.


Capture reads support inclusive signed-rating intervals (`rating`/`ratingMaximum`) and a label union (`labels`, including `None`)
to the existing filter-bound Capture cursor. `/management/tags?q=...` returns at most twelve case-insensitive
substring suggestions for nonempty queries up to 64 characters. `/management/destinations/{id}/work` pages
delivery history by immutable creation time/ID with an optional exact `state` filter; rows include Capture identity.
These reads use existing management/media authorization and Application ports. Released read-only behavior is
a web-workspace restriction; the existing server's versioned current-curation policy remains intact.

`GET /management/captures?limit=30&cursor=...` returns at most 100 authorized grouped Captures, newest first by default. Optional `oldestFirst=true` reverses immutable first-acceptance timestamp/ID ordering before paging; cursors bind both direction and filters. Ungrouped Assets are never shown as Captures. `GET /management/captures/{id}` combines authorized curation, variant identities, the current JPEG preview Asset ID and compact delivery summaries. Raw decisions, deliveries, explicit actions and attempts have separate administrative history routes; decision and delivery rows include nullable destination display names, including archived configurations. Curator/Viewer clients use the safe delivery summary described above. Inbox responses contain no original paths, hashes or bytes; authorized preview endpoints remain the only browsing media reads.

`GET /auth/config` exposes the public web OIDC `authority`, `clientId` and `audience` settings. When `ShutterSpool:Security:MobileOrigin` is configured, it also returns `mobile.clientId` for the public native client. Configure the exact canonical HTTPS app origin, including a non-default port. Native tokens must carry that origin as their sole audience. See [Android sign-in with bundled Keycloak](../../deploy/README.md#android-sign-in-with-bundled-keycloak). Set `ShutterSpool:Security:ClientId` for a non-default public client. Configure exact browser origins in `ShutterSpool:Security:AllowedOrigins` when the SPA is cross-origin; same-origin needs no entry. HTTP origins are accepted only for loopback development. `/live/changes` is the authorized SignalR hub; bearer query authentication is accepted on its transport and negotiate paths only. It closes when the token expires and rechecks current access every 30 seconds. Browser origins must match the request origin or the configured exact list. Administrative hub hints carry scoped Capture/Asset IDs and change kinds; Curator/Viewer connections receive content-free `resyncRequired` hints and reread authorized HTTP state. Missing or dropped hints do not alter PostgreSQL workflow state.

`GET /management/sources/authentication-observations?sourceIds=<guid>` reads outcomes for 1–100 distinct Sources. It returns only Source identity, generic outcome, time and a persisted monotonic version; a missing item means no saved outcome, not proof that authentication never occurred. Camera auth queues observations outside its response path. A bounded in-process worker coalesces per Source, commits PostgreSQL state, then emits `sourceAuthenticationChanged`; overflow or write failure marks current coverage incomplete. A verified secret rejected because ingress is disabled or the trusted legacy-FTPS route is not enabled for that Source may be attributed. Unknown or wrong-secret failures never select a Source. The durable row is deleted with its Source.

The Server excludes hub requests from OpenTelemetry HTTP spans because SignalR's standard WebSocket/fallback transports may carry the bearer in `access_token` query parameters. ASP.NET hosting and SignalR request URL logs remain at Warning or higher; do not enable full connection URL logging in the Server or reverse proxy.

Management Source/Destination DELETE accepts `expectedRevision` and returns `outcome: deleted | archived`.
Only configurations without related media/work/history are removed; referenced rows archive and retain readable
history while leaving active lists. Archive uses existing ingress/routing fences and never deletes original/provider
files. Capture reads accept repeated `sourceIds` (max 30) and `workflows` (Waiting/Held/Released/Attention, max four),
OR within a dimension and AND across dimensions before paging, with normalized filter-bound cursors.
Inbox Assets expose available camera make/model; detail exposes byte size for routing-fact inspection.

## Collections API

Use the [Collection guide](../../docs/collections.md) for the photographer's workflow and naming/routing consequences.
Collection reads apply current membership and media scope. Creation, rename and deletion require Owner or Administrator authority; moving Captures to existing Collections also permits Curators under the existing lifecycle guards. Source credentials grant no access.
The emitted OpenAPI document owns exhaustive request/response schemas.

| Operation | HTTP contract |
| --- | --- |
| Search/read | `GET /management/collections?q=...&limit=30&cursor=...`; `GET /management/collections/{id}` |
| Create | `POST /management/collections` with `{ name }` |
| Rename | `PUT /management/collections/{id}` with `{ expectedRevision, name }` |
| Delete unused Collection | `DELETE /management/collections/{id}?expectedRevision=...` |
| Move one Active Capture | `PUT /management/captures/{id}/collection` with `{ expectedRevision, collectionId }` |
| Move explicit selection | `POST /management/captures/collection-moves` with `{ targetCollectionId, items: [{ captureId, expectedRevision }] }` |

Collection search accepts at most 128 characters, defaults to 30 results and permits 1–100 per page; its cursor binds the normalized search.
Responses distinguish short `name` from full relative `path` and include a stable ID, revision, built-in flag and bounded advisory Source/Capture reference counts (1,001 denotes more than 1,000).
The built-in Collection is immutable. Rename/delete conflicts return authorized current state; deletion checks all references, including archived Sources and retained Capture records.
Source create/update accepts `collectionId`; creation defaults to `ShutterSpool`, and updates use the existing configuration revision.

Capture reads accept repeated exact `collectionIds` (maximum 30), OR within the dimension and AND with other filters before paging; cursors bind those IDs.
Inbox/detail expose `currentCollection`; detail separately exposes nullable `releasedCollection`, and routing history carries recorded Collection facts.
Null historical facts mean Collection was not recorded, rather than a historical default assignment.
Routing conditions accept `collectionName`/`collectionPath`; the multi-segment `{collectionPath}` token is folder-only.

Bulk moves require 1–100 distinct explicit IDs and nonnegative Capture revisions.
Results report `applied`, `conflict`, `notFound`, `notMovable` or `targetMissing` per Capture, with current state when available.
Malformed envelopes cause no writes; valid requests can partially commit, including before an infrastructure interruption.
Reread the requested Captures after an uncertain response and retry only unresolved items against reviewed revisions.
Collection operations preserve release/delivery history; moves remain independent from released-curation editing.

## Retention API

Read the [retention guide](../../docs/retention.md) for policy, lifetimes and the consequences of each action. This section maps those actions to HTTP.

Capture inbox and detail responses include the authoritative `retention` summary when available; inbox filtering accepts `favoritesOnly=true`. Owners can set a Capture Favorite with revision-checked `PUT /management/captures/{id}/favorite`, move an Active Capture to recoverable Trash with `POST /management/captures/{id}/trash`, restore through `POST /management/trash/{id}/restore`, and resume existing paused work through `POST /management/captures/{id}/resume`. The existing curation `POST /management/captures/{id}/restore` remains a separate policy action.

After all current members have been routed, an owner may record explicit unmatched intent with `POST /management/captures/{id}/no-delivery-intent` and `{ expectedRevision }`. The action is rejected if any matched decision or Delivery history exists, and a later matched intent clears the disposition in the same routing transaction.

`GET /management/trash?pageSize=30&cursor=...` uses stable keyset paging. `GET /management/retention/settings`, `POST /management/retention/settings/preview` and `PUT /management/retention/settings` expose revisioned policy, quota and preview-cache settings. `GET /management/retention/capacity` and `/management/retention/history?pageSize=30&cursor=...` report current bounded capacity and committed history. These routes use explicit Server DTOs generated from OpenAPI; Application records are not transport contracts.

The settings preview reports `accountingKnown`, `usedBytes` and `reservedBytes` from one capacity snapshot.
`proposedQuotaHeadroomBytes` subtracts usage and reservations from the proposed active quota; it can be negative, and is null when accounting is unknown or the proposed quota is inactive.
`overQuota` and `admissionBlocked` still describe the current saved configuration, independently of that proposed-limit comparison.

The retention summary carries policy revision, tier, deadlines, protection and pause reasons, variant byte lengths and states, and a server-observed interval timeline. When present, the timeline start comes from durable policy evidence, such as Asset acceptance, delivery confirmation, the first durable loss of Favorite qualification, or recorded Trash entry. Trash restore does not reinstate paused release/delivery work; Resume remains explicit.

## Delivery work

PostgreSQL holds due deliveries, attempts and renewable claims. The worker scans it even when a Valkey wakeup is missed or Valkey is unavailable. `ShutterSpool:DeliveryWorker:LeaseDurationSeconds`, `LeaseRenewalSeconds` and `ScanIntervalSeconds` default to 60, 15 and 2. The renewal interval must be shorter than the lease.
The [delivery boundary guide](../ShutterSpool.Infrastructure/README.md#destination-delivery-boundaries) maps the worker, adapter, filesystem operation and configuration service to their owners.

Workspace Owners and Administrators can page recorded deliveries with `GET /management/captures/{id}/deliveries`. Use `GET /management/captures/{id}/routing` to page routing decisions.

`ShutterSpool:Destinations:EnabledKinds` is the operator's list of available kinds (`local`, `webdav`).
No destination kinds are enabled unless explicitly configured.
`GET /management/destinations/capabilities` returns `enabledKinds` for the current workspace UI.
Disabling a kind retains saved configuration and history, but blocks creation, configuration, probes, delivery and reconciliation; it does not delete media or confirm uncertain work.
Apply deployment capability changes during stopped-writer maintenance.

Local and WebDAV adapters implement the same Application delivery port. Create a destination with `POST /management/destinations`, supplying `name` and `kind: "local"` (no secret is needed for local storage), then set `rootPath` with `PUT /management/destinations/{id}/local`. `GET` on that path reads the configured root; `POST /management/destinations/{id}/local/test` checks reachability, write permission and no-replace publication without changing delivery work. These endpoints require the management authorization above. A root is absolute and visible to the Server, must already exist and remain writable, and cannot change after that destination has delivery work.

`GET /management/destinations/local-folders?path=...` browses directories under the same management authorization.
Browsing and delivery stay within the pre-existing `<workspace-storage-root>/destinations` directory and its descendants; omitting `path` selects that directory, and traversal or symbolic-link/reparse-point escapes are rejected.
Paths are trimmed and accept surrounding double quotes. A child-directory listing contains at most 200 entries, omits hidden/system directories and symbolic links/reparse points, and reports `truncated` when more directories exist; enter a full path to browse another folder.
The response includes the current path, parent path and directory names/paths, never file listings or contents. Browsing is read-only: selecting a folder does not create it, save destination configuration or test writability.
The web interface uses **Save and test folder** to save the selected root and then test it; **Test saved settings** requires a saved folder with no unsaved folder edits.

For WebDAV, use `kind: "webdav"`. Send `PUT /management/destinations/{id}/webdav` with `expectedRevision`, an absolute HTTPS collection URL, and a username.
Supply a write-only password or app password when saving the first credential. Omit `password` or set it to `null` to retain the saved credential.
`GET` and successful `PUT` return the normalized collection URL, username, and `configurationRevision`.
Once delivery work exists, the collection URL and account are locked. You can still replace the password for the same account.

`POST /management/destinations/{id}/webdav/test` uses a saved configuration snapshot to perform a synthetic staged upload, no-overwrite MOVE, hash read-back, and occupied-target preservation check.
Compare the returned `testedConfigurationRevision` with the current `configurationRevision` to tell whether the result applies to the current settings.

For a new target, the adapter verifies the configured collection, creates missing target parents, and uploads to an attempt-specific staging object before publishing with `Overwrite: F`.
Completed publication acknowledgement, a usable stored SHA-256 and size receipt, and bounded streamed SHA-256 read-back provide distinct evidence.
An occupied target or uncertain outcome uses the stored receipt when usable and falls back to read-back when checksum evidence is unavailable.
A missing target during reconciliation remains ambiguous and blocks another automatic write.
See the [evidence and cleanup constraints](../ShutterSpool.Infrastructure/README.md#webdav-evidence-and-cleanup-constraints) and [tested WebDAV profile and limits](../ShutterSpool.Infrastructure/README.md#tested-webdav-profile).

Use a host-managed root with no untrusted concurrent writers and no nested mounts below it. Configuration places a small `.shutterspool-{destinationId}.root` marker in the root; retain it with the mount. If the marker disappears, writes and reconciliation stay ambiguous until the same mounted contents return or an operator resolves the mount. The adapter stages each attempt beside its final target, verifies the original's size and SHA-256, requires a tested no-replace hard link on the target filesystem, and confirms by read-back. It never overwrites an occupied target. A matching occupied file confirms; a different or unverifiable file requires correction and an explicit Retry. Hard-link support is checked on the actual target directory, so a mount that cannot provide it is unsupported. Local read-back proves bytes visible through the mount at verification time, subject to the mount's own power-loss guarantees.

Controlled checks exercised local Windows NTFS, Windows loopback SMB (`\\localhost\C$`), Linux ext4 and a 4 MiB Linux tmpfs. The tmpfs check covered full capacity and moving the mount away and back; a Unix permission check covered an unwritable root. These observations do not establish compatibility with an external NAS. Verify the no-replace and recovery behavior on each deployment mount before using it for originals.

Private WebDAV targets require an explicit operator CIDR exception in `ShutterSpool:Destinations:WebDavEgress:AllowedPrivateNetworks`.
The default blocks private/local and special-use addresses. DNS is resolved and checked for every new connection.
The socket connects to an approved address while normal TLS validation authenticates the original hostname.
Connection tests and delivery share these restrictions. HTTP redirects, environment proxies and cookies are disabled.
For a self-hosted internal Nextcloud server, allow only its required network/address; a tenant cannot add this exception.

## Camera ingress

Enable `ShutterSpool:CameraIngress:Enabled` when at least one deployment profile is active, as described in the [AppHost guide](../ShutterSpool.AppHost/README.md#camera-ingress). Configure `CallbackKey` as a separate secret of at least 32 characters. For the default transport, configure `CallbackBaseUrl` as an edge-reachable private HTTPS URL ending in `/internal/camera`. `CallbackCertificatePath` points to the dedicated Server PEM bundle, including its key. `InternalPort` is the private listener port. It binds to loopback by default. Compose opts into all container interfaces with `InternalListenOnAllInterfaces` and leaves the port unpublished. The main listener denies internal callbacks, and the private listener denies management, media and web routes. Diagnostics and telemetry omit callback bodies, filenames, credentials and private paths. Each profile has independent `Enabled`, `ControlPort` and (for FTPS) `CaRootPath` settings. All profiles advertise the common `Hostname`.

Defaults are `MaximumUploadBytes=536870912` (512 MiB), `MaximumConcurrentTransfers=16`, `MaximumSessionsPerSource=2`, `UploadBandwidthKiBPerSecond=8192` and `TransferTimeoutSeconds=600`. `MaximumSessionsPerSource` is enforced independently by each enabled SFTPGo edge; a Source authenticates only through its selected profile. `MaximumConcurrentTransfers` is enforced by the central PostgreSQL admission path and remains shared across edges. Pre-upload admission checks the one-copy spool capacity envelope for the configured concurrency; an admitted transfer continues while writes remain possible. Set the payload reserve through `ShutterSpool:Spool:ReservedBytes` or `ReservedPercent` (bytes wins). Each edge's separate bounded pipe buffer is configured by AppHost. Set finite limits to match the host; configuration errors fail startup.

Create a Source with explicit `sourceType: "CameraFtpUpload"` and `connectionProfile: "ModernFtps"`, `"LegacyFtps"` or `"PlainFtpLan"` in the authorized `POST /management/sources` API. Requests missing either field or containing obsolete fields are rejected. `GET /management/source-capabilities` reports configured profiles and CA setup state. FTPS CA downloads use `/management/source-capabilities/{profile}/ca-root`; only public PEM is returned. Source configuration responses expose the selected type and profile. Creating or switching to a profile requires it to be enabled in deployment settings; an unchanged unavailable profile may be retained while editing general Source settings. A type/profile change increments `CredentialGeneration`, invalidating prior logins for new uploads. Trusted routes select the profile (`/internal/camera/auth`, `/legacy-auth` and `/plain-auth`), and auth, pre-upload admission and PostgreSQL recheck it; the camera cannot choose its own profile. All profiles use the same one-time username/secret.

The one-time username/secret provision an edge at authenticated login without using the SFTPGo console. `PUT /management/sources/{id}/ingress` with `{"expectedRevision":<current configRevision>,"enabled":false}` suspends new logins/uploads; `true` re-enables ingress. Regeneration and suspension advance the credential generation and invalidate old sessions for new uploads. A transfer admitted before that change may finish; existing curation/delivery work continues. `GET /management/ingress/transfers` returns authorized redacted transfer IDs, states, Asset IDs and failure reasons.

SFTPGo uses authenticated `POST /internal/camera/auth` and `/hook`, plus per-login HTTPFs endpoints.
HTTPFs accepts complete/truncating uploads without download/delete/rename/link operations.
The [acceptance sequence](../../docs/core-workflow.md#1-accept-responsibility-before-saying-success) explains byte receipt versus Asset commit; the [Infrastructure reference](../ShutterSpool.Infrastructure/README.md#camera-ingress-receive-and-recovery) owns recovery details.
Preserve uncertain bytes and consult transfer status before operator cleanup; original removal follows the [retention policy](../../docs/retention.md).

### Mesh-managed camera callbacks

The default `CallbackTransport` is `ApplicationHttps`, which Aspire and the packaged Compose deployment use. Custom deployments that already run a service mesh can explicitly set `ShutterSpool__CameraIngress__CallbackTransport=MeshMtls`. Set the following Server options for that deployment.

| Option | Value |
| --- | --- |
| `CallbackBaseUrl` | The private mesh service URL ending in `/internal/camera`, for example `http://shutterspool-camera.ingest.svc.cluster.local:8081/internal/camera`. Server uses it to construct the HTTPFs endpoint. |
| `InternalPort` | The dedicated port on which Server accepts a local connection from the mesh proxy, for example `8081`. |
| `InternalListenOnAllInterfaces` | Leave unset or set to `false`. |
| `CallbackCertificatePath` | Leave unset. The mesh issues and rotates the transport identities. |
| `CallbackKey` | Supply the existing shared callback secret to Server and SFTPGo. |

Start the [pinned SFTPGo image](../../deploy/images/compose.yaml) directly with `sftpgo serve --log-file-path /dev/null --log-level error`. The [Compose entrypoint](../../deploy/package/edge-entrypoint.sh) requires a callback CA file at startup for every camera profile. Use the mesh's trust configuration for callbacks and provision and validate camera-facing FTPS certificates separately.

Configure each SFTPGo service's `SFTPGO_DATA_PROVIDER__EXTERNAL_AUTH_HOOK` with that same base URL plus `/auth`, `/legacy-auth`, or `/plain-auth` for its profile. Set `SFTPGO_COMMON__ACTIONS__HOOK` to the base URL plus `/hook`, `SFTPGO_COMMON__ACTIONS__EXECUTE_ON=pre-upload,upload` and `SFTPGO_COMMON__ACTIONS__EXECUTE_SYNC=upload`. Set `SFTPGO_HTTP__HEADERS__0__KEY=X-API-KEY` and inject `SFTPGO_HTTP__HEADERS__0__VALUE` from the deployment's callback key secret.

Enroll Server and every enabled SFTPGo service in the mesh. Require strict mTLS on the callback workload port. Set its authorization policy so that only the dedicated SFTPGo workload identities can reach it, including when broader allow rules apply. Apply this restriction specifically to the callback port. Forward authorized traffic from the Server's attached proxy to `127.0.0.1` on `InternalPort`. Keep the callback service internal to the mesh and out of public ingress. Server accepts callbacks on that port only if the local connection is loopback and the callback key is valid. The mesh supplies mTLS between workloads and the proxy forwards HTTP on the final loopback hop. An Istio sidecar can forward to loopback using its ingress `defaultEndpoint`. [Istio sidecar configuration](https://istio.io/latest/docs/reference/config/networking/sidecar/) · [Strict mTLS](https://istio.io/latest/docs/reference/config/security/peer_authentication/) · [Authorization policy](https://istio.io/latest/docs/reference/config/security/authorization-policy/)

Before enabling camera traffic, verify that each enabled SFTPGo profile can authenticate and upload over the mesh, that the mesh blocks both an unauthorized meshed workload and a plaintext connection from outside the mesh, and that the callback is inaccessible via public ingress. Browser HTTPS and camera-facing FTPS keep their own certificates. Live mesh qualification is pending.

## HTTP and composition boundaries

HTTP DTOs stay beside their endpoints, with explicit Application mappings. Use the emitted OpenAPI document for exhaustive schemas; the [extension recipes](../../docs/architecture/system-boundaries.md#extension-recipes) explain how to add an operation.

Destination creation accepts implemented kinds `local` and `webdav`; an optional write-only `secret` is encrypted separately and never returned. WebDAV connection credentials are configured and replaced through its dedicated write-only endpoint. Source secrets are returned only on creation/regeneration. Error responses use redacted Problem Details; stale curation/action conflicts include authorized current state. Clients should regenerate from the current OpenAPI document, not serialize Domain or Application records directly.

Provision fresh workspace/control databases and empty allocated roots at separate locations.
Preserve previous databases and storage with their keys, configuration and identity-provider state.
Follow [development workspace setup](../ShutterSpool.AppHost/README.md#development-workspace) or the [packaged fresh-setup instructions](../../deploy/operations/README.md#moving-from-an-older-pre-alpha-installation).
Startup rejects incompatible state before recovery; it does not convert or delete existing data.
