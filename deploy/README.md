# Install a packaged version

Install one Server on one Linux amd64 Docker host with bundled PostgreSQL, Valkey, Keycloak, Traefik and modern explicit FTPS. This path was exercised on Docker Desktop/WSL2 with Linux storage. Native Linux storage, public FTPS and ARM need separate qualification.

## Get a published release

Choose a [GitHub Release](https://github.com/SeWieland/ShutterSpool/releases). All 0.x versions and prereleases are experimental. Download its ZIP and checksum. Use an empty, private Linux directory. Stop if checksum verification fails.

```sh
set -eu
umask 077
sha256sum --check shutterspool-compose.zip.sha256
mkdir install
unzip -q shutterspool-compose.zip -d install
cd install
```

Check the version, commit, image digest, platform and database compatibility in `release-manifest.json` against the release. Compose fetches its pinned images separately. Cache them before an outage. Keep this archive and its notices with the installation.

## TL;DR

For a fresh workspace, [configure the bundled installation](#configure-and-start) and [confirm a transfer](#confirm-a-transfer). For an existing installation, check the [eligible predecessor or recovery point](operations/README.md#upgrade-and-rollback) before changing any state. For alternatives see [component choices](#choose-components).

## Configure and start

1. **Reserve storage.** On the Linux filesystem prepare an empty, quota-enforced volume for `studio`. Budget for originals, concurrent uploads, previews, PostgreSQL, logs and a complete backup on separate storage. Use operator-managed encryption for disks and backups. The deployment key protects credentials and evidence. Give Server UID/GID 1654 write/traverse access. Set both bind sources in `components/workspaces.yaml` to this host allocation. Keep the matching container target and `StorageRoot`. Set `UsableCapacityBytes` after reserves and `AllocatedBytes` within the enforced limit.
2. **Choose addresses.** In `.env` keep the default `COMPOSE_FILE`, version and `SERVER_IMAGE`. Choose a unique project name and three free, disjoint subnets. Dedicate `PROXY_SUBNET` to trusted forwarders. Set the HTTPS and ingest listen addresses, the advertised IPv4 address and the hostname your camera can reach.

   Route HTTPS to Traefik. Route FTPS control port 2121 and passive ports 2122–2137 directly to the edge. Restrict access to intended clients. Replace both Host rules in `package/traefik/dynamic.yml`. Browsers and Server need trusted application and issuer DNS/HTTPS. For private discovery see [OIDC networking](#oidc-networking).
3. **Bind the initial Owner.** In `config/identity.env` set the application origin, public issuer and private administration hosts, initial application username and persistent administrator subject UUID.

   In `config/appsettings.json` match `Security:Authority`, `KeycloakEnrollment:Issuer` and the workspace's `OwnerIssuer` to the public realm issuer, including any non-default port. Match `OwnerSubject` to `SHUTTERSPOOL_ADMIN_SUBJECT`. Record the verified operator in `SetupOperatorIdentity`.

   Set the ingest hostname and include the app hostname, `server` and `localhost` in `AllowedHosts`. For the test destination set `ShutterSpool:Destinations:EnabledKinds` to `["local"]`.
4. **Supply private configuration.** Create `secrets/`, `certificates/`, `callback-certificates/` and `restore-evidence/`. Use the names below. Give the environment JSON files mode 0400 and owner 1654. Give each secret file read access only to its consumers and the operator. File-backed secrets retain host ownership. Grant the relevant users traverse/read access to mounted directories, **public** configuration, realm templates and startup scripts. Keep the surrounding installation private.

   | File in `secrets/` | Value and consumer |
   | --- | --- |
   | `postgres-password` | Bundled PostgreSQL bootstrap and Keycloak database password. Allow both database and identity containers to read it. |
   | `keycloak-admin-password`, `administrator-password` | Separate identity bootstrap and initial application account passwords, read by UID 1000. |
   | `keycloak-enrollment-client-secret` | UID 1000 reconciler secret. Match Production JSON's `KeycloakEnrollment:ClientSecret`. |
   | `camera-callback-key` | At least 64 random characters, readable by edge UID 1000. Match Production JSON's `CameraIngress:CallbackKey`. |

   Supply the same persistent random base64-encoded 32-byte `Security:EncryptionKey` in Production and Maintenance JSON. Set their database passwords as described in [workspace provisioning](operations/README.md#workspace-provisioning). Keep keys and subjects across restarts. Supply and verify the [required certificates](certificates/README.md#required-files).

5. **Provision and sign in.** With all writers stopped, follow [workspace provisioning](operations/README.md#workspace-provisioning) through **Initialize and provision**. Keep the graph closed on any failure. After successful provisioning, create a writable `destinations` directory in the allocation if absent. Keep it separate from the original spool. Start the selected graph.

   ```sh
   docker compose up --detach --wait --wait-timeout 240
   docker compose exec -T server dotnet ShutterSpool.Server.dll --health-check
   ```

   Open the configured application HTTPS origin. Sign in with `SHUTTERSPOOL_ADMIN_USERNAME` and the initial application password. Select **studio**. If the account has no access, privately verify the issuer, subject and completed local Owner grant. [Recover the existing identity](operations/README.md#owner-login-recovery) if needed.

## Confirm a transfer

Open **Settings → Storage** for the selected workspace. Check the required storage limit, adjust it within the allocation if needed and leave **Allow automatic cleanup** off. Review and save any changes, then choose **Refresh capacity**. Even for a small JPEG, the workspace needs room to reserve `MaximumUploadBytes`. On disk, allow `MaximumUploadBytes × MaximumConcurrentTransfers` beyond the configured reserve. If admission pauses, inspect usage and reservations. Moving originals to Trash frees no space.

1. In **Delivery**, create a **Local** destination. In **Settings**, choose the workspace's writable `destinations` folder, then **Save and test folder**. Under **Rules**, save a rule with no conditions and filename `{suppliedName}` for this new test workspace. Ensure the destination is enabled. Keep its storage identity across restores for delivery reconciliation.
2. In **Sources**, create an enabled camera Source with **Immediate** release and standard FTPS. Save the displayed credentials privately. In **Connection** use its hostname, port and credentials. Configure a passive explicit FTPS client with normal hostname/chain validation. If needed, obtain the public root under **Security → Download CA root**, verify its fingerprint independently, then import it.
3. Upload one known test JPEG to `/`. Compare the Gallery Capture's original filename and size with your input. In **Delivery → Work**, confirm that original reached **Delivered**. Compare the delivered file's SHA-256 checksum with your input. If receipt is missing, check the Source profile, certificate trust and passive routing. If receipt exists without delivery, check release, the enabled matching rule and the saved folder test.

## Prerequisites and custody

Operators need Docker Engine/Compose with Linux storage, OpenSSL, PostgreSQL/archive tools, `sha256sum` and `unzip`. Source and build tools are unnecessary. Keep keys, media and tokens out of logs. Ordinary `docker compose down` retains named volumes. Preserve existing volumes, databases, keys and spool together on failure.

## Choose components

The common `compose.yaml` contains Server, Imaginary and enabled camera edges.
Select additive files with `COMPOSE_FILE` in `.env`; Linux uses `:` as the separator.
The supplied default selects PostgreSQL, Valkey, Keycloak and Traefik:

```text
COMPOSE_FILE=compose.yaml:components/workspaces.yaml:components/postgres.yaml:components/valkey.yaml:components/keycloak.yaml:proxies/traefik.yaml
```

| Choice | Files/configuration |
| --- | --- |
| External PostgreSQL | Omit `components/postgres.yaml`; provide control/workspace database secrets and bundled Keycloak's separate database settings if it remains enabled. |
| External Valkey | Omit `components/valkey.yaml`; set `ConnectionStrings:valkey` in `config/appsettings.Production.json`. |
| External OIDC | Omit `components/keycloak.yaml`; configure the existing issuer/client and explicit application grant. |
| nginx | Replace `proxies/traefik.yaml` with `proxies/nginx.yaml`. |
| Existing Docker proxy | Select `proxies/existing.yaml`; set `PROXY_NETWORK` to its dedicated external network. No bundled proxy or public Server port is added. |

Choose exactly one proxy option and either bundled or external Valkey. Dependency choices are independent.
For example, external PostgreSQL/OIDC with bundled Valkey uses core + workspaces + Valkey + existing proxy.
Append operator overrides to `COMPOSE_FILE`; use the same complete selection for every lifecycle/maintenance command.
Do not start overlapping Server instances with different file selections against the same database/spool.

## Identity and proxy integration

The browser and API share the application HTTPS origin.
Bundled Keycloak uses a fixed public `KC_HOSTNAME` and a separate `KC_HOSTNAME_ADMIN`; the package does not publish an admin route.
Administrative endpoints and the master realm must stay private even on the public hostname: a separate admin URL alone is not access control.
If administration access is needed, provide an explicitly restricted route separately.

Identity reconciliation creates the initial username/password account without an email address. Fresh bundled realms make email and name fields optional, so the initial Owner can sign in without SMTP or email verification. This does not assert that a mailbox is verified.
The separate workspace provisioning command creates its local grant from the operator-verified issuer/subject; there is no first-login enrollment.
Repeated identity reconciliation preserves existing passwords and subjects; it does not manage workspace grants. The package owns its application client redirect and audience settings.
For [email invitations](operations/README.md#configure-the-enrollment-service), configure the dedicated backend service client and matching secret, then native SMTP. Initial Owner setup remains independent of SMTP. Automated enrollment is Keycloak-specific; choosing external OIDC does not add automatic provisioning for that provider.
The optional-contact profile is installed only when creating the realm; existing realm profile rules and account security settings are preserved. If setup stops between realm creation and profile installation, inspect the current native user profile, then deliberately import `package/realms/shutterspool-user-profile.json` through private Keycloak administration before retrying. An existing account that requires email verification needs operator resolution; restart does not clear its required actions or mark its email verified.
If initial account creation is interrupted before its password is set, reconciliation keeps Server closed on retry.
A trusted Keycloak operator must verify the configured subject and complete that account's password through private administration, then rerun `docker compose run --rm --no-deps keycloak-reconciler` before starting the graph.
Reconciliation never restores a password an operator removed; an existing passwordless bootstrap account needs explicit operator resolution.
External OIDC requires no IdP administrator credential in ShutterSpool.
Remove bundled identity routes from the proxy examples when using an external issuer; do not route to a nonexistent `keycloak` service.

The supported OIDC contract requires discovery/JWKS, public-client authorization code + PKCE S256, JWT access tokens for the configured audience, browser CORS, exact callback/logout URLs and stable issuer/subject identity.
Use `/auth/callback` and `/auth/signout` on the application origin.
Workspace access requires an active local grant keyed by the verified issuer and subject; provider roles do not grant it.
Set each workspace definition's `OwnerIssuer` and `OwnerSubject` before provisioning.
Changing an issuer or subject requires deliberate verified rebinding; matching email addresses do not transfer access.
Do not infer another provider's compatibility from the Keycloak configuration; verify its claims, PKCE, refresh and sign-out behavior explicitly.
Sign-out clears the local browser session and attempts the provider's end-session flow. A provider session may survive when that flow is unavailable or fails; logout does not revoke already issued access tokens by itself.
When bundled Keycloak uses external PostgreSQL, configure `KC_DB_URL_HOST`, `KC_DB_URL_DATABASE` and `KC_DB_USERNAME` in `config/identity.env`, and supply its database password secret.

### Bundled Keycloak session policy

The reconciler removes the `offline_access` scope from the bundled web, server and enrollment clients.
Keycloak rejects refresh attempts that use an existing offline grant for these clients after the scope is removed.
Ordinary browser single sign-on keeps its existing idle and maximum limits.

When `SHUTTERSPOOL_APP_ORIGIN` is configured, the reconciler grants optional `offline_access` to the bundled mobile client.
It sets both the shared realm and mobile client offline session limits to 90 days of inactivity and 365 days total.
Mobile access tokens last five minutes. The app can obtain a new token while the offline session is valid.

The reconciler preserves offline scope assignments on operator-managed clients in the same realm. The realm limits also apply to their offline sessions.

### Android sign-in with bundled Keycloak

Use these settings to prepare a test instance for the Android development build. Live sign-in requires a verified Android association for the installed build.

1. Make the application and public Keycloak realm reachable from the phone over trusted HTTPS. Set `ShutterSpool:Security:Authority` to the exact public realm issuer without a trailing slash.
2. In `config/appsettings.json`, set `ShutterSpool:Security:MobileOrigin` to the same canonical HTTPS origin as `SHUTTERSPOOL_APP_ORIGIN` in `config/identity.env`, for example `https://photos.example.invalid:8443`. Use lowercase DNS, retain a non-default port and omit a path or trailing slash. Keep the web API audience distinct from the mobile origin.
3. After the identity reconciler and Server start, check that the application's `/auth/config` returns `mobile.clientId` alongside the web fields. Leave `MobileOrigin` absent for browser-only or external OIDC installations.

The bundled configuration enables Resource Indicators and provisions the public `shutterspool-mobile` client with PKCE S256.
The bundled reconciler disables **Full scope allowed** (`fullScopeAllowed: false`) when creating or updating `shutterspool-mobile`.
If you manage this client manually, disable the same setting to prevent Keycloak account roles from adding another audience during refresh.
The signed access token must carry the selected origin as its sole audience, including after refresh. Recheck that profile when upgrading Keycloak.
See the [bundled Keycloak session policy](#bundled-keycloak-session-policy) for the offline session limits and scope assignments.

Mobile-enabled installations use the exact callback `https://mobile-auth.shutterspool.com/oauth/callback`.
The ShutterSpool domain operator serves two static HTTPS responses on that host.

| Request path | Response |
| --- | --- |
| `/.well-known/assetlinks.json` | HTTP 200 with `Content-Type: application/json` and no redirect. Complete the [Android association template](config/assetlinks.json.example) with the SHA-256 fingerprint of the installed app's signing certificate. Play builds use the Play app-signing certificate. |
| `/oauth/callback` | HTTP 200 with `Content-Type: text/html; charset=utf-8`, `Cache-Control: no-store` and `Referrer-Policy: no-referrer`. Serve the [retry page](config/mobile-callback.html.example) as fixed bytes for every query. |

Exclude callback arguments from access and error logs, tracing, analytics, CDN records and upstream redirects at every hop. Keep the retry page free of third-party resources and scripts.
Verify both the app identifier and signer before publishing the association. Qualify browser return on the signed build after the callback is available.

### OIDC networking

Public HTTPS discovery is default. For a private Keycloak backchannel, keep `Authority` and each `OwnerIssuer` on the exact public realm issuer, set `KC_HOSTNAME_BACKCHANNEL_DYNAMIC=true`, and configure:

```json
"MetadataAddress": "http://keycloak:8080/realms/shutterspool/.well-known/openid-configuration",
"AllowInsecureMetadataAddress": true
```

These fields belong inside `ShutterSpool.Security` in the shared `config/appsettings.json`.
The HTTP opt-in is only for an explicitly isolated backend network; prefer HTTPS for external infrastructure.
Token validation still requires the public issuer. Browser authentication continues to use public HTTPS.
For private CAs, provide a complete trusted bundle to each relevant runtime; never disable TLS validation.

Both proxy examples require correct forwarding headers, WebSocket support, private callbacks and externally supplied TLS.
Traefik uses its file provider without Docker socket access. Existing proxies use Server port 8080; callback port 8081 stays private.
When the proxy terminates TLS and forwards to Server over HTTP, send `X-Forwarded-Proto: https` for HTTPS requests and WebSocket upgrades so the live hub can validate the browser origin. The bundled Traefik and nginx examples set this header on the app's HTTPS route.
When using bundled Keycloak with an existing proxy, also attach that proxy to the project's `<COMPOSE_PROJECT_NAME>-identity-proxy` network to reach Keycloak port 8080.
Keycloak is deliberately absent from Server's trusted proxy network.
Existing proxies attached to the identity network must overwrite forwarded host, port, protocol and client-address headers; do not attach unrelated clients to either proxy network.
These restrictions follow [Keycloak's proxy trust guidance](https://www.keycloak.org/server/reverseproxy#_trusted_proxies).

## Camera profiles

The default core enables modern explicit FTPS. A separately generated all-edge core enables the qualified trusted-LAN legacy/plain options; select it only when deliberately exposing those profiles.
Replace the first `compose.yaml` entry in `COMPOSE_FILE` with `profiles/all-camera-edges.yaml`; retain the selected component and proxy entries.
For this nested core, use `docker compose --project-directory .` for every command from the extracted package root so configuration and secret mounts resolve there.
An enabled edge may exist before any Source; Source changes never create services.
Modern defaults: control 2121, passive 2122–2137; legacy: 2138 and 2139–2154; plaintext: 2155 and 2156–2171.
Match published control/passive ports to the graph and advertised camera-reachable IPv4 address.
HTTP reverse proxies do not provide FTPS routing. Only explicitly selected paths belong in firewall/NAT rules.
Invalid certificates never enable plaintext fallback.
Drain before profile withdrawal using the [maintenance procedure](operations/README.md#stop-writers-before-capture); retain Source settings and recovery custody on timeout.

## Backup, restore and upgrades

Follow the [standard maintenance-window procedure](operations/README.md).
Stop application/edge/identity writers, leave PostgreSQL available for logical dumps, capture the control and all workspace databases/roots, and preserve matching keys/configuration/identity.
External-service owners retain their corresponding backup, availability and upgrade responsibilities.
Supported versions/settings are the release's stated matrix, not all PostgreSQL/Redis-compatible/OIDC vendors.

Ordinary restore uses fresh isolated storage with no intervening privacy erasure.
Recovery predating erasure or with uncertain erasure history is unsupported; existing guards remain enforced.
Upgrade only from the named compatible baseline. Rollback restores complete matching state, not a database schema downgrade.

### Fresh setup and key custody

Use fresh workspace and control state if the package manifest declares `fresh-install-only`.
For an existing installation, use only a predecessor named by the manifest. Older installation layouts have no automatic conversion.
Provisioning enrolls a protected key check before activation. Normal startup validates the retained key before recovery.
Keep each previous installation's databases, media, keys and configuration intact; never erase them to bypass an incompatible-schema error.
The [maintenance guide](operations/README.md) explains complete recovery and compatible upgrades.

## Integrate Server into an existing Swarm stack

Server uses the same image and .NET settings in Swarm. This example covers one replica on the node holding its workspace storage; it does not convert the bundled Compose stack or its maintenance commands.
Swarm runtime behavior and storage remain unqualified; qualify them on the selected deployment before relying on this example.
Provision the databases, identity and storage first using the [maintenance procedure](operations/README.md#workspace-provisioning), and supply reachable dependency addresses in the settings.
Set `ShutterSpool:ForwardedHeaders:KnownNetworks` to your dedicated proxy network's CIDR and `AllowedHosts` to the application hostname plus `server;localhost`.
Attach Server to your existing private backend and HTTPS proxy overlay networks; forward the application to port 8080.

Create versioned resources from the configured files on a Swarm manager:

```sh
docker config create shutterspool-settings-v1 config/appsettings.json
docker secret create shutterspool-production-v1 config/appsettings.Production.json
```

Merge this Server service into your existing stack, replacing the image, node and external network names:

```yaml
version: "3.8"
services:
  server:
    image: ${SERVER_IMAGE:?Use the release image pinned by digest}
    environment:
      ASPNETCORE_ENVIRONMENT: Production
      ASPNETCORE_URLS: http://0.0.0.0:8080
      ShutterSpool__Deployment__Packaged: "true"
    networks: [backend, proxy]
    configs:
      - source: shutterspool-settings-v1
        target: /app/appsettings.json
    secrets:
      - source: shutterspool-production-v1
        target: /app/appsettings.Production.json
        uid: "1654"
        gid: "1654"
        mode: 0400
    volumes:
      - type: bind
        source: /srv/shutterspool/studio
        target: /srv/shutterspool/studio
    stop_grace_period: 150s
    healthcheck:
      test: [CMD, dotnet, ShutterSpool.Server.dll, --health-check]
    deploy:
      replicas: 1
      placement:
        constraints: [node.hostname == YOUR_STORAGE_NODE]
      update_config:
        order: stop-first
configs:
  shutterspool-settings-v1:
    external: true
secrets:
  shutterspool-production-v1:
    external: true
networks:
  backend:
    external: true
  proxy:
    external: true
```

Export `SERVER_IMAGE` before using `docker stack deploy`; Swarm does not load Compose's `.env` automatically.
Keep one replica and the storage-node constraint. The mount must already exist with the configured allocation and UID/GID 1654 access; a replica count or bind mount does not enforce its storage budget.
For maintenance, stop camera admission, scale Server to zero and wait for its task to stop before running operator commands against the same configuration and mounts. Never grant the runtime service the Maintenance secret.
Settings changes use new config/secret resource names at the same target paths. Database, allocation and image upgrades still require the stopped-writer procedure; `stop-first` alone does not perform it.
The example leaves camera edges and other services to your existing stack. See [Docker's configs](https://docs.docker.com/engine/swarm/configs/) and [service deployment](https://docs.docker.com/engine/swarm/services/) documentation for their lifecycle.
