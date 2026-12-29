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

Open **Settings → Storage** for the selected workspace. Check the required storage limit, adjust it within the allocation if needed and leave **Allow automatic cleanup** off. Under **Camera uploads**, check **Maximum file size**, **Simultaneous uploads** and **Upload start size** for the cameras sharing this workspace. Choose **Review changes** and **Save settings** after editing, then choose **Refresh capacity**.

The workspace must have room for the starting reservations of all selected slots. With automatic cleanup on, the budget is the gap between the cleanup threshold and the storage limit. With cleanup off, it is the storage limit. Active uploads can reserve more as bytes arrive while quota and filesystem headroom permit. Idle slots consume no space. If admission pauses, check the budget, current usage and reservations. Trash still occupies space until files are removed.

1. In **Delivery**, create a **Local** destination. In **Settings**, choose the workspace's writable `destinations` folder, then **Save and test folder**. Under **Rules**, save a rule with no conditions and filename `{suppliedName}` for this new test workspace. Ensure the destination is enabled. Keep its storage identity across restores for delivery reconciliation.
2. In **Sources**, create an enabled camera Source with **Immediate** release and standard FTPS. Save the displayed credentials privately. In **Connection** use its hostname, port and credentials. Configure a passive explicit FTPS client with normal hostname/chain validation. If needed, obtain the public root under **Security → Download CA root**, verify its fingerprint independently, then import it.
3. Upload one known test JPEG to `/`. Compare the Gallery Capture's original filename and size with your input. In **Delivery → Work**, confirm that original reached **Delivered**. Compare the delivered file's SHA-256 checksum with your input. If receipt is missing, check the Source profile, certificate trust and passive routing. If receipt exists without delivery, check release, the enabled matching rule and the saved folder test.

## Prerequisites and custody

Operators need Docker Engine/Compose with Linux storage, OpenSSL, PostgreSQL/archive tools, `sha256sum` and `unzip`. Source and build tools are unnecessary. Keep keys, media and tokens out of logs. Ordinary `docker compose down` retains named volumes. Preserve existing volumes, databases, keys and spool together on failure.

## Choose components

`compose.yaml` runs Server, Imaginary and the enabled camera edges. The default `COMPOSE_FILE` in `.env` adds workspaces, PostgreSQL, Valkey, Keycloak and Traefik. To replace a dependency, edit that list (Linux uses `:` between files).

| To use | Change |
| --- | --- |
| External PostgreSQL | Omit `components/postgres.yaml` and supply the control and workspace database connections. If you keep bundled Keycloak, set `KC_DB_URL_HOST`, `KC_DB_URL_DATABASE` and `KC_DB_USERNAME` in `config/identity.env` and supply its database password secret. |
| External Valkey | Omit `components/valkey.yaml` and set `ConnectionStrings:valkey` in `config/appsettings.Production.json`. |
| External OIDC | Omit `components/keycloak.yaml`, remove its proxy routes and configure the issuer as described below. |
| nginx | Replace `proxies/traefik.yaml` with `proxies/nginx.yaml`. |
| Existing Docker proxy | Use `proxies/existing.yaml` and set `PROXY_NETWORK` to its dedicated network. Server has no published HTTP port. |

Choose one proxy. Append any local overrides to the same `COMPOSE_FILE` for startup and maintenance. Never run two Servers against the same databases and spool.

