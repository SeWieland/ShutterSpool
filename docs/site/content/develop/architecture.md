---
title: Trace an architecture decision
navigation:
  title: Architecture
---

<a id="project-dependencies"></a>

## Where may Server reference Infrastructure?

[Read the project dependencies in the model](../../model/architecture.c4#L40-L44 "likec4:dependencies")

<a id="camera-and-management-requests"></a>

## Where do camera and management requests enter?

[Read the ingress paths in the model](../../model/architecture.c4#L68-L72 "likec4:index")

Resolve the workspace before checking its Source credential. Replacing the password affects new logins. A transfer already admitted can finish.

<a id="acceptance-and-recovery"></a>

## What does a successful camera upload reply acknowledge?

[Read the acceptance sequence in the model](../../model/architecture.c4#L80-L96 "likec4:ingest")

For interrupted uploads, check [durable ingest and recovery states](../../../../src/ShutterSpool.Infrastructure/README.md#durable-ingest). Replaying a completion callback returns the recorded outcome. Retransmitting the file creates another Asset. A camera can close a truncated stream cleanly, so the accepted bytes may be shorter than the original on the card. [Camera transfer limits](../use/camera.md#sony-α7c-ftp-settings-and-retransfers)

## How are originals grouped into a Capture?

Domain checks camera identity, timestamp precision and variant role. Infrastructure applies that policy under a lock. A timestamp with an unknown time zone stays unknown during matching. The new Capture takes the Source’s current default Collection. A later original joining it follows its existing membership. [Set the Source’s Collection](../admin/collections.md#prepare-a-collection-before-shooting)

## Which state survives a restart?

[Read the storage authorities in the model](../../model/architecture.c4#L74-L78 "likec4:storage")

Recover pending work from PostgreSQL after a missed Valkey wakeup. Rebuild a missing preview from an available primary JPEG. A RAW-only Capture may show a placeholder. After a lost browser command response, reread authorized state before deciding what to retry.

<a id="release-and-delivery"></a>

## What survives an uncertain destination write?

[Read the delivery sequence in the model](../../model/architecture.c4#L98-L121 "likec4:delivery")

The Source selects Immediate, Delay or Manual release. Reject changes the rating and Favorite changes retention intent. Release freezes the Collection and routing configuration. [Curation and release](../use/delivery.md#rate-and-release-the-shot)

**Retry keeps the recorded target.** Reevaluate uses current configuration and Collection membership. A changed name, path or membership can invalidate the preview. Releases that predate Collections keep an unknown historical Collection. A mismatched local file blocks automatic overwrite. For WebDAV, distinguish publication acknowledgement, a stored checksum and verified read-back. [Provider guarantees](../../../../src/ShutterSpool.Infrastructure/README.md#destination-delivery-boundaries)

<a id="workspace-access"></a>

## When may a protected read return media?

[Read the protected read in the model](../../model/architecture.c4#L46-L66 "likec4:access")

Check each separately committed item in a bulk request. Revoking access can stop the next item while an already admitted read finishes.

<a id="credential-handling"></a>

## Which secret can be recovered?

[Read the credential paths in the model](../../model/architecture.c4#L123-L138 "likec4:credentials")

Replace a lost Source password. To recover encrypted destination credentials, restore the matching persistent key with the database.

<a id="retention-and-erasure"></a>

## When may a worker remove an original?

[Read the removal sequence in the model](../../model/architecture.c4#L140-L154 "likec4:removal")

Moving a Capture to Trash frees zero bytes. Keep siblings together when a variant is protected. A purge claim blocks Restore even while the files remain on disk. [Restore a Capture from Trash](../use/trash.md)

An expired lease cannot prove I/O has stopped. If storage is unavailable, keep removal pending. Verified absence can complete removal only for an exact object already authorized for removal. Investigate unexpected absence.

Preservation holds block privacy erasure. Report originals, temporary copies, derivatives and private metadata separately. Delivered copies and backups remain outside local erasure. [Retention clocks and protections](../admin/retention.md#default-lifetimes-and-clocks) · [Persistence and restore evidence](../../../architecture/persistence.md#privacy-erasure-and-restore-evidence)
