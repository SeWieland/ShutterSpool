---
title: Develop
description: Verify the manual from a public source checkout.
---

## Build the manual

From the repository root, enter `docs/site` and set the source revision and install the pinned toolchain using the [manual workspace guide](../../README.md).

After installing the manual and model dependencies, run `npm test` and `npm run build`.

Open the static output at `docs/site/.output/public` with a static HTTP server. The [manual workspace guide](../../README.md) includes the Aspire entry point and the loopback preview command.

For the application itself, start with the [contributor guide](../../../../CONTRIBUTING.md) and [source map](../../../../src/README.md).
