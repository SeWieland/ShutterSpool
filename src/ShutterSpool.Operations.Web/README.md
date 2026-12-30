# Operations dashboard

The [operations host](../ShutterSpool.Server/README.md#build-and-generated-contracts) serves this static Nuxt UI application on its own HTTPS origin. It uses the host-only operator cookie. Keycloak redirects, authorization, antiforgery validation and access to the private executor stay in .NET.

After [checkout setup](../../docs/site/content/develop/index.md#prepare-the-checkout), run from this directory:

```sh
npm ci --engine-strict --ignore-scripts
npm run typecheck
npm test
npm run build
```

[Start the dashboard in Aspire](../../docs/site/content/develop/index.md#try-the-operations-dashboard-locally). Development reads `.output/public`. The [Server image](../../deploy/Server.Dockerfile) copies those files to `operations-ui`, outside the participant web root.

After changing dashboard endpoints, build Server and run `npm run generate-client` here. Kiota replaces `app/api` from the [operations document](../ShutterSpool.Server/openapi/ShutterSpool_Server_operations.json). Keep handwritten code outside that directory.
