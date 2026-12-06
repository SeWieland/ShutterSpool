---
title: Install ShutterSpool on one Docker host
description: Use the release ZIP for your edition. It contains the installation instructions and the procedures you will need during an outage.
---

## Check a release package before installation

1. [Verify and extract the package](../../../../deploy/README.md#get-a-published-release).
2. [Configure and start the bundled workspace](../../../../deploy/README.md#configure-and-start).
3. [Check available capacity and confirm your first FTPS delivery](../../../../deploy/README.md#confirm-a-transfer).

Keep the ZIP with its matching manifest and cache the pinned container images for an outage.

## Maintain an existing installation

- [Replace certificates after draining transfers](../../../../deploy/certificates/README.md#controlled-replacement).
- [Stop writers and take a complete backup](../../../../deploy/operations/README.md#stop-writers-before-capture).
- Before [privacy erasure](../../../../docs/retention.md#permanent-deletion-and-privacy-erasure), check all original variants and active preservation holds. Stop on an unresolved hold. An erasure also rules out recovery from earlier backups.
- Before staging a restore, [check recovery eligibility](../../../../deploy/operations/README.md#restore-into-an-isolated-candidate). If the backup or erasure history is uncertain, leave the original intact and the candidate sealed.
- [Check the manifest's supported predecessor](../../../../deploy/operations/README.md#upgrade-and-rollback) before upgrading.
