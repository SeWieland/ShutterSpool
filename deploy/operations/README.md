# Provision, maintain and recover an installation

Use a maintenance window and standard Docker, PostgreSQL and archive tools.
Commands run from the extracted package directory on Linux/WSL2 with the installation's complete `COMPOSE_FILE` selection.
Use a privileged operator shell where file ownership requires it, and `umask 077` for backup work.
Never use `down -v`, volume pruning or a fresh database with an old spool to repair startup.

Examples below cover bundled PostgreSQL and Keycloak.
External-service owners provide equivalent database/role and identity custody during the same application shutdown interval.
Do not stop a shared external IdP or dump unrelated databases: preserve that issuer under its provider's recovery procedure.
Valkey and previews are disposable; destination storage has separate custody.

Every installation has a control database and one or more workspace databases and storage allocations.
Back up all of them, matching keys/configuration and required identity state in the same stopped-writer interval.
Keep each dump and storage copy identified by workspace name; preserve its internal identity markers, restricted roles and allocation boundary.
Do not restore one workspace independently or combine registry and tenant state from different recovery points.

## Workspace provisioning

One Server serves up to 32 workspaces. A personal installation follows the same procedure with one workspace.
The operator chooses unique names such as `studio`; ShutterSpool generates the internal workspace and storage IDs.
There is no adoption of an older installation. Keep existing databases, media and keys intact when creating fresh state.

### Prepare the boundaries

Stop Server and all edges. Use empty control and workspace databases with a migration owner, distinct restricted runtime logins and no PUBLIC access. Runtime roles may connect only to their own database and must lack ownership, role inheritance, DDL and privileged attributes. Verify the initial Owner's exact issuer/subject and the setup operator. Prepare a separate empty, filesystem-enforced allocation for each workspace. The sum of allocations must fit usable host capacity after reserves.

For the bundled PostgreSQL example, `package/workspace-databases.sql` creates `shutterspool_control` and `shutterspool_studio`, the migration owner and the two runtime roles.
Supply `CONTROL_RUNTIME_PASSWORD`, `STUDIO_RUNTIME_PASSWORD` and `MIGRATION_PASSWORD` as exported environment variables through your private secret-management process; do not place their values in command history.
Start only PostgreSQL, then prepare the databases:

```sh
docker compose up --detach --wait postgres
docker compose exec -T -e CONTROL_RUNTIME_PASSWORD -e STUDIO_RUNTIME_PASSWORD -e MIGRATION_PASSWORD postgres \
  sh -c 'exec psql -U "$POSTGRES_USER" -d postgres' < package/workspace-databases.sql
unset CONTROL_RUNTIME_PASSWORD STUDIO_RUNTIME_PASSWORD MIGRATION_PASSWORD
```

The script preserves existing passwords and databases. Its example names must match the connection strings in the secret JSON files below.
Use normal PostgreSQL administration for additional workspaces or an external database server.

### Configure once

Use the supplied example names or change every matching database, workspace definition and connection. Keep credentials out of the shared base.

| File under `config/` | Supply |
| --- | --- |
| `appsettings.json` | Shared `ShutterSpool:Workspaces:UsableCapacityBytes` and each definition's `AllocatedBytes`, `StorageRoot`, `OwnerIssuer`, `OwnerSubject` and `SetupOperatorIdentity`. Match the container target in both workspace mounts. |
| `appsettings.Production.json` | Runtime connection strings for `shutterspool-control` and `Workspaces:studio:Runtime`, plus runtime secrets. |
| `appsettings.Maintenance.json` | The same runtime connections and encryption keys, plus `shutterspool-control-migration` and `Workspaces:studio:Migration` connections for those databases. |

All connection strings belong under `ConnectionStrings`. Only maintenance receives migration credentials. Both services run as UID/GID 1654.

