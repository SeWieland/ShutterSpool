# ShutterSpool.Server

Server hosts the management API, private media, static Web client, camera callbacks and workflow workers. [Api](Api) owns endpoint-local DTOs, [Hosting](Hosting) schedules work, and [Security](Security) enforces access. Only [Composition](Composition) references Infrastructure.

## Build and generated contracts

The [optional operations dashboard](../../deploy/operations/README.md#operations-dashboard) runs with `--operations`. Its [static Nuxt client](../ShutterSpool.Operations.Web/README.md), API and operator sign-in use a separate listener and process. The maintenance-only `--workspace-window <name>` mode exposes one prepared slot through a private Unix socket. Neither mode starts participant APIs or workers.

Build from the root using the [contributor commands](../../CONTRIBUTING.md). The build emits separate OpenAPI documents. After a contract change, regenerate the affected [participant client](../ShutterSpool.Web/README.md) or [operations client](../ShutterSpool.Operations.Web/README.md). Only the participant app is served from `wwwroot`.

## Local security configuration

Configure the HTTPS OIDC authority and API audience under `ShutterSpool:Security`. Add exact origins to `AllowedOrigins` for cross-origin Web clients. Native tokens require the configured canonical HTTPS `MobileOrigin` as their sole audience. [Android sign-in](../../deploy/README.md#android-sign-in-with-bundled-keycloak)

Keep the persistent base64-encoded 32-byte `ShutterSpool:Security:EncryptionKey` outside PostgreSQL. Restore the matching key, including any independently enrolled workspace key, with the database. Startup checks the retained key marker before traffic. Keep private environment files and proxy trust settings with the [package configuration](../../deploy/operations/README.md#configure-once). Set `ShutterSpool:ForwardedHeaders:KnownNetworks:0` to the trusted proxy CIDR for forwarded headers. [Supported recovery boundary](../../deploy/operations/README.md#supported-recovery-boundary)

## Workspace permissions and membership

[Workspace access](../../docs/site/content/develop/architecture.md#when-may-a-protected-read-return-media) describes the read boundary. [WorkspaceAccessEndpoints](Api/Workspaces/WorkspaceAccessEndpoints.cs) enforces named operation policies. Access mutations require an operation identity and expected revision. Reuse the same identity and inputs for uncertain results. A role-based denial leaves existing membership intact. The last active Owner cannot leave or be demoted or removed.

## Workspace invitations

[Invitation endpoints](Api/Workspaces/WorkspaceInvitationEndpoints.cs) separate recipient discovery and acceptance from member administration. Check saved offer state and setup-mail status independently. A verified recipient must explicitly join the bound workspace. Follow the [enrollment configuration](../../deploy/operations/README.md#configure-the-enrollment-service) and [invitation consistency rules](../../docs/architecture/authentication-and-authorization.md#invited-membership).

## Workspace configuration

Provision the control database and each tenant database, runtime/migration credentials and fixed storage allocation using [workspace provisioning](../../deploy/operations/README.md#workspace-provisioning). Startup verifies database, storage and key identities. A change to a fixed mapping needs stopped-writer maintenance and restart. Connection names are `shutterspool-control`, `Workspaces:<name>:Runtime` and optional `valkey`. Maintenance also needs `shutterspool-control-migration` and `Workspaces:<name>:Migration`.

### Request and worker scope

Management requests use `X-ShutterSpool-Workspace`. Only live transport accepts the equivalent `workspace` query parameter. A missing, conflicting or unavailable selector fails closed. Each worker pass binds a fresh tenant context. See [workspace selection](../../docs/architecture/authentication-and-authorization.md#workspace-selection).

### Camera request scope

[Camera and management requests](../../docs/site/content/develop/architecture.md#where-do-camera-and-management-requests-enter) traces the guards in [WorkspaceIngressMiddleware](Security/WorkspaceIngressMiddleware.cs). Unknown routes and untrusted callbacks fail before tenant scope is bound.

## Camera credentials

`ShutterSpool:CameraCredentials:MinimumPasswordLength` defaults to 12, range 1–128. A lower value deliberately weakens subsequent provisioning. Existing passwords remain valid. Generated passwords appear once, and custom passwords remain write-only. After an uncertain change, reread Source configuration before replacing a lost password. Replacement affects new transfers on every device sharing the Source. Already admitted transfers retain their completion guarantees. [Source endpoints](Api/Sources/SourceEndpoints.cs) · [Credential handling](../../docs/site/content/develop/architecture.md#which-secret-can-be-recovered)

## Private Capture previews

Every availability or ETag check requires current workspace access. Specify `sourceAssetId` to bind pixels to the expected primary JPEG. A changed or withdrawn source returns 404. Hide the bound preview on `preview-access-unverified`. A 403 carrying `X-ShutterSpool-Access-Denial: membership-revoked` confirms loss of workspace access. Other 403 responses can deny only the requested operation.

Cached responses use the source admitted at the start of the request. The next request resolves current visibility and source identity. Newly generated previews and focus crops also recheck access before responding.

[PreviewEndpoint](Api/Previews/PreviewEndpoint.cs) serves grid/detail WebP. [FocusPreviewEndpoint](Api/Previews/FocusPreviewEndpoint.cs) requires the primary JPEG ID and display-oriented coordinates from 0 to 10,000. It returns a metadata-stripped PNG crop. Private Imaginary receives selected bytes and requires no spool mount. [Preview storage and generation](../ShutterSpool.Infrastructure/README.md#capture-previews)

## Private Capture downloads

[Download admission](Api/Captures/CaptureDownloadEndpoint.cs) checks current permission and Active Capture availability after waiting for capacity or the original-file lock. Viewer JPEG downloads require workspace permission. Arbitrary Asset selection requires Owner or Administrator. A full slot returns 429 with `Retry-After`. [Download choices](../../docs/site/content/use/gallery.md#download-photographs)

## Capture inbox and live updates

[CaptureReadEndpoints](Api/Captures/CaptureReadEndpoints.cs) applies current visibility and filter-bound cursors. Administrative history stays separate from safe per-Asset delivery summaries. On the first page, `startAt` selects an inclusive Gallery starting point if visible. Pass only the returned cursor on subsequent pages.

The authorized `/live/changes` SignalR hub closes at token expiry and rechecks access every 30 seconds. Treat hints as a reason to reread authorized state. Reconnect and periodic reconciliation recover missed hints. After an uncertain mutation, reread before deciding whether to retry. [Live handlers](Api/Live)

## Collections API

[Collection endpoints](Api/Collections/CollectionEndpoints.cs) and [Capture move endpoints](Api/Captures/CaptureCollectionEndpoints.cs) separate Collection management from permitted curation moves. A valid bulk request can partially commit. Reread affected Captures and retry only unresolved items at reviewed revisions. [Collection workflow](../../docs/site/content/admin/collections.md)

## Retention API

Use the [retention guide](../../docs/site/content/admin/retention.md) for lifetimes and action consequences. [Capture retention endpoints](Api/Captures/CaptureRetentionEndpoints.cs) distinguish Trash Restore from curation Restore. [Settings preview](Api/Captures/RetentionSettingsEndpoints.cs) checks saved and proposed limits. Unknown accounting cannot prove headroom. [Privacy erasure endpoints](Api/Retention/PrivacyErasureEndpoints.cs) report separately confirmed progress per local surface.

## Delivery work

[Delivery endpoints](Api/Deliveries/DeliveryEndpoints.cs) expose recorded work and explicit actions. The worker scans PostgreSQL for due work. Set `ShutterSpool:DeliveryWorker:LeaseRenewalSeconds` below `LeaseDurationSeconds`. Configure allowed provider kinds in `ShutterSpool:Destinations:EnabledKinds`; new installations need explicit enablement.

Test each local destination against its actual mount. Keep its root marker and prevent untrusted writers. For internal WebDAV servers, only the operator can grant narrowly scoped network exceptions in `ShutterSpool:Destinations:WebDavEgress:AllowedPrivateNetworks`. Request and delivery use the same TLS and egress checks. [Provider write and reconciliation guarantees](../ShutterSpool.Infrastructure/README.md#destination-delivery-boundaries)

## Camera ingress

Set `ShutterSpool:CameraIngress:Enabled` and at least one profile. Use a separate `CallbackKey` of at least 32 characters. The default `ApplicationHttps` transport requires a private HTTPS callback base URL ending in `/internal/camera` and a dedicated Server PEM bundle. The main listener rejects internal callbacks. Keep the private port unpublished. Never include callback bodies, filenames, credentials or private paths in telemetry.

Set workspace defaults under `ShutterSpool:CameraIngress`. `DefaultUploadBytes` selects the initial file cap and falls back to `MaximumUploadBytes` (2 GiB by default, 512 MiB in Development). `InitialUploadBytes` selects the starting reservation (64 MiB by default). `MaximumConcurrentTransfers` and `MaximumSessionsPerSource` initialize the slot count within 1–128 (16 by default). These defaults apply when a workspace has no saved preferences. Previously saved file and slot preferences use the earlier 64 MiB starting reservation until edited.

AppHost supplies an `EdgeTransferCeiling` based on the per-host connection ceiling and the smallest enabled passive range, including in the generated Compose package. The edge ceiling and workspace capacity bound the effective selections. Custom deployments should set `EdgeTransferCeiling` to the smallest effective camera edge connection capacity, up to 128. Server uses 16 if the edge ceiling is absent.

Workspace administrators can change all three selections under **Settings → Storage**. Each enabled edge applies the effective slot count as the session ceiling for a Source. Idle sessions take no upload slot. The starting grant is bounded by the selected start size, file cap and 100 MiB. The server limits slots to the number of these grants that fit in the starting reservation budget, which is the gap above the cleanup threshold with automatic cleanup or the storage limit otherwise. Each admission and subsequent growth in increments of up to 64 MiB still checks live storage. Suspension or credential replacement blocks new work from previous sessions. Inspect transfer status and preserve uncertain bytes. [Camera edge configuration](../ShutterSpool.AppHost/README.md#camera-ingress) · [Receive and recovery states](../ShutterSpool.Infrastructure/README.md#camera-ingress-receive-and-recovery)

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

Map endpoint-local DTOs to Application inputs explicitly. Use the generated OpenAPI document for schemas and [extension recipes](../../docs/architecture/system-boundaries.md#extension-recipes) for boundary checks. Stale revision conflicts return authorized redacted current state. Application and persistence types stay off the wire.
