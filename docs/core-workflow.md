# A photograph's journey

The [architecture views](site/content/develop/architecture.md) follow independent originals from camera acceptance through release, delivery and removal. For a transfer from a physical camera, see [camera setup](camera-compatibility.md#camera-setup).

## 1. Accept responsibility before saying success

[Camera acceptance and interrupted ingest](site/content/develop/architecture.md#acceptance-and-recovery) identifies the evidence required before the camera receives success. Each full retransmission creates an independent Asset. See [durable ingest](../src/ShutterSpool.Infrastructure/README.md#durable-ingest) for correlation and recovery states.

## 2. Group a shot without losing its originals

Domain checks camera identity, timestamp precision and variant role. Infrastructure applies that policy to locked evidence. Unknown time zones stay unknown. A uniquely compatible RAW and JPEG may join one Active Capture without delaying acceptance. Ambiguous matches remain separate. Replays retain independent Assets and their logical relationships.

A newly created Capture takes the Source’s current default Collection. An Asset joining a Capture follows its existing membership. Restore does not retroactively group uploads received during Trash. [Collection behavior](collections.md)

## 3. Let the photograph lead curation

Immediate, Delay and Manual policies determine when release can proceed. Hold pauses it. Reject changes the rating. Favorite changes retention intent. Previews can be regenerated from a retained primary JPEG. RAW-only Captures can show placeholders. A release freezes curation, routing inputs and Collection facts. [Release and delivery](site/content/develop/architecture.md#release-and-delivery) · [Favorite protections](retention.md#favorites-and-other-protections)

## 4. Route a decision, then deliver with evidence

[Delivery and reconciliation](site/content/develop/architecture.md#release-and-delivery) explains when an occupied or missing target prevents another write. Retry keeps its recorded target. Explicit Reevaluate uses current Collection membership and path, so edits can invalidate its preview. A pre-Collection release retains its unknown historical Collection. [Provider guarantees](../src/ShutterSpool.Infrastructure/README.md#destination-delivery-boundaries)

## 5. Recover without inventing a happy ending

Check [byte and ingest evidence](site/content/develop/architecture.md#acceptance-and-recovery), [the recorded destination target](site/content/develop/architecture.md#release-and-delivery) or [exact removal authority](site/content/develop/architecture.md#retention-and-erasure) according to the interrupted operation. After a lost browser command response, reread authorized state before deciding what to retry.

## Find the code for your change

Use the [source map](../src/README.md), [persistence reference](architecture/persistence.md) and [test guide](../tests/README.md) to choose the owning project and evidence.
