---
title: Operate
description: Choose a release package and keep its setup and recovery instructions with it.
---

## Check a release package before installation

1. Download the package and verify its checksum using the [release instructions](../../../../deploy/README.md#get-a-published-release). Extract it only after verification and read its bundled README. Check that the release tag matches the package manifest.
2. Keep the bundled certificate and recovery instructions. Use the procedures shipped with that package during an outage.
3. Before reusing an existing host, read the matching recovery and compatibility notes. Stop if the database, keys and spool copies are from different recovery points.

See the [installation overview](../../../../deploy/README.md#tldr) and [maintenance and recovery procedures](../../../../deploy/operations/README.md) in this source revision.
