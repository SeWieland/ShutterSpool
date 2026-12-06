---
title: Architecture
description: Find project boundaries and trace access, acceptance, delivery and removal decisions.
---

## Project dependencies

Server calls Application through its use cases. Only Server’s Composition code may reference Infrastructure. Infrastructure implements Application ports and applies Domain policies. Web calls the generated HTTP contract. Domain depends on none of these projects.

![Compile-time dependencies with the Server-to-Infrastructure arrow labelled Composition only.](../../public/media/architecture/dependencies.png)

[Open the full-size project dependencies view](../../public/media/architecture/dependencies.png)

## Camera and management requests

An FTP or FTPS camera authenticates to its chosen edge profile. Only a trusted private callback listener and key may resolve its username or opaque handle through the control registry. The selected tenant checks the Source credential and admission. An exact durable admission can finish after a credential change. A browser supplies its own workspace selection and bearer token over management HTTP. Neither route may fall back to another tenant.

![Camera FTP or FTPS and management HTTP enter Server on distinct trust paths.](../../public/media/architecture/index.png)

[Open the full-size ingress and management view](../../public/media/architecture/index.png)

## Acceptance and recovery

After a success reply, the immutable bytes and their independent Asset record are jointly recoverable. A matching byte receipt and successful protocol event are required. If the process stops earlier, recovery reconciles durable evidence. Unproven bytes stay private or quarantined. Repeating the completion callback returns its recorded outcome. Retransmitting the file creates another Asset. A clean early EOF can still leave a truncated original. [Camera transfer limits](../../../camera-compatibility.md#sony-α7c-ftp-settings-and-retransfers)

![Camera acceptance branches on durable byte and protocol evidence before acknowledgement.](../../public/media/architecture/ingest.png)

[Open the full-size camera acceptance view](../../public/media/architecture/ingest.png)

PostgreSQL owns workflow decisions and recovery evidence. The spool owns originals. Losing a Valkey wakeup delays a scan, and losing a preview requires regeneration from an available original. Neither loss can undo acceptance or prove delivery or deletion.

![Durable workflow and original storage alongside disposable wakeups and derivatives.](../../public/media/architecture/storage.png)

[Open the full-size storage authority view](../../public/media/architecture/storage.png)

## Release and delivery

Grouping needs a unique match. A RAW and JPEG may share curation while each keeps its Asset identity. Ambiguous matches remain separate. Hold pauses release. Release freezes curation, routing inputs and Collection context. A worker writes to the recorded target outside the database transaction. A missed wakeup is recoverable by scanning PostgreSQL.

![Release, routing and provider publication with explicit reconciliation after an uncertain write.](../../public/media/architecture/delivery.png)

[Open the full-size delivery and reconciliation view](../../public/media/architecture/delivery.png)

| After interruption | What justifies progress |
| --- | --- |
| Local file at target | Verify its size and content by read-back. A mismatched or unverifiable target blocks automatic overwrite. |
| WebDAV publication | Record publication acknowledgement, stored checksum evidence or read-back distinctly. An absent target after an uncertain write stays ambiguous. |
| Unmatched route | Record the decision. An empty delivery set supplies no evidence for removal. |
| Retry requested | Retain the recorded target. Reevaluate is a separate explicit decision against current configuration. |

## Workspace access

A valid OIDC token identifies a person. The selected tenant’s PostgreSQL database must confirm current membership, operation permission and media visibility before Server returns private media. Invalid tokens, unavailable grants and invisible resources all withhold private data. Each independently committed bulk item needs fresh admission. Work already admitted may finish after revocation.

![Protected read branching on token validity, tenant scope and current permission.](../../public/media/architecture/access.png)

[Open the full-size workspace access view](../../public/media/architecture/access.png)

## Credential handling

A generated Source password is shown once. A custom password is write-only. Login compares the keyed verifier in fixed time. Lost Source passwords require replacement. Destination passwords are AES-GCM encrypted so a delivery operation can use them. Restore the matching persistent key with the database. A missing or mismatched key blocks access to the dependent secret.

![Source verification and destination decryption have distinct storage and runtime uses.](../../public/media/architecture/credentials.png)

[Open the full-size credential handling view](../../public/media/architecture/credentials.png)

## Retention and erasure

| Decision | Continue only when |
| --- | --- |
| Move a Capture to Trash automatically | Automatic removal is enabled, every available variant qualifies under its saved policy, and protections permit selection. Keep the whole Capture active if a sibling is protected. |
| Admit an upload under pressure | Reconciled capacity, reservations and the filesystem reserve allow it. Evict disposable cache and purge eligible Trash first. Moving Active media into Trash releases zero bytes. |
| Restore from Trash | Recoverable originals remain and irreversible removal has not begun. Restore keeps history, protects against automatic selection temporarily and leaves release and delivery paused. Use explicit Resume or Retry. |
| Permanently remove originals | Exact removal authority exists, blocking protection is resolved and active use is fenced or reconciled. A worker lease expiring supplies no proof that I/O stopped. |
| Erase private data | A scoped, confirmed privacy request can revoke Gallery promises. Preservation holds still block it. Report completion separately for originals, temporary copies, derivatives and private metadata. Delivered copies and backups remain outside local erasure. |

![Fenced removal checks authority and protection before touching an exact object.](../../public/media/architecture/removal.png)

[Open the full-size removal and recovery view](../../public/media/architecture/removal.png)

Unavailable storage keeps removal pending. Only verified absence of an **already authorized exact object** can complete that removal. Unexpected absence is an incident. [Retention clocks and protections](../../../retention.md#default-lifetimes-and-clocks) · [Persistence and restore evidence](../../../architecture/persistence.md#privacy-erasure-and-restore-evidence)
