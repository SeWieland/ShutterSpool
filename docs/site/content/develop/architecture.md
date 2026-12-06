---
title: Architecture
description: Find project boundaries and trace access, acceptance, delivery and removal decisions.
---

## Project dependencies

Web calls Server over HTTP through its generated client. Within the .NET projects, Server calls Application use cases. Only Server’s Composition code may reference Infrastructure, which implements the Application ports. Application and Infrastructure both use Domain policies. Domain stands alone.

![Web calls Server over HTTP. Among the .NET project references, only Composition connects Server to Infrastructure.](../../public/media/architecture/dependencies.png)

[Open the full-size project dependencies view](../../public/media/architecture/dependencies.png)

## Camera and management requests

A camera connects to its FTP or FTPS edge. Server uses the control registry to find the workspace for a camera username or opaque handle. This lookup requires a keyed callback on the private listener. The workspace checks the Source credential before admitting the transfer. An upload already admitted there can finish after its password changes.

A browser sends its workspace selection and bearer token over management HTTP. Both paths stop if Server cannot identify the intended workspace.

![Camera FTP or FTPS and management HTTP enter Server on distinct trust paths.](../../public/media/architecture/index.png)

[Open the full-size ingress and management view](../../public/media/architecture/index.png)

## Acceptance and recovery

A successful upload reply means ShutterSpool can recover the received bytes and their Asset record together. Before replying, ShutterSpool matches the stored byte receipt to a recorded successful protocol event for that transfer. After an interruption, recovery checks the stored evidence and keeps unconfirmed bytes private or in quarantine.

Repeating a completion callback returns the recorded outcome. Sending the file again creates another Asset. A camera can end the stream cleanly before it sends the entire file. In that case even a successful reply can refer to a truncated original. [Camera transfer limits](../../../camera-compatibility.md#sony-α7c-ftp-settings-and-retransfers)

![Camera acceptance branches on durable byte and protocol evidence before acknowledgement.](../../public/media/architecture/ingest.png)

[Open the full-size camera acceptance view](../../public/media/architecture/ingest.png)

PostgreSQL keeps the workflow decisions and recovery evidence. The spool holds the originals. A worker that misses a Valkey wakeup finds its work on the next database scan. A lost preview can be rebuilt from an available original. Acceptance, delivery and removal depend on the durable records.

![Durable workflow and original storage alongside disposable wakeups and derivatives.](../../public/media/architecture/storage.png)

[Open the full-size storage authority view](../../public/media/architecture/storage.png)

## Release and delivery

A RAW and JPEG share curation when they form a unique match. Each keeps its own Asset identity. If the match is uncertain, the files stay separate. **Hold** pauses release. Releasing a Capture freezes its curation, routing inputs and Collection context.

Before calling the destination to write, the worker reads the original from the spool and checks its byte count and SHA-256 against the Asset record. If the read or either check fails, it records `ORIGINAL_UNAVAILABLE` and makes no destination write. A verified original goes to the recorded target outside the database transaction.

![The worker checks the original before writing. If a write has an uncertain outcome, it checks the recorded target.](../../public/media/architecture/delivery.png)

[Open the full-size delivery and reconciliation view](../../public/media/architecture/delivery.png)

| Situation | What the worker or operator can do |
| --- | --- |
| Local file at target | Verify its size and content by read-back. A mismatched or unverifiable target blocks automatic overwrite. |
| WebDAV publication | Record what WebDAV confirmed. A publication acknowledgement, a stored checksum and a read-back provide different evidence. A missing target after an uncertain write leaves the outcome open. |
| Unmatched route | Record the decision. An empty delivery set supplies no evidence for removal. |
| Retry requested | Retain the recorded target. Reevaluate is a separate explicit decision against current configuration. |

## Workspace access

A valid OIDC token identifies the person making the request. Before returning private media, Server checks current membership, permission and visibility in the selected workspace’s database. If any check fails or the database cannot confirm access, Server withholds the media. In a bulk request, each item committed separately needs its own check. An item already admitted can finish after access is revoked.

![Protected read branching on token validity, tenant scope and current permission.](../../public/media/architecture/access.png)

[Open the full-size workspace access view](../../public/media/architecture/access.png)

## Credential handling

ShutterSpool shows a generated Source password once. If you supply your own, you can set it but cannot read it back. Login checks a keyed verifier in fixed time. Replace a lost Source password.

Delivery needs the destination password, so ShutterSpool stores it encrypted with AES-GCM. Restore the matching persistent key along with the database or the worker cannot decrypt the credential.

![Source verification and destination decryption have distinct storage and runtime uses.](../../public/media/architecture/credentials.png)

[Open the full-size credential handling view](../../public/media/architecture/credentials.png)

## Retention and erasure

| Decision | Continue only when |
| --- | --- |
| Move a Capture to Trash automatically | Automatic removal is enabled, every available variant qualifies under its saved policy, and protections permit selection. Keep the whole Capture active if a sibling is protected. |
| Admit an upload under pressure | Reconciled capacity, reservations and the filesystem reserve allow it. Evict disposable cache and purge eligible Trash first. Moving Active media into Trash releases zero bytes. |
| Restore from Trash | The Capture is still in Trash and no purge has claimed any of its originals. A recorded purge claim blocks Restore even while the files remain on disk. [Restore a Capture from Trash](../use/index.md#restore-a-capture-from-trash) |
| Permanently remove originals | Exact removal authority exists, blocking protection is resolved and active use is fenced or reconciled. A worker lease expiring supplies no proof that I/O stopped. |
| Erase private data | A scoped, confirmed privacy request can revoke Gallery promises. Preservation holds still block it. Report completion separately for originals, temporary copies, derivatives and private metadata. Delivered copies and backups remain outside local erasure. |

![Fenced removal checks authority and protection before touching an exact object.](../../public/media/architecture/removal.png)

[Open the full-size removal and recovery view](../../public/media/architecture/removal.png)

Unavailable storage keeps removal pending. Only verified absence of an **already authorized exact object** can complete that removal. Unexpected absence is an incident. [Retention clocks and protections](../../../retention.md#default-lifetimes-and-clocks) · [Persistence and restore evidence](../../../architecture/persistence.md#privacy-erasure-and-restore-evidence)
