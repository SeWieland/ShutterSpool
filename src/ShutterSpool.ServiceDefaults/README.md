# ShutterSpool.ServiceDefaults

ServiceDefaults owns shared .NET health and OpenTelemetry setup. `/health/live` reports process liveness. `/health/ready` and `/health` include PostgreSQL when configured. Optional caches, previews and telemetry never gate readiness. OTLP export activates only with an explicitly configured endpoint; keep live-hub query tokens out of exported traces.

## Build and checks

Use the [solution build and Integration test commands](../../tests/README.md#net-suites) for the Server health behavior. The [project dependency view](../../docs/site/content/develop/architecture.md#where-may-server-reference-infrastructure) shows where hosts consume these defaults.
