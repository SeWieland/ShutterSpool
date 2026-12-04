# ShutterSpool.AppHost

Aspire resource graph: Server, PostgreSQL, Valkey, Imaginary, identity and selected protocol edges, plus Nuxt for development.

AppHost keeps the local resource graph and its private connections together so developers can run the product as a whole.
Development runs use local settings. Publish mode generates the Compose package described in the [operator package guide](../../deploy/README.md).
Generating a package does not establish release or deployment compatibility; inspect its manifest and declared platform limits.
For the design behind these resources, read [system boundaries](../../docs/architecture/system-boundaries.md).

## Build a Compose package

The pinned `Aspire.Hosting.Docker` integration generates the core service graph; `ComposePackage` supplies file secrets, persistent volumes and private callbacks.
Small additive Compose components provide bundled dependencies and the selected proxy without duplicating the application graph.
Publish mode omits Nuxt development and the Dashboard; the Server image contains generated static assets.
The [release package builder](../../tools/build-release.py) supplies explicit version, source revision and image digest inputs and packages Compose files; the release workflow builds and pushes the image directly.
It generates modern-FTPS and all-camera-edge cores; operators select independent PostgreSQL, Valkey, Keycloak and Traefik/nginx/existing-proxy components.
AppHost restore selects `packages.win-x64.lock.json` or `packages.linux-x64.lock.json` on supported build hosts; release builds preserve tracked sources and locked production dependencies.
Publish mode does not require local ingest certificates or export local parameter secrets.

From the repository root, select an exact commit and shared release version.
Hydrate checkout assets with `git lfs pull` and obtain the registry manifest digest of an already built Linux amd64 Server image matching that version and commit before packaging.
The package builder uses the supplied digest; it does not build the image or verify its source identity.

Install Aspire CLI 13.6.0 and the Node.js version selected by [the Web package](../ShutterSpool.Web/package.json), matching the release workflow. Node generates image attribution before packaging. Pass `--aspire <executable-path>` when it is not the default CLI.

```sh
python3 tools/build-release.py --version 0.1.0-alpha.1 --revision <exact-commit-sha> --image-digest sha256:<image-digest> --output <new-output-directory>
```

