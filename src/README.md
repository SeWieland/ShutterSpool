# Source map

Use the [Developing guide](../docs/site/content/develop/index.md) to start the app. The [project dependency view](../docs/site/content/develop/architecture.md#where-may-server-reference-infrastructure) shows which layers may reference each other.

| Component | Change here when you need to… |
| --- | --- |
| [Domain](ShutterSpool.Domain/README.md) | Change a pure policy or shared business vocabulary. |
| [Application](ShutterSpool.Application/README.md) | Coordinate a workflow or define a port it needs. |
| [Infrastructure](ShutterSpool.Infrastructure/README.md) | Change a PostgreSQL, storage, media or provider adapter. |
| [Server](ShutterSpool.Server/README.md) | Change hosting, authorization, HTTP contracts or composition. |
| [AppHost](ShutterSpool.AppHost/README.md) | Wire development dependencies or the Compose graph. |
| [ServiceDefaults](ShutterSpool.ServiceDefaults/README.md) | Change shared health or telemetry setup. |
| [Web](ShutterSpool.Web/README.md) | Change the participant browser client or regenerate its API client. |
| [Operations Web](ShutterSpool.Operations.Web/README.md) | Build the operator dashboard or regenerate its API client. |
| [Mobile](ShutterSpool.Mobile/README.md) | Change the Android client or native JPEG handoff. |

Use the [test map](../tests/README.md) to choose a check for the affected boundary.
