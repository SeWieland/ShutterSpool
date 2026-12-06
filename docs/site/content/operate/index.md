---
title: Operate
description: Install the release on one Docker host, confirm a transfer and recover the installation.
---

## Check a release package before installation

[Verify and extract the package](../../../../deploy/README.md#get-a-published-release), then configure the bundled workspace and confirm your first FTPS delivery. Keep the ZIP with its matching manifest, instructions and images for an outage.

## Maintain an existing installation

- [Replace certificates after draining transfers](../../../../deploy/certificates/README.md#controlled-replacement).
- [Stop writers and take a complete backup](../../../../deploy/operations/README.md#stop-writers-before-capture).
- [Check recovery eligibility](../../../../deploy/operations/README.md#supported-recovery-boundary) before restoring an isolated copy or rolling back.
- [Check the manifest's supported predecessor](../../../../deploy/operations/README.md#upgrade-and-rollback) before upgrading.