The package builder validates version syntax and requires the selected revision to match checkout HEAD. It pins the supplied image digest, inventories distributed files and includes operator instructions.
The [`release.yml` workflow](../../.github/workflows/release.yml) uses the official Docker build-push action and publishes the matching GitHub Release after required CI and package checks. It retains available package files as a seven-day Actions artifact and attaches the ZIP and checksum before release publication.
See [package checks](../../tests/README.md#public-python-and-shell-checks) for synthetic verification and its limits.
Follow the [release policy](../../docs/release-policy.md) for version stability, compatibility claims and release notes.

## Start the development environment

Before the first run, set a local database password with `aspire secret set Parameters:postgres-password <password>`; it is stored in AppHost User Secrets, never in the repository. The PostgreSQL volume and that password must be retained or reset together.
Set `Parameters:keycloak-administrator`, `Parameters:keycloak-administrator-password`, `Parameters:shutterspool-administrator`, `Parameters:shutterspool-administrator-password`, `Parameters:shutterspool-administrator-subject`, and `Parameters:security-encryption-key` as AppHost User Secrets before starting the default local Keycloak companion. The subject must be a UUID and is used for the Keycloak account and the initial workspace grant; the encryption key must be a base64-encoded 32-byte persistent deployment secret. Keycloak stores its state in PostgreSQL; the reconciliation job applies the realm, clients and initial administrator without requiring its console.
The companion mounts the native [ShutterSpool login theme](Themes/README.md) read-only; realm reconciliation validates its local resources before selecting it. Authentication forms and messages remain inherited from Keycloak. The theme guide records compatibility, complete-artifact upgrades and the bundled fallback configuration.
Reconciliation keeps public registration disabled and configures a boolean verified-email claim in API access tokens. Fresh realms default automatic email verification to off; reconciliation preserves the operator's later native setting. Invited accounts verify through native `VERIFY_EMAIL`; accepting an invitation still requires that verified API claim. Email-based password recovery stays disabled on fresh realms until enabled by the operator; existing recovery policy, SMTP settings and native action lifetimes are preserved.
AppHost generates and persists the `keycloak-enrollment-client-secret` parameter, supplying it to the backend and native reconciler. The reconciler configures a dedicated service client with native user-management privileges; workspace users receive no administrative credential. The [operator enrollment guide](../../deploy/operations/README.md#configure-the-enrollment-service) owns its configuration and setup-email failure boundary. Native email still requires configured SMTP.

Fresh administrator provisioning preserves the configured subject and creates a username/password account without an email address. New realms use optional contact fields, so initial Owner sign-in and issuer-session restoration need no SMTP or email verification. Existing realm profile requirements, credentials and account security settings are preserved; resolve an existing account's required actions through trusted native administration.
An existing exact username must have that same Keycloak ID; otherwise reconciliation fails before changing its password. Correct initial setup to use the verified existing account ID; changing that parameter does not replace a grant in an already provisioned workspace. Keep the existing account, Keycloak database and signing/encryption keys.
Run `aspire start --non-interactive` in this directory, then `aspire wait server`.
The local browser client permits the exact `/auth/callback` and `/auth/signout` redirects at `http://localhost:5089`,
matching Server's launch profile, and requires PKCE S256. If that origin changes, update
`Realms/shutterspool-web-client.json` deliberately; do not use wildcard redirects.
See the [Web README](../ShutterSpool.Web/README.md#run-and-sign-in) for browser sign-in and trusted-phone HTTPS.
`aspire wait --timeout` takes whole seconds, for example `aspire wait server --timeout 60`.
Use `aspire resource server stop` before a direct `dotnet build` on Windows; the running process locks its executable.
After a Web build, use `aspire resource server rebuild` before checking Server static files.
Imaginary has no spool mount or remote URL source; the Server sends selected JPEG bytes over its private endpoint. Each workspace keeps its disposable cache under its allocated storage root.
Preview tuning parameters are `Parameters:preview-max-concurrent-generations` (default 32), `Parameters:preview-queue-timeout-seconds` (60), `Parameters:preview-generation-timeout-seconds` (90), and `Parameters:preview-prewarm-mode` (`Off`, `GridOnly` by default, or `Full`). They bound each Server replica's concurrent source streams, queue wait and generation time; prewarming uses one background worker per replica. Imaginary uses separate `Parameters:imaginary-concurrency` (20 requests per second), `Parameters:imaginary-cpus` (2, also enforced as a local container CPU quota) and `Parameters:imaginary-http-timeout-seconds` (120 for both read and write). Set these through AppHost configuration or User Secrets for the host's capacity; increasing the Server limit does not raise Imaginary's CPU allocation. Kubernetes deployments must set their own CPU limit.

## Prepare a local Android sign-in test

Expose the application and development Keycloak through trusted HTTPS. The emulator must reach both origins and the Server must reach the public issuer.
Set these AppHost configuration values before provisioning a test workspace:

| Key | Value |
| --- | --- |
| `ShutterSpool:Security:MobileOrigin` | The application HTTPS origin. Also used for the reconciled web redirects and native API audience. |
| `ShutterSpool:Development:IdentityOrigin` | The Keycloak HTTPS origin. AppHost uses `<IdentityOrigin>/realms/shutterspool` as the issuer, including for the initial workspace grant. |

Use canonical origins with no paths or trailing slashes. Use a fresh test workspace when changing issuer, because existing grants bind to their original issuer.
The reconciler registers the shared mobile callback. Live browser return still needs the installed APK's [Android association](../../deploy/README.md#android-sign-in-with-bundled-keycloak).
The standard HTTP-only graph advertises browser sign-in only. Run [synthetic Android checks](../ShutterSpool.Mobile/README.md#verification-boundaries) when testing without the shared callback.

## Development workspace

AppHost uses the same control/workspace architecture as packaged installations.
Server's checked-in `appsettings.Development.json` defines a `studio` workspace with a 10 GiB allocation.
AppHost creates its storage directory at `.data/workspaces-dev/studio` and supplies its absolute path, the current Keycloak Owner issuer and subject, and the setup operator identity through environment configuration.
Ordinary development directories exercise application accounting but do not establish native filesystem quota enforcement.

A PostgreSQL setup job creates separate `shutterspool_control` and `shutterspool_studio` databases with restricted runtime roles.
One-off Server resources apply control schema migrations and provision `studio` before the normal Server starts. Provisioning applies the latest schema to a fresh `studio` and applies pending migrations to an existing, validated `studio`.
If startup fails, inspect the Aspire dashboard logs for `workspace-control-init` (control schema) or `workspace-provision` (Studio provisioning and upgrade). See [Upgrade databases](../../deploy/operations/README.md#upgrade-databases) for schema recovery guidance.
Generated `Parameters:control-runtime-password`, `Parameters:studio-runtime-password` and `Parameters:workspace-migration-password` persist in AppHost User Secrets; retain them with the PostgreSQL volume.
Normal Server receives only runtime credentials.

The development endpoints are stable: PostgreSQL uses port 54329 and Keycloak uses port 8082.
Override them before initial setup with `ShutterSpool:Development:DatabasePort` and `IdentityPort` if occupied.
`ShutterSpool:Development:RootPath` selects a different storage parent; AppHost resolves it to an absolute path and creates the `studio` directory without changing existing contents.
Standard .NET environment configuration supplies the dynamic path and initial Owner values; preserve the same parameters and PostgreSQL volume for an existing development workspace.
You can leave the generated `.data/workspaces-dev/appsettings.json` from the legacy single-workspace setup in place. AppHost uses the current workspace definitions.
For additional workspaces, use the same [configuration and operator commands](../../deploy/operations/README.md#workspace-provisioning), with development connection values supplied outside Git.

Fresh workspace databases and roots are separate from legacy single-workspace state. Keep those previous databases, spool, encryption/signing keys and Keycloak state intact.
See the [recovery boundary](../../deploy/operations/README.md#supported-recovery-boundary) before copying or restoring accepted media.

## Camera ingress

Declare each needed profile through `ShutterSpool:CameraIngress:Profiles:<profile>:Enabled=true`; all default to disabled.
Disabled profiles start no edge. An enabled edge serves many logical Sources and may start before any Source exists.
Creating or editing a Source never changes this resource graph.

| Profile | Edge resource | Control port | Passive range | Security |
| --- | --- | --- | --- | --- |
| `ModernFtps` | `camera-edge` | 2121 | 2122–2137 | Recommended explicit FTPS, TLS 1.2+ |
| `LegacyFtps` | `camera-edge-legacy` | 2138 | 2139–2154 | Qualified compatibility FTPS cipher exception |
| `PlainFtpLan` | `camera-edge-plain` | 2155 | 2156–2171 | Unencrypted; trusted local networks only |

Each profile accepts `ControlPort`, `PassiveStart` and `PassiveEnd` under `ShutterSpool:CameraIngress:Profiles:<profile>`. Every enabled range must be disjoint.
Each passive range has 2–64 ports, excluding its control port, within 1024–65535.
Both FTPS profiles require encrypted control/data and normal server-certificate validation.
Only the Source's selected profile admits its credentials; profile changes increment credential generation and require reconnecting without changing the secret.
Removing a deployment capability preserves saved Source settings and media while blocking new login/admission.

Set the common `ShutterSpool:CameraIngress:Hostname` to the installation's ingest hostname (development default `ingest.shutterspool.com`).
The UI receives the declared hostname and profile control port from Server; it never guesses a profile hostname or tests DNS per render/upload.
`ListenAddress` controls the host LAN IPv4 binding (default loopback); `AdvertisedAddress` controls passive replies and defaults to ListenAddress.
Restrict control/passive ports to the camera network; current compatibility qualification is trusted-LAN only.

For either FTPS profile, `CertificateDirectory` must contain `server.pem` (full chain and matching private key) and `root.pem` (the actual selected public CA root).
The edge mounts the FTPS bundle read-only. Server receives only the root's configured path for the bounded, authorized CA download;
never put private keys in `root.pem`. Invalid certificates fail edge startup closed.
Follow [development FTPS setup](CameraFtps.md) for supplied certificate validation and controlled replacement, and [camera setup](../../docs/camera-compatibility.md#camera-setup) for client instructions.
The [camera guide](../../docs/camera-compatibility.md) distinguishes actual hardware observations from synthetic checks.

When changing the graph, stop/restart through Aspire, then `aspire wait server --timeout 60 --non-interactive`
and wait for each enabled edge. Source edits require no graph restart.
Build before setting ingress environment variables, then use `aspire start --no-build --non-interactive` so build-time OpenAPI discovery does not inherit incomplete callback settings.

The edge and Imaginary use the tag and digest pins in [the canonical Compose image file](../../deploy/images/compose.yaml), shared by development, publish and the protocol checks. The [third-party notices](../../THIRD-PARTY-NOTICES.md#sftpgo-camera-ingress) identify its matching source and license terms. It has no spool mount or exposed administration, SSH/SFTP or WebDAV listener. Its private HTTPFs endpoint streams into ShutterSpool's spool-owned receive operation; a synchronous upload hook establishes successful completion before Asset publication and FTP success. Its account store is disposable; every login and upload admission checks PostgreSQL.

Map and allow exactly the configured profile TCP ports in the host firewall; passive host and container port numbers match and are not proxied.
Control/data peer checks stay enabled; active FTP and SITE are disabled.

The AppHost generates and persists `Parameters:camera-callback-key` in User Secrets. Only Server and the edge receive it. The private HTTPS callback uses a loopback listener through the Aspire container tunnel. Supply the [dedicated callback certificate and root](CameraFtps.md#supply-and-validate-certificates) for every enabled profile. Keep the callback off the LAN and out of public proxy routes.

Only Server writes the spool. FTP virtual folders are empty protocol metadata under the spool's `.camera-directories`; originals use generated private spool keys. Neither the camera nor edge receives a host path or mount. Failed hook cleanup cannot delete authoritative originals or uncertain receive bytes.

The AppHost forwards `ShutterSpool:Spool:ReservedBytes` to Server, defaulting to 1 GiB. Configure that reserve for payload admission and retain the spool with its PostgreSQL state across restarts. The [transfer sequence](../ShutterSpool.Application/README.md#camera-transfer-flow) shows the acknowledgement boundary.

`MaxConnections` defaults to 16, `MaxPerHostConnections` to 8, `IdleMinutes` to 5, and `HookTimeoutSeconds` to 60, without automatic HTTP retries. Authentication abuse protection is enabled. `EdgeBufferBytes` defaults to 1 GiB and bounds the edge's disposable `/tmp` pipe buffer with tmpfs. All are configurable under `ShutterSpool:CameraIngress`; invalid limits fail startup. Source-specific transfer/size/bandwidth settings are described in the [Server guide](../ShutterSpool.Server/README.md). These are finite admission limits, not a burst-throughput claim; measure the actual host and camera before making a throughput claim.

Create a Source through authorized management using generated credentials or a custom username/password.
Set `ShutterSpool:CameraCredentials:MinimumPasswordLength` through AppHost deployment configuration to change the default minimum of 12
(valid 1–128; maximum password length 128). Values below 12 deliberately permit weaker protection.
The [Server credential reference](../ShutterSpool.Server/README.md#camera-credentials) describes exact input/generation rules and API compatibility.
Existing credentials remain usable after policy changes. Replacement affects every device sharing the Source, while preserving its media.
Enter the credentials in the camera profile; generated passwords are shown only once and custom passwords cannot be read back.
The virtual root is initialized on successful login, so no manual `MKD /` or seed upload is needed.
Use the hostname, control port and security settings in [camera setup](../../docs/camera-compatibility.md#camera-setup), with a destination directory within `/`.
Downloads, deletion, arbitrary rename, links, append and resume are excluded.
Distinguish physical-camera observations from synthetic checks, and keep private filenames and media out of logs.
