# Test map

Use the smallest suite that exercises the boundary you changed. Use synthetic media and controlled services. A dry run or substituted port can establish workflow policy; PostgreSQL, filesystem and live-provider claims require the corresponding runtime checks.

## CI frequency

The [CI workflow](../.github/workflows/ci.yml) owns the required build and test matrix, PostgreSQL coverage, generated-client consistency and static analysis. See [Contributing](../CONTRIBUTING.md) for review and the separate SonarQube gate. The [release workflow](../docs/contributing/release-policy.md#publish-from-a-version-tag) owns release artifact and registry checks.

## .NET suites

Run from the root after the [locked restore](../docs/site/content/develop/index.md#prepare-the-checkout). The suites use xUnit.net v3 and Microsoft Testing Platform.

| Project | Evidence |
| --- | --- |
| `ShutterSpool.Core.Tests` | Pure policies and Application coordination with substitutes. |
| `ShutterSpool.IntegrationTests` | Real PostgreSQL, filesystem, HTTP authorization, failure recovery and adapters. |
| `ShutterSpool.ArchitectureTests` | Project dependencies, internal persistence, composition-only Infrastructure access and Server-owned HTTP DTOs. |

```sh
dotnet test --project tests/ShutterSpool.Core.Tests/ShutterSpool.Core.Tests.csproj --no-restore
dotnet build ShutterSpool.slnx --no-restore
dotnet test --solution ShutterSpool.slnx --no-build
```

For a single suite, substitute its project in the first command. Set `SHUTTERSPOOL_INGEST_TEST_CONNECTION` to a controlled PostgreSQL admin connection. The tests create and drop only randomly named test databases. Local runs without it skip PostgreSQL cases; `SHUTTERSPOOL_REQUIRE_POSTGRES_TESTS=true` makes them required as in CI. Check explicit platform and capacity-probe skips before claiming coverage. A tiny-filesystem fault check can use the dedicated disposable `SHUTTERSPOOL_LOCAL_CAPACITY_TEST_ROOT`.

With AppHost's Keycloak running, run `pwsh -File tests/verify-keycloak-bootstrap.ps1 -KeycloakContainer <running-keycloak-container-name>` from the root to exercise the native reconciler in disposable realms. This verifies provisioning/refusal and preservation of existing native state; password login, PKCE, SMTP and provider behavior have separate runtime checks.

## Frontend checks

Run the [Web checks](../src/ShutterSpool.Web/README.md#build-and-check) for type, policy, mounted-component and bundle checks. For the dashboard, run the [operations checks](../src/ShutterSpool.Operations.Web/README.md). Use a real browser for layout, focus, keyboard and touch interactions.

## Android companion checks

Run the [Mobile checks](../src/ShutterSpool.Mobile/README.md#build-and-check). Test its native folder picker and share sheet separately from [mocked API/session journeys](../src/ShutterSpool.Mobile/README.md#verification-boundaries).

## Controlled Nextcloud delivery checks

Use a disposable HTTPS Nextcloud instance with storage retained across stop/start, a controlled PostgreSQL connection and synthetic media. Set `SHUTTERSPOOL_NEXTCLOUD_PROFILE` to a private JSON file with `url` (existing user collection), `username` and `password`. Use normal TLS certificate and hostname validation. Provide the disposable `m201-*` container name via `SHUTTERSPOOL_NEXTCLOUD_CONTAINER` to enable outage tests; they stop/restart that container and use an owned Server subprocess with separate retained database, spool and keys.

After building, run `dotnet test --project tests/ShutterSpool.IntegrationTests/ShutterSpool.IntegrationTests.csproj --no-build --filter-method '*Nextcloud*'`. The tests retain uniquely named synthetic collections for inspection. See the [tested WebDAV profile](../src/ShutterSpool.Infrastructure/README.md#tested-webdav-profile) for verified provider and payload limits.

## Public Python and shell checks

Run from the root with Python 3.10+ and use disposable fixtures. These checks do not qualify physical cameras, production networks or power-loss durability.

| Command | Scope and dependencies |
| --- | --- |
| `python tests/verify-camera-ftp-client.py` | Synthetic camera client TLS and refusal of plaintext fallback. |
| `python tests/verify-edge-startup.py` | Packaged edge certificate validation, using a POSIX shell and OpenSSL. |
| `python tests/verify-release-build.py` | Package builder fixture checks without building or pushing product images. |
| `python tests/verify-ftps-edge.py` | Disposable Docker edge behavior and certificate replacement, using OpenSSL and `host.docker.internal`. Add `--legacy` for the separate compatibility case. |
| `python tests/verify-keycloak-theme.py` | Native enrollment defaults and theme selection/fallback. Shell cases require Docker. |
| `python tests/verify-sftpgo-httpfs.py` | HTTPS callback trust and disposable FTP endpoint behavior. Requires Docker Desktop and OpenSSL. |

For packaging use the [Compose builder](../src/ShutterSpool.AppHost/README.md#build-a-compose-package). Use the [operator procedures](../deploy/operations/README.md) for an actual stopped-writer backup and restore.
