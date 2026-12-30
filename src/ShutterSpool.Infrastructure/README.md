# ShutterSpool.Infrastructure

Infrastructure implements Application ports for PostgreSQL, the spool, media tools, caches and destination providers. EF entities, contexts and provider clients stay internal. Use the [project dependency view](../../docs/site/content/develop/architecture.md#where-may-server-reference-infrastructure) and the [Integration test commands](../../tests/README.md#net-suites) when changing an adapter.

## Service registration and startup

`InfrastructureServices` registers adapters. The control registry selects ready workspaces; requests and workers bind one workspace before resolving tenant data and using its runtime connection. `WorkspaceStartup` freezes validated inventory and obtains storage writer leases before schema, storage and key checks, restore reconciliation and ingest recovery. Database or storage target changes need stopped writers and a restart. Follow the [workspace provisioning procedure](../../deploy/operations/README.md#workspace-provisioning) for operator changes.

## Workspace authority

The [operations dashboard](../../deploy/operations/README.md#operations-dashboard) reads registry and tenant aggregates through `OperationsInventory`. It validates tenant identity before reading counts and uses cached quota observations without touching originals. Dashboard provisioning uses the same workspace maintenance transaction and initial Owner proof as command-line setup.

`EfAccessGrantStore` owns authoritative grants, Viewer visibility and audit. Membership and Viewer-policy changes recheck authority under the tenant access-change lock and commit with safeguards and audit together. Media queries apply Viewer policy before filters, counts and paging. The [workspace access view](../../docs/site/content/develop/architecture.md#when-may-a-protected-read-return-media) traces the request boundary. For invitation email and native privileges follow [operator enrollment setup](../../deploy/operations/README.md#configure-the-enrollment-service).

## Retention persistence and cleanup

Cleanup uses a bounded PostgreSQL lease and rechecks candidates under the workflow locks. Trash is a recoverable state and does not reclaim physical bytes. Removal acquires the exact original-use fence, validates filesystem custody and records physical progress. An expired lease cannot establish completed I/O. See [retention and erasure](../../docs/site/content/develop/architecture.md#when-may-a-worker-remove-an-original) and [maintenance and recovery](../../deploy/operations/README.md#supported-recovery-boundary).

## Durable ingest

Use the [acceptance and recovery view](../../docs/site/content/develop/architecture.md#what-does-a-successful-camera-upload-reply-acknowledge) for the camera-facing sequence. PostgreSQL owns acceptance; a file's location alone does not establish it.

| Operation state | Meaning |
| --- | --- |
| `Receiving` | Journal exists; bytes may be incomplete or unverified. |
| `Promoted` | Final key, size and digest are journaled; publication is pending. |
| `Committed` | The journal and accepted Asset were committed together; the source can be acknowledged. |
| `Quarantined` | Recovery could not prove custody; retain the bytes and inspect the reason. |

Camera ingress writes once to a generated `spool/` key with a bounded buffer and incremental digest, and flushes before recording receipt. The separately tested `IngestService.AcceptAsync` has no current transport caller. That path writes a partial under `incoming/` before copying to `spool/`, and preserves the partial for recovery. Key discovery and matching journal/hash or verified partial evidence can support recovery; an isolated partial does not prove completion. Interrupted moves can leave a reason sidecar or an untracked quarantined file. Quarantine never grants deletion authority.

## Camera ingress receive and recovery

`EfCameraIngressStore` owns serialized admission and callback correlation. The trusted route selects the profile, and admission rechecks current credential generation and profile availability. Already admitted transfers can finish after profile withdrawal. Camera paths supply provenance; neither edge writes the spool.

Recovery can publish a verified receive only with matching successful source correlation. Generic ingest recovery skips camera receive-only operations. Preserve database and spool together. Failed edge cleanup cannot delete uncertain receive bytes or authoritative originals.

## Background metadata

Metadata is extracted asynchronously from the committed stream. Unsupported media or failed extraction must reach a terminal outcome so grouping can proceed. It never delays durable acceptance.

## Capture grouping

Grouping uses trustworthy embedded time, camera identity and variant evidence from PostgreSQL without reopening the original. A conflict or uncertain match leaves independent Assets intact. Existing memberships and delivery history are not automatically rewritten.

## Capture previews

Preview adapters resolve the current primary JPEG and derive into disposable cache storage. Keep cache identity tied to the Asset, profile and dimensions. Durable prewarm work does not establish that a preview is ready; read only valid output for the current identity.

An authorized cache hit does not acquire the original's database lock. A miss waits for workspace and Imaginary capacity, then rechecks the source and the cache before opening the original. Check the source again before publishing generated bytes. Privacy erasure drains active preview use before removing derivatives.

Disk readers can overlap publication and reclamation. Cache writers validate WebP output and publish by atomic rename. Publication and eviction coordinate per cache entry, including quota accounting. On startup, the workspace writer removes any stage recorded for an interrupted preview publication and releases its reservation if the final file is absent. The bounded transfer-status check observes the WebP header. A media read validates the complete entry and can miss after eviction.

## Destination delivery boundaries

PostgreSQL owns claims and completion. Provider adapters publish and report exactly what they proved. Use [release and delivery](../../docs/site/content/develop/architecture.md#what-survives-an-uncertain-destination-write) for the worker and retry boundary.

Keep local delivery within the pre-existing workspace `destinations` root and reject traversal, links and reparse escapes. WebDAV requires HTTPS with normal certificate validation, no redirect/proxy fallback and destination address validation on each connection. Private addresses require an explicit deployment-controlled egress exception. Retain the recorded collection/account identity and encrypted write-only credentials.

### WebDAV evidence and cleanup constraints

Distinguish a completed write acknowledgement, a provider receipt with matching size and SHA-256, and independent complete read-back. A client-supplied checksum in a receipt is still provider evidence. Pending acceptance, filenames, ETags, partial replies and size alone do not prove completion. A mismatching target is a conflict; inconclusive reconciliation blocks automatic rewrites.

Probe cleanup requires verified synthetic bytes and a matching strong ETag for conditional deletion. Identify owned staging resources and ensure their provider operations have finished before any cleanup. Preserve final delivery targets and unverifiable resources.

### Tested WebDAV profile

Controlled checks used Nextcloud **31.0.9** behind nginx **1.28.0-alpine** with loopback HTTPS and normal certificate validation. Nextcloud used SQLite and a dedicated Linux Docker Desktop volume. nginx allowed 128 MiB with request buffering disabled and two-second connect and 120-second read limits. The largest original actually exercised was 16 MiB. The checks covered nested/Unicode paths, byte equality, conflict preservation, outage/restart and lost-MOVE checksum recovery. See the [controlled test procedure](../../tests/README.md#controlled-nextcloud-delivery-checks). Other providers, payload limits and power-loss durability need separate evidence.

## Persistence and bounded reads

The tenant context owns one workspace schema. Normal startup requires a supported schema and matching storage; use explicit maintenance commands for migration. Unknown or unversioned nonempty data must not be reinitialized. Follow the [persistence reference](../../docs/architecture/persistence.md) for fences and transaction order. Keep Capture pages and delivery evidence bounded and preserve history when referenced configuration is archived.

## Suppression evidence and supported restore

Suppression evidence uses the workspace credential-protection key or its inherited deployment key. Restore requires the matching key, the current independent snapshot identity and the complete authenticated evidence package outside the backup. The [operator recovery procedure](../../deploy/operations/README.md#supported-recovery-boundary) owns the startup gate and stop conditions. `PrivacyErasureSuppressionPersistence` validates the full package before reconciliation. Startup stays fenced while relevant erasure work is pending or preservation is unresolved.

### Independent recovery checkpoint

Follow the [operator recovery procedure](../../deploy/operations/README.md#supported-recovery-boundary) to keep writer and traffic admission fenced while the independent authority verifies data and access revisions. The checkpoint reserves before a local access or erasure change commits. An uncertain outcome or missing storage marker requires the stopped-writer `--workspace-reconcile-checkpoints` procedure and authority confirmation before exposure.
