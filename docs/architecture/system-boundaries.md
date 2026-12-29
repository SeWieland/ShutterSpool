# System boundaries and domain map

ShutterSpool runs as a modular monolith. The [architecture views](../site/content/develop/architecture.md) link the project dependencies to their runtime decisions.

## Authority and dependency direction

[Project dependencies](../site/content/develop/architecture.md#where-may-server-reference-infrastructure) identifies the sole Server area that may reference Infrastructure. [Storage authority](../site/content/develop/architecture.md#which-state-survives-a-restart) shows which data must survive a restart.

## Domain vocabulary

| Concept | Meaning |
| --- | --- |
| Source | Configured origin with ingress and curation policy. |
| Asset | One immutable accepted original with independent identity and byte evidence. |
| Capture | Logical shot with shared curation and release. A RAW and JPEG may represent two Assets in one Capture. |
| Collection | Capture membership with stable identity. Release freezes its name and path. |
| Variant | An Asset’s role, such as a JPEG original. A preview is a disposable derivative. |
| Route | Conditions and destination actions applied to a release snapshot. |
| Destination | Provider target with publication and conflict rules. |
| Delivery / Attempt | Work for an Asset and recorded target / one execution with evidence. |
| Retention | Policy and protections that govern when original bytes may leave the spool. |
| External provenance | Provider, connection and resource identities used for reconciliation where supported. |

## Why these boundaries matter

### Acceptance is a promise about bytes and state

[Recover an interrupted ingest](../site/content/develop/architecture.md#what-does-a-successful-camera-upload-reply-acknowledge).

### Durable decisions outlive today's configuration

[Follow the frozen release and recorded target](../site/content/develop/architecture.md#what-survives-an-uncertain-destination-write).

### Disposable services can disappear

PostgreSQL scanning recovers missed worker wakeups. Clients reread authorized state after missed live hints.

### Storage recovery must be deliberate

[Check eligibility, protection and exact removal authority](../site/content/develop/architecture.md#when-may-a-worker-remove-an-original).

## Persistence and atomic operations

### Workspaces

The optional [operations process](../../deploy/operations/README.md#operations-dashboard) authenticates a separate operator realm and reads aggregate registry and tenant data. It has no spool mount or migration credentials. A host operator can temporarily open a private Unix socket in stopped-writer maintenance for one named slot. Only maintenance provisions the verified first Owner. Existing memberships remain under workspace authority.

Every workspace has a separate PostgreSQL database and fixed filesystem allocation. The control registry resolves identities and allocations. Workflow and membership decisions live in tenant databases. Each request and worker pass binds an immutable workspace scope before resolving its services. Unavailable scope fails closed. [Workspace configuration](../../src/ShutterSpool.Server/README.md#workspace-configuration)

### Workflow transactions

Inspect the [persistence reference](persistence.md) before changing locks, save points, original-use fencing or startup recovery.

## Extension recipes

| Change | Implement | Verify |
| --- | --- | --- |
| Business rule | Domain policy called from Application or a locked persistence operation. | Core edge cases, affected database concurrency and architecture tests. |
| HTTP operation | Named endpoint-local DTOs, explicit mappings and authorization in Server. | Authorized and denied requests, redacted conflicts, OpenAPI and generated client. |
| Destination adapter | Implement Application’s write/reconciliation port in Infrastructure. Register the explicit kind in Composition. | Uncertain outcomes, cancellation and idempotency. Claims and durable completion belong to the workflow. |
| Persistence | Internal feature mappings and atomic operations with migration in the owning context. Keep provider I/O outside transactions. | Real PostgreSQL migration, restart, concurrency and pending-model checks. |

## Stream and deployment boundaries

Application ports expose opaque references and bounded streams. Consumers cannot assume a local path or seekability. A worker claim does not establish access to a disk. The supported runtime uses one Server and isolated workspace storage. Tenant database separation cannot protect against a compromised shared process or privileged host. [Deployment package](../../deploy/README.md)
