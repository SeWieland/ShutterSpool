---
title: Install ShutterSpool on one Docker host
description: Use the release ZIP for your edition. It contains the installation instructions and the procedures you will need during an outage.
---

## Check a release package before installation

1. [Verify and extract the package](../../../../deploy/README.md#get-a-published-release).
2. [Configure and start the bundled workspace](../../../../deploy/README.md#configure-and-start).
3. [Check available capacity and confirm your first FTPS delivery](../../../../deploy/README.md#confirm-a-transfer).

Keep the ZIP with its matching manifest and cache the pinned container images for an outage.

## Monitor workspaces and assign a first Owner

The host administrator can [enable the optional operations dashboard](../../../../deploy/operations/README.md#operations-dashboard). It uses a dedicated operator realm and hostname.

| Role | Authority |
| --- | --- |
| Operator | Read instance settings, workspace names, capacity and aggregate counts. Provision a prepared slot and assign its first Owner during a host maintenance window. |
| Workspace Owner or Administrator | Invite participants to their workspace. Only Owners can appoint other Owners. |
| Host administrator | Control the installation, storage, databases and identity services outside the application. |

Operations grants no workspace membership, media access or deletion controls. Removing the operator role can leave access until the current signed token expires.

## Maintain an existing installation

- [Replace certificates after draining transfers](../../../../deploy/certificates/README.md#controlled-replacement).
- [Stop writers and take a complete backup](../../../../deploy/operations/README.md#stop-writers-before-capture).
- Before [privacy erasure](../admin/retention.md#permanent-deletion-and-privacy-erasure), check all original variants and active preservation holds. Stop on an unresolved hold. An erasure also rules out recovery from earlier backups.
- Before staging a restore, [check recovery eligibility](../../../../deploy/operations/README.md#restore-into-an-isolated-candidate). If the backup or erasure history is uncertain, leave the original intact and the candidate sealed.
- [Check the manifest's supported predecessor](../../../../deploy/operations/README.md#upgrade-and-rollback) before upgrading.

## Apply saved preview settings

Restart Server after an Owner or Administrator [reviews and saves preview settings](../admin/storage.md#set-preview-storage-and-sizes). Follow the package guide to [block new traffic and drain the camera edges](../../../../deploy/operations/README.md#stop-writers-before-capture) while Server is still running. Once the edges have exited cleanly, restart Server. Restore the camera edges and reopen traffic after Server is healthy.

For a packaged installation, set operator preview options under `ShutterSpool:Preview` in `config/appsettings.json`.

Server defaults to warming Grid and Detail after a primary JPEG is grouped. Set `ShutterSpool:Preview:PrewarmMode` to `GridOnly` to warm Grid alone or to `Off` to generate both on demand. Server continues to honor either saved configuration on upgrade. Set `ShutterSpool:Preview:MaxConcurrentBackgroundGenerations` to a number from 1 to 128 to cap concurrent background preview generations across all workspaces in the Server process. The defaults allow three total renderer operations and two background generations. Each workspace runs at most one background generation at a time. The Server reserves at least one renderer slot for interactive work. If `ShutterSpool:Preview:MaxConcurrentGenerations` is set to one, the Server generates previews on demand.

For a small installation, set `ShutterSpool:Preview:AggregateMemoryCacheBytes` to a positive byte count up to 8 GiB in Server configuration. This caps retained memory preview bytes across all workspaces in each Server process. After restart, a saved workspace budget above the ceiling runs at the lower limit while its saved value stays visible in **Settings → Storage**.
