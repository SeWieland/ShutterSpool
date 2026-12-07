# A photograph's journey

The [architecture views](site/content/develop/architecture.md) follow independent originals from camera acceptance through release, delivery and removal. To check a transfer from a physical camera, [send a test photograph](site/content/use/camera.md#send-a-test-photograph).

## 1. Accept responsibility before saying success

[Camera acceptance and interrupted ingest](site/content/develop/architecture.md#acceptance-and-recovery) identifies the evidence required before the camera receives success. Each full retransmission creates an independent Asset. See [durable ingest](../src/ShutterSpool.Infrastructure/README.md#durable-ingest) for correlation and recovery states.

## 2. Group a shot without losing its originals

Domain checks camera identity, timestamp precision and variant role. Infrastructure applies that policy under a lock. A timestamp with an unknown time zone stays unknown during matching.

A newly created Capture takes the Source’s current default Collection. An Asset joining a Capture follows its existing membership. Restore does not retroactively group uploads received during Trash. [Collection behavior](collections.md)

## 3. Let the photograph lead curation

The Source selects Immediate, Delay or Manual release. During curation, Reject changes a rating and Favorite changes retention intent. A retained primary JPEG can supply a new preview. A RAW-only Capture may show a placeholder. [Release and delivery](site/content/develop/architecture.md#release-and-delivery) · [Favorite protections](retention.md#favorites-and-other-protections)

## 4. Route a decision, then deliver with evidence

Reevaluate uses current Collection membership and path, so a change to either can invalidate the preview. For releases that predate Collections, the historical Collection stays unknown. [Delivery and reconciliation](site/content/develop/architecture.md#release-and-delivery) · [Provider guarantees](../src/ShutterSpool.Infrastructure/README.md#destination-delivery-boundaries)

## 5. Recover without inventing a happy ending

Check [byte and ingest evidence](site/content/develop/architecture.md#acceptance-and-recovery), [the recorded destination target](site/content/develop/architecture.md#release-and-delivery) or [exact removal authority](site/content/develop/architecture.md#retention-and-erasure) according to the interrupted operation. After a lost browser command response, reread authorized state before deciding what to retry.

## Find the code for your change

Use the [source map](../src/README.md), [persistence reference](architecture/persistence.md) and [test guide](../tests/README.md) to choose the owning project and evidence.