To monitor multiple workspaces and assign an initial Owner, optionally [enable the operations dashboard](operations/README.md#operations-dashboard). It runs separately from the participant site.

## Identity and proxy integration

The browser and API share one HTTPS origin. Bundled Keycloak has separate public and administration hostname settings (`KC_HOSTNAME` and `KC_HOSTNAME_ADMIN`). Keep administration and the master realm private on **both** hosts. A hostname setting alone does not restrict access.

A new bundled realm lets the first Owner sign in without email or SMTP. [Provision the workspace grant](operations/README.md#workspace-provisioning) for the verified issuer and subject. Reconciliation preserves existing subjects, passwords and realm profile rules. The package owns its client redirects and audiences. For invitations, [configure the enrollment client and native email](operations/README.md#prepare-invited-accounts-and-recipients).

If setup stopped partway, check which step succeeded before retrying:

- **Realm exists but contact fields are required.** Inspect the native profile. Through private Keycloak administration, import `package/realms/shutterspool-user-profile.json` if the intended profile is missing. Resolve any pending email verification through the provider.
- **Bootstrap account has no password.** Keep Server stopped. A trusted Keycloak operator must verify the configured subject, set its password privately, then rerun `docker compose run --rm --no-deps keycloak-reconciler`. Restarting cannot replace a removed password.

For external OIDC, configure discovery/JWKS, a public client with authorization code + PKCE S256, the API audience, CORS and exact `/auth/callback` and `/auth/signout` URLs on the app origin. ShutterSpool needs no provider administration credential. Verify claims, refresh and sign-out with the chosen provider. Local grants follow the verified issuer and subject. Matching emails or provider roles cannot transfer them. Rebind deliberately if an identity changes.

Sign-out clears the local session. An unavailable end-session endpoint can leave the provider session active, and already-issued access tokens last until expiry.

### Bundled Keycloak session policy

Web, Server and enrollment clients lose `offline_access` during reconciliation. Existing offline grants for those clients can no longer refresh. Ordinary browser sessions keep their configured limits.

With `SHUTTERSPOOL_APP_ORIGIN` set, the bundled mobile client can request offline access. Its five-minute access tokens can refresh for up to 90 days of inactivity or 365 days in total. The realm limits also apply to operator-managed offline clients. Their scope assignments are preserved.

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

Use trusted TLS, WebSocket support and correct forwarding headers on the public proxy. Route the app to Server port 8080. Send `X-Forwarded-Proto: https` for HTTPS and WebSocket upgrades so the live hub can verify the browser origin. Leave the callback on private port 8081. The bundled Traefik and nginx examples do this; Traefik uses its file provider without Docker socket access.

An existing proxy serving bundled Keycloak also needs the dedicated `<COMPOSE_PROJECT_NAME>-identity-proxy` network to reach Keycloak port 8080. Keep Keycloak off Server’s trusted proxy network. On both networks, exclude unrelated clients and have the proxy overwrite forwarded host, port, protocol and client-address headers. [Keycloak proxy trust guidance](https://www.keycloak.org/server/reverseproxy#_trusted_proxies)

## Camera profiles

The default core enables modern explicit FTPS. A separately generated all-edge core enables the qualified trusted-LAN legacy/plain options; select it only when deliberately exposing those profiles.
Replace the first `compose.yaml` entry in `COMPOSE_FILE` with `profiles/all-camera-edges.yaml`; retain the selected component and proxy entries.
For this nested core, use `docker compose --project-directory .` for every command from the extracted package root so configuration and secret mounts resolve there.
An enabled edge may exist before any Source; Source changes never create services.
Modern defaults: control 2121, passive 2122–2137; legacy: 2138 and 2139–2154; plaintext: 2155 and 2156–2171.
Match published control/passive ports to the graph and advertised camera-reachable IPv4 address.

The packaged graph supports up to 16 simultaneous camera uploads per workspace. The initial file cap is 2 GiB and the starting reservation is 64 MiB within the workspace's allowance. Set `DefaultUploadBytes` (or its fallback `MaximumUploadBytes`) and `InitialUploadBytes` under `ShutterSpool:CameraIngress` in `config/appsettings.Production.json` to initialize workspaces without saved upload preferences. Existing workspaces with a saved file cap and slot count start with the previous 64 MiB reservation preference. Changing deployment defaults does not reset saved workspace choices.

To offer more slots, size the total connections, per-host connections and passive range on each enabled edge. Match the published ports to those ranges. In a Compose override, set Server's `ShutterSpool__CameraIngress__EdgeTransferCeiling` to the smallest effective edge limit, up to 128. Set `MaximumConcurrentTransfers` and `MaximumSessionsPerSource` in the Server configuration to initialize the workspace slot count. Adjust all three workspace preferences in **Settings → Storage** after startup. Changing the edge connection ceiling requires restarting the affected instance.
HTTP reverse proxies do not provide FTPS routing. Only explicitly selected paths belong in firewall/NAT rules.
Invalid certificates never enable plaintext fallback.
Drain before profile withdrawal using the [maintenance procedure](operations/README.md#stop-writers-before-capture); retain Source settings and recovery custody on timeout.

## Backup, restore and upgrades

[Stop writers and take a complete backup](operations/README.md#stop-writers-before-capture). If you run external services, include their owners in the backup and upgrade. Check the release’s supported versions and settings.

### Fresh setup and key custody

Use new databases and storage when the manifest says `fresh-install-only`. Keep the older installation and its keys intact. If startup reports an incompatible schema or key, stop. Follow the [older installation procedure](operations/README.md#moving-from-an-older-pre-alpha-installation) or, for a named compatible predecessor, [upgrade and rollback](operations/README.md#upgrade-and-rollback).

Before restoring anything, [check recovery eligibility](operations/README.md#supported-recovery-boundary). An earlier backup cannot be used after privacy erasure or when the erasure history is uncertain.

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
