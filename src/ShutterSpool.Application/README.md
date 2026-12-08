# ShutterSpool.Application

Application coordinates use cases and defines the ports for storage, providers and native account enrollment. Domain supplies pure decisions; Infrastructure implements ports. Keep framework and provider types out of Application results. Server owns HTTP DTOs.

## Camera transfer flow

Start with the [acceptance and recovery view](../../docs/site/content/develop/architecture.md#what-does-a-successful-camera-upload-reply-acknowledge) for the upload and acknowledgement sequence. `CameraIngressService` connects admission and source correlation to `IngestService`. An exact callback retry returns its recorded Asset; a new full upload keeps independent identity. Camera paths record provenance. Committed streams expose opaque spool keys and can be non-seekable.

## Delivery contracts

Use [release and delivery](../../docs/site/content/develop/architecture.md#what-survives-an-uncertain-destination-write) to locate the durable work boundary. [Delivery ports](Delivery/DeliveryContracts.cs) separate provider operations and verification from durable work. A wakeup signal carries no claim or retry authority.

## Coordination and ports

Change a use case here when it owns the workflow decision or evidence to request. Keep transaction and lock ordering in the [persistence reference](../../docs/architecture/persistence.md). Exercise policy and orchestration with the [Core test command](../../tests/README.md#net-suites), then use the Integration suite for real adapter boundaries.

### Implementation constraints

Keep reads bounded. Preserve committed-original streaming, explicit `TimeProvider` time, durable removal authority and original-use fences at the corresponding workflow ports.