For another workspace, add its shared definition and matching private connections, plus a separate allocation mounted in both services. Create its restricted roles and database. For WebDAV, enable `webdav` in `ShutterSpool:Destinations:EnabledKinds`. Private addresses require an explicit `ShutterSpool:Destinations:WebDavEgress:AllowedPrivateNetworks` CIDR. Keep certificate validation and no redirects. Apply [camera profile](../README.md#camera-profiles) changes with writers stopped.

### Initialize and provision

Validate Compose, start the required database service, then initialize the registry and named workspace:

```sh
set -eu
docker compose config --quiet
docker compose up --detach --wait postgres
docker compose run --rm --no-deps maintenance --workspace-control-init
docker compose run --rm --no-deps maintenance --workspace-provision studio
```

For external PostgreSQL, use its normal service procedure instead of starting `postgres`.
One-off maintenance commands publish no service ports. The optional provisioning window serves only a private Unix socket until stopped.
Only start the normal graph after every workspace provisions successfully.

On interruption retry the same name, databases, storage and verified identities. A conflict, unknown nonempty root or failed audit leaves setup incomplete. Preserve original data and markers. Startup validates schema, roles, keys and storage identity before recovery. Restart cannot replay a removed Owner grant.

## Operations dashboard

The optional dashboard runs the same Server image in a separate process. It serves its own static Nuxt build and API even while the participant Server is stopped. No Node runtime is required. Leave the overlay out to keep the usual command-line workflow. Use a separate HTTPS hostname for operations. Never route it under the participant site.

### Enable the dashboard

1. Prepare the [databases, allocations and shared configuration](#prepare-the-boundaries). Initialize the control registry once. For an empty slot you want to provision in the dashboard, set `DashboardProvisioning` to `true` and `OwnerSubject` to `""` in its shared definition. Keep `OwnerIssuer` identical to the participant authority. The dashboard supplies the setup operator from sign-in. Keep existing workspace definitions intact.
2. Choose the exact browser origin, for example `https://operations.example.org:9443`. Replace both occurrences of `https://operations.example.invalid` in `config/operations-realm.json` with that origin, without a trailing slash. In Keycloak **Create realm**, import the edited file once. In the new realm create an operator account, set its credentials and assign the **operator** realm role. Keep participant accounts in their original realm.
3. In `config/appsettings.Operations.json`, set `Origin`, the new realm's public HTTPS `Authority` and the client secret from **Clients → shutterspool-operations → Credentials**. Copy only the control and workspace runtime connection strings from Production. Protect this file like the Production secret. Never mount Production or Maintenance settings, Docker or workspace storage in operations.
4. Append `:components/operations.yaml` to `COMPOSE_FILE` in `.env`. Run these commands from the package root. The socket directory must be private to UID 1654.

   ```sh
   install -d -m 0700 -o 1654 -g 1654 operations/run
   docker compose config --quiet
   docker compose up -d --no-deps operations
   ```

5. Terminate trusted HTTPS on your own proxy and forward to `http://127.0.0.1:8091` on the host. Preserve the exact browser Host including any nonstandard port. Set `OPERATIONS_PORT` to change this loopback port. Exclude callback query strings from proxy logs. The browser and operations container must both reach and trust the operator issuer. For SSH access, listen for TLS on host loopback only, map the dashboard hostname to workstation loopback and forward the TLS port, for example `ssh -N -L 127.0.0.1:9443:127.0.0.1:9443 operator@host`. Open the configured HTTPS origin.

**Bundled Keycloak** needs one additional realm route on the identity host. For Traefik, in `package/traefik/dynamic.yml` add ``PathPrefix(`/realms/shutterspool-operations/`)`` as another alternative inside the identity rule's parentheses. For nginx, duplicate the `location /realms/shutterspool/` block in `config/nginx.conf` with the prefix `/realms/shutterspool-operations/`. Keep administration and master realm routes private. Reload the selected proxy and verify the operator issuer's `/.well-known/openid-configuration` from the workstation and the operations network before signing in.

Use **Refresh** to sample again. **Server ready** reflects the Server readiness endpoint at check time. **Ready** beside a workspace means provisioned. Expect the Server to be unreachable during a provisioning window. Missing database readings and stale storage samples do not establish free space or authorize deletion. Shared settings exclude service overrides. Removing the operator role takes effect by expiry of the current access token. Sign out after use.

### Provision a prepared slot

1. Have the participant realm administrator verify the intended person and their exact user ID in the participant Keycloak realm. Record their assent outside the dashboard before granting access. For trials record acceptance of the trial agreement. To also require terms for later invitations, [publish invitation terms](#require-terms-for-a-new-workspace).
2. Block traffic to the participant site while keeping the identity and operations hosts reachable. Use only the edge drain and Server stop commands from [the backup shutdown procedure](#stop-writers-before-capture). Verify normal exits. Leave the proxy, PostgreSQL, Keycloak and operations running. Keep other maintenance and workspace writers stopped. Open a separate shell for one named slot.

   ```sh
   docker compose run --rm --no-deps maintenance --workspace-window studio
   ```

3. Refresh operations. Under **First Owner setup**, check the slot, allocation and participant issuer. Enter the verified lowercase Keycloak UUID, confirm assent and provision. No invitation or password is sent. The participant signs in to the normal site with their existing account.
4. On refusal or lost response keep traffic closed. Refresh and ask the database administrator to check the following in the named workspace database. Compare the single result privately with the verified participant issuer and UUID. Reopen only when the workspace is **Ready** and the grant matches. If setup is incomplete, retry only with the same slot, manifest, terms and identity. Stop on any conflict. A new window invalidates old forms. Completed setup cannot replace an Owner.

   ```sql
   SELECT g."Issuer", g."Subject", g."Role", g."IsActive"
   FROM workspace_access_operations AS a
   JOIN authorization_grants AS g ON g."Id" = a."TargetId"
   WHERE a."Kind" = 'operator-setup';
   ```
5. After success stop the window with Ctrl+C. Keep the empty configured subject for dashboard slots. The registry retains the original assignment. Complete the usual allocation, recovery and health checks before reopening traffic. Include the new database and storage in every backup. Protect the operations secret and operator realm with the rest of the installation. Exclude the transient `operations/run` socket from backups.

### Require terms for a new workspace

Before provisioning, set `ShutterSpool:Workspaces:Definitions:<name>:RequireInvitationTerms` to `true` and supply the reviewed plain text in `InvitationTermsText` under the same prefix. Recipients review and accept the current text when they join.
The exact UTF-8 text determines the version (lowercase SHA-256). An empty text leaves invitations waiting for terms.
The runtime database role can read the published text. Only stopped-writer maintenance can replace it.
To revise it, set the new text in the manifest and run the following command using the current workspace ID and published version. Use `unpublished` for the first publication after an empty text.

```sh
docker compose run --rm --no-deps maintenance --workspace-terms "$name" "$workspace_id" "$expected_version"
```

For a newly provisioned, empty workspace with published terms, the operator can apply initial automatic removal settings before assignment.
Keep writers stopped and verify the allocation, pressure watermark, recovery target and Trash duration. Pass the watermark and target in bytes and the Trash duration in hours.

```sh
docker compose run --rm --no-deps maintenance --workspace-retention-defaults "$name" "$workspace_id" "$high_bytes" "$target_bytes" "$trash_hours"
```

This command checks the existing retention impact and requires known zero occupancy, zero reservations, an active quota matching the allocation, the initial Owner and no invitation history, Sources or destinations.
An occupied workspace uses the ordinary retention settings and impact review.

### Upgrade databases

Before stopping writers, check `upgradeBaseline` in the candidate's `release-manifest.json`. Its `publishedRelease` must match the installed manifest's version prefixed with `v`. A fresh-install-only package, a different predecessor or an incompatible pre-alpha schema requires a [fresh installation](#moving-from-an-older-pre-alpha-installation). Preserve the existing databases, media and keys.

For a matching predecessor, follow [Upgrade and rollback](#upgrade-and-rollback). Run the command below only when `tenantMigrations` is `true`. When it is `false`, continue with package validation there.

After [stopping writers](#stop-writers-before-capture) and capturing an eligible complete backup:

```sh
docker compose run --rm --no-deps maintenance --workspace-upgrade
```

Server holds `.shutterspool-writers.lock` in each root for its lifetime; maintenance must acquire those same leases.
Operator changes serialize through the control database, while EF/Npgsql handles migration locking.
These safeguards do not stop unrelated tools. Keep the instance closed after any failed upgrade, identity, key or recovery check.
Repair forward or restore a complete eligible set under the [recovery boundary](#supported-recovery-boundary).
The workspace-role migration preserves existing grants and their active/inactive state, assigning them Owner authority to retain their prior administrative access. It starts Viewer visibility at released, non-rejected Active Captures and preserves existing media and workflow state.
Review current Owners after upgrading. The migration deliberately refuses a downgrade that would discard role or access-audit state; repair forward or restore a complete eligible recovery set.

The Viewer JPEG migration adds an off-by-default setting to each workspace database and preserves its current Viewer visibility policy.
Apply it through the stopped-writer upgrade above before starting a Server that requires the new schema.

### Resize an allocation

Stop writers, adjust and qualify the filesystem boundary, and change the definition's `AllocatedBytes` to the new value.
Then record the change, supplying the expected previous value:

```sh
# Example: grow studio from 2 GiB to 4 GiB.
docker compose run --rm --no-deps maintenance --workspace-allocation studio 2147483648 4294967296
```

The command checks the previous allocation, total capacity, saved workspace quota and retained bytes/reservations; an already-applied retry succeeds.
Lower the workspace quota through its normal impact-confirmed settings flow before shrinking, and never shrink a filesystem below retained data.
The command records a budget; it does not resize storage or delete media.

Workspace quotas cannot exceed their allocation or disable its cap. Receive, original, quarantine, temporary-copy and preview writes stay within that boundary.
Unused allocation cannot be borrowed; physical free-space checks still apply.
Application tests do not establish filesystem enforcement, power-loss recovery or hosted readiness; qualify those on the selected platform.

### Retire a workspace registration

Confirm the operator's authority to clear the exact assignment. Record the operation ID, assignment, workspace ID, storage identity, database and container root in the operator's durable maintenance record. Stop all writers and keep the installation sealed throughout retirement and any subsequent disposal. Resolve pending deliveries, ingest, preservation commitments and erasure work first.

```sh
# Check the current registration and commitments before recording destructive intent.
docker compose run --rm --no-deps maintenance --workspace-retire-check "$name" "$workspace_id" "$storage_identity" "$database" "$storage_root"
# After authorization and the recovery checkpoint, repeat the checks and withdraw the registration.
docker compose run --rm --no-deps maintenance --workspace-retire "$name" "$workspace_id" "$storage_identity" "$database" "$storage_root"
```

The command takes the control maintenance lock and workspace writer leases. It verifies the manifest, registry, tenant database and storage marker before removing the registration and its camera routes together. Other tenants and shared identity-provider accounts retain their registrations and data. A lost response can be reconciled by repeating the original command while the old database, root and configuration are still intact.

Record successful deregistration before disposing of any database, role, files or secrets. Physical disposal requires separate exact-target authorization and verification. Keep the installation sealed on an ambiguous result. Reprovision against empty storage and a fresh database with new credentials, then qualify the new workspace and recovery boundary before admission.

## Prepare invited accounts and recipients

Owners and Administrators invite members by email. The verified recipient signs in, reviews the workspace and role and chooses to join. Native account setup and local workspace membership are separate.

### Configure the enrollment service

Bundled Keycloak supplies the confidential `shutterspool-enrollment` service client, the `kc-admin-api` default scope and `realm-management/manage-users`. This grants broad realm user management. Protect its credential for backend use only. An independently operated Keycloak needs equivalent configuration. Other OIDC providers support sign-in but need separate enrollment.

Set `ShutterSpool:KeycloakEnrollment` in shared settings with `ServerUrl` reachable from Server, the exact public realm `Issuer`, `Realm` and `ClientId`. Set `ClientSecret` in Production JSON and the matching reconciler secret file. Keep these out of browsers and workspace settings.

### Configure native email

In Keycloak **Realm settings → Email**, configure an approved sender, SMTP over TLS and protected credentials. For Resend use `smtp.resend.com`, port 465 with SSL, username `resend` and its API key as password. Verify delivery privately before inviting people. Enable `resetPasswordAllowed` only if you intend native email password recovery. Initial Owner sign-in needs no SMTP on a fresh bundled realm. Reconciliation preserves existing native account security policies.

### Understand setup and retry outcomes

Read the saved invitation separately from setup email status. On **setup email failed**, inspect backend reachability, realm, service account and native SMTP. Resolve disabled, ambiguous or incorrectly configured accounts in trusted identity administration. Use **Retry account setup email** on the saved pending offer. An uncertain submission may already have reached the mailbox. Never copy setup tokens into application URLs or logs.

New accounts complete email verification and password setup at Keycloak. Existing accounts keep their passwords, MFA and pending actions. Verified accounts without required actions can join without setup email. A pending offer expires after 24 hours independently of native setup links. Renew a pending, expired or cancelled offer to update its role, lifetime and revision. Removing a member or cancelling an unused offer leaves the global account intact.

## Owner login recovery

Recover access to the same existing Owner identity through the identity provider's native self-service recovery or trusted administration. Preserve its exact issuer and subject so the existing local membership still applies. If another Owner can sign in, that Owner can use **Settings → Members** to manage existing memberships, with separate confirmation for Owner promotion and protection for the last active Owner.

Native recovery depends on the provider and configured account factors; email recovery requires SMTP. The operator is responsible for trusted identity administration and its attribution. An identity-provider administrator or realm role alone grants no local workspace Owner authority. Application audit records the authenticated principal; it cannot establish which operator used provider impersonation or another identity-administration facility.

If no existing Owner identity can be recovered, a trusted application/database operator may repair the workspace grant manually as exceptional maintenance. This requires privileged access and responsibility for the exact principal, workspace, remaining Owners and current authorization state. ShutterSpool supplies no custom recovery command, request, representative/contact registry or notification workflow.

With the independent recovery checkpoint enabled, direct database repair bypasses the access revision recorded by normal membership changes. Keep writers, outbound delivery and admission fenced while the independent authority verifies the intended grant change and reconciles the resulting access state. If the authority has no supported reconciliation path, keep the installation sealed until the operator can establish trusted state.

Initial Owner provisioning remains explicit, locally audited and independent of SMTP. Ordinary restart cannot take over a workspace or replay its initial grant. Keep a current authorization checkpoint outside backups and reconcile current memberships and credentials before reopening restored state; an older database alone cannot establish current authority.

## Supported recovery boundary

This package supports recovery of a complete consistent backup when no privacy erasure has occurred since its recovery point.
Recovery from a backup predating erasure, or with uncertain erasure history, is unsupported.
Existing suppression import/startup safeguards remain; never disable them to force a restore.
For the suppression startup gate set `ShutterSpool:Restore:Enabled=true`, `SuppressionSnapshotId` to the independently retained current identity and `EvidenceDirectory` under that section to the mounted evidence directory. Supply the complete current `manifest.json` and all numbered pages from outside the backup, with the matching workspace credential-protection key. A workspace without its own configured key inherits the deployment key.
Ordinary startup cannot detect arbitrary database rollback or prove supplied suppression evidence is newest.

Preserve the matching application databases, entire spool/recovery storage, configuration, deployment encryption key and required identity state together. Include the enrolled key for each workspace that has its own encryption key.
Do not regenerate missing keys. A successful dump is not restore proof.
Acknowledgements and edits after the recovery point are absent; restoring cannot undo remote deliveries.

If you enable the independent recovery checkpoint, keep writer startup, restore selection and traffic admission under your independent authority's procedure. It must confirm the archive's eligibility and verify the restored data and access revisions against its current record. The ordinary startup commands below apply to installations without that profile.

### Independent recovery checkpoint

With writers stopped, verify each workspace and storage identity and register its initial revisions with your independent authority. In `ShutterSpool:RecoveryCheckpoint`, enable `Enabled`, set a stable installation UUID in `InstallationId` and set `UnixSocketPath` to the absolute path of the authority's Unix socket. Mount it for Server and maintenance with access limited to those consumers and the operator. At first enrollment only, initialize `.shutterspool-erasure-generation` in each verified storage root to ASCII `0`.

After an interruption, a missing marker or uncertain receipt, keep writers, admission and deliveries fenced. Keep that fence when enrolling a workspace with existing erasure work. Run the maintenance reconciliation with the verified configuration and roots:

```sh
docker compose run --rm --no-deps maintenance --workspace-reconcile-checkpoints
```

Keep the installation closed until the authority confirms tenant and storage generations, access revisions and recovery eligibility. Never recreate a lost marker as a fresh enrollment.

## Stop writers before capture

1. Block new management traffic at the operator's proxy. Stop bundled `proxy` when selected.
2. Signal every enabled edge with SIGINT while Server remains available. Repeat for legacy/plain edges when enabled:

   ```sh
   docker compose kill --signal SIGINT camera-edge
   timeout 180 docker wait "$(docker compose ps --all --quiet camera-edge)"
   ```

   Inspect exit statuses and bounded logs. Timeout or abnormal termination aborts this capture attempt.
   Preserve custody and investigate; do not force-kill an unfinished transfer or claim a clean drain after the edge's 300-second grace limit cancels it.
3. Stop Server and bundled identity writers, omitting services absent from the selected graph:

   ```sh
   docker compose stop --timeout 150 server
   docker compose stop --timeout 150 keycloak keycloak-reconciler
   docker compose ps --all
   ```

   Verify normal exits and no other writers. Server's shutdown budget is 120 seconds.
   A force-killed writer needs private restart/recovery and another clean drain before capture.
4. Keep PostgreSQL running for logical dumps. Keep configuration and certificates unchanged during capture.

## Capture a complete backup

First [drain and verify all writers](#stop-writers-before-capture). If any writer remains active or its clean exit is uncertain, stop here. Choose a new private directory outside the installation with room for a complete spool copy.
Run with sufficient privileges to preserve numeric owners. Stop on every failed command:

```sh
set -eu
umask 077
backup=/secure/backups/shutterspool-2026-10-21
mkdir -m 0700 "$backup"
server_id=$(docker compose ps --all --quiet server)
test -n "$server_id"
docker compose exec -T postgres sh -c 'exec pg_dump -U "$POSTGRES_USER" -Fc shutterspool_control' > "$backup/control.dump"
docker compose exec -T postgres sh -c 'exec pg_dump -U "$POSTGRES_USER" -Fc shutterspool_studio' > "$backup/studio.dump"
docker compose exec -T postgres sh -c 'exec pg_dump -U "$POSTGRES_USER" -Fc keycloak' > "$backup/keycloak.dump"
docker compose exec -T postgres sh -c 'exec pg_dumpall -U "$POSTGRES_USER" --globals-only' > "$backup/roles.sql"
mkdir "$backup/studio"
docker cp -a "$server_id:/srv/shutterspool/studio/." "$backup/studio/"
tar -czpf "$backup/configuration.tar.gz" .env config secrets certificates callback-certificates compose.yaml profiles components proxies package
cp release-manifest.json "$backup/"
docker compose exec -T postgres pg_restore --list < "$backup/control.dump" > "$backup/control.contents"
docker compose exec -T postgres pg_restore --list < "$backup/studio.dump" > "$backup/studio.contents"
docker compose exec -T postgres pg_restore --list < "$backup/keycloak.dump" > "$backup/keycloak.contents"
tar -tzf "$backup/configuration.tar.gz" > "$backup/configuration.contents"
```

Adjust database names; omit the identity dump for an independently managed issuer.
This example covers the control database and one workspace. Repeat the workspace dump/list verification and root copy for every additional definition; the control database has no media root.
Use distinct dump and directory names so no workspace copy overwrites another. Include the fixed allocation configuration and native volume/quota setup in the recovery inventory.
Include all additional Compose overrides, external secret/certificate mounts and local destination mount configuration.
Inspect the complete copied spool/recovery inventory and numeric ownership.
Record the stopped-writer interval, package and database versions in an operator note; retain matching image/package artifacts.
The release manifest identifies artifacts, not backup completeness.

The archive and roles dump contain secrets. Encrypt the completed set under operator custody and keep recovery keys separately accessible.
Time and space grow with retained originals; a backup on the same failed disk provides no independent recovery.
For an upgrade, leave the writers stopped after verifying the recovery set and continue with [Upgrade and rollback](#upgrade-and-rollback).
At the end of a backup-only window on an ordinary installation, restart the selected graph and verify health and authenticated media access:

```sh
docker compose up --detach --wait --wait-timeout 240
docker compose exec -T server dotnet ShutterSpool.Server.dll --health-check
```

Label a failed capture incomplete. Inspect service states before deliberately resuming; preserve partial backup and original volumes.

## Restore into an isolated candidate

**Before staging a restore**, confirm no privacy erasure since capture, current suppression and access evidence, and one complete backup of all databases, roots, identity and keys from the same stopped-writer interval. If anything is missing, mismatched or uncertain, leave the original intact and the candidate sealed. [Check recovery eligibility](#supported-recovery-boundary).

For an installation with the independent checkpoint enabled, use your recovery authority's procedure to select and verify the archive. Keep the candidate isolated from the live checkpoint socket and keep Server, camera edges and delivery workers stopped during candidate verification. The database and storage staging steps below still apply. Follow your authority's procedure for writer startup and admission on the verified target.

Use the same compatible package/image, a new directory/project name and empty volumes.
Keep the original installation and backup intact. Restore configuration privately, preserving ownership, then change `COMPOSE_PROJECT_NAME` before any Compose command.
Restore the callback identity and public trust file with the matching package and ownership. Check their current validity before starting Server or any camera edge.
Before any Compose command, choose distinct free `BACKEND_SUBNET`, `PROXY_SUBNET` and `IDENTITY_PROXY_SUBNET` values: the stopped original installation still owns its networks.
Supply isolated external databases where applicable; do not retain old explicit volume names or database targets.
Keep proxy and camera edges stopped throughout validation.
If operations is enabled, remove `components/operations.yaml` from the candidate `COMPOSE_FILE` during validation. Before enabling it again, recreate the private `operations/run` directory as described in [dashboard setup](#enable-the-dashboard), retarget the operations connections to the restored databases and verify the restored operator realm, access and routing.

Before creating, starting or copying into any candidate container, prepare a fresh qualified empty host allocation for **every workspace**.
Changing the Compose project name does not change absolute bind sources: the restored `components/workspaces.yaml` still points at the original host roots.
Change each workspace's bind `source` in **both Server and maintenance**, including any additional overrides. Retain the configuration and secret mounts.
For example, after preparing a separate bounded allocation at `/srv/shutterspool-restore/studio`, change both allocation entries to:

```yaml
services:
  server:
    volumes:
      - type: bind
        source: /srv/shutterspool-restore/studio
        target: /srv/shutterspool/studio
        bind:
          create_host_path: false
  maintenance:
    volumes:
      - type: bind
        source: /srv/shutterspool-restore/studio
        target: /srv/shutterspool/studio
        bind:
          create_host_path: false
```

The container target can remain unchanged; otherwise the shared workspace `StorageRoot` must match the new target.
Inspect the fully resolved mounts privately with `docker compose --profile maintenance config` before creating containers.
Resolve every original and candidate host allocation with `realpath` and confirm the canonical paths are disjoint: none may equal, contain or be contained by an original allocation or another workspace's allocation.
Do not use a symlink or bind alias to an original allocation. Verify each candidate allocation is empty, has its qualified limit and grants UID/GID 1654 the required access.
Do not continue if any mount still reaches original storage; copying a backup into that container would overwrite the retained installation.

Start only PostgreSQL. Review the roles dump and recreate the required roles and empty databases before restoring; use the example setup script only where its names match.
Never replay cluster-wide role changes blindly into shared PostgreSQL. For the example layout:

```sh
set -eu
backup=/secure/backups/shutterspool-2026-10-21  # Set this to the verified matching backup directory.
test -d "$backup/studio"
docker compose up --detach --wait postgres
docker compose exec -T postgres sh -c 'exec pg_restore -U "$POSTGRES_USER" --exit-on-error --dbname shutterspool_control' < "$backup/control.dump"
docker compose exec -T postgres sh -c 'exec pg_restore -U "$POSTGRES_USER" --exit-on-error --dbname shutterspool_studio' < "$backup/studio.dump"
docker compose exec -T postgres sh -c 'exec pg_restore -U "$POSTGRES_USER" --exit-on-error --dbname keycloak' < "$backup/keycloak.dump"
docker compose up --no-start --no-deps server
restore_server_id=$(docker compose ps --all --quiet server)
test -n "$restore_server_id"
docker cp -a "$backup/studio/." "$restore_server_id:/srv/shutterspool/studio/"
```

Restore every additional workspace database/root during the same interval. Reestablish native allocation limits before startup.
Any failed restore leaves the candidate closed.
Compare complete spool inventory and representative original hashes with the backup, including numeric ownership.

On an ordinary installation, isolate delivery destinations or preserve their original storage identity and account for at-least-once retries before starting Server.
Server resumes workers after recovery; unpublished HTTP ports do not suppress outbound delivery.
Start only selected private dependencies and Server, without starting the proxy/edges:

```sh
docker compose up --detach --no-deps keycloak
docker compose up --detach --no-deps server
docker compose exec -T server dotnet ShutterSpool.Server.dll --health-check
```

Allow startup to finish before retrying health; inspect logs on failure without weakening validation.
Verify Source/Capture identities, curation, original hashes and delivery outcomes using a controlled private client.
Open traffic only after validation and deliberate operator cutover. Stop isolated validation candidates and preserve their volumes afterward.

## Upgrade and rollback

If the independent checkpoint profile is enabled, perform the stopped-writer upgrade and restart through the operator's recovery authority. Keep its eligibility, startup and admission checks in force throughout rollback.

1. Check that `upgradeBaseline.publishedRelease` in the new `release-manifest.json` names the installed release tag. That tag is the installed manifest's version prefixed with `v`. If the tag differs or the field is empty, stop before replacing the package.
2. [Stop writers](#stop-writers-before-capture) and [capture a complete backup](#capture-a-complete-backup). Verify the recovery set and retain it with the predecessor package. Keep writers stopped through package replacement and migration. Keep public traffic blocked at the operator's proxy or firewall throughout validation.
3. Reapply the existing Compose project name, service choices, database targets, workspace mounts, keys, configuration and identity settings to the new package. Preserve its version and pinned `SERVER_IMAGE` digest.
   Privately inspect the resolved configuration with `docker compose --profile maintenance config` before running maintenance or restarting services. Confirm Server and maintenance reach the intended databases and retained workspace allocations, and that bundled volumes still point to the installed state. Relative bind sources can change when the new package is extracted elsewhere.
   If the predecessor used HTTP callbacks, prepare the [dedicated HTTPS callback certificate and trust file](../certificates/README.md#required-files) before starting the new package.
4. If `upgradeBaseline.tenantMigrations` is `true`, run the [workspace upgrade command](#upgrade-databases) from the new package with PostgreSQL available and operator migration credentials. A value of `false` skips that step.
5. Before starting Server, preserve destination identities and account for at-least-once delivery retries. Outbound delivery can resume while public ingress is blocked, and rollback cannot undo a remote delivery.
   Start the selected dependencies, Server and HTTPS proxy with admission still restricted. Keep the configured application and issuer HTTPS origins reachable for the operator's authenticated checks, and keep issuer discovery reachable from Server. Verify health, registered databases, storage identities, keys, allocation limits and authenticated access to retained media.
   Start the enabled camera edges from the new package while camera admission is still restricted. Verify edge startup before reopening traffic. If you introduced or changed the callback HTTPS identity, follow the controlled upload check in the [certificate replacement procedure](../certificates/README.md#controlled-replacement) with public traffic still blocked.

A maintenance page alone does not stop writers.
Never run old and new Servers concurrently against one database/spool.
Failed initialization leaves the installation closed; preserve diagnostics and the pre-upgrade set.

Before rollback, confirm no intervening privacy erasure and verify the complete eligible predecessor backup, keys, access and external evidence. Stop if eligibility is uncertain. Keep live writers and delivery fenced. Use the predecessor package and [restore into a fresh isolated candidate](#restore-into-an-isolated-candidate). Rollback loses post-backup acknowledgements and edits and cannot reverse completed remote deliveries.
To roll back a callback certificate replacement, drain the edges and restore the previous valid HTTPS identity and trust generation together using the [certificate replacement procedure](../certificates/README.md#controlled-replacement).
Reconcile current memberships and credentials and account for external deliveries before admitting traffic.

## Moving from an older pre-alpha installation

There is no conversion of older layouts. Use new empty control/workspace databases and allocated roots; recreate Sources and update every device sharing their credentials.
Preserve the old databases, storage, keys, configuration and identity-provider state together.
Never edit migration history or erase existing state to force initialization.
The previous application can reopen only its original retained state; it cannot read newly ingested data from the new installation.
