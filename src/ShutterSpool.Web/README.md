# ShutterSpool.Web

The Nuxt/Vue browser client owns Sources, Curation, Gallery and Delivery presentation. Server serves the production static app and remains authoritative for access, workflow state and preview/download requests. Use [PRODUCT](../../PRODUCT.md), [DESIGN](../../DESIGN.md) and [UI guidance](../../docs/contributing/ui.md) for visible changes, and the [workspace access view](../../docs/site/content/develop/architecture.md#when-may-a-protected-read-return-media) for request scope.

## Build and check

Use the [Developing setup](../../docs/site/content/develop/index.md#prepare-the-checkout) to restore the checkout. Run these commands from this directory.

```sh
npm ci
npm run typecheck
npm test
npm run build
```

Build copies static output to Server's `wwwroot` and checks asset budgets. Build, dev and typecheck need Docker Hub to resolve the pinned SFTPGo image's attribution. `npm test -- --project nuxt` uses synthetic attribution and runs without that lookup.

After an HTTP contract change, build [Server's OpenAPI document](../ShutterSpool.Server/README.md#build-and-generated-contracts), then run `npm run generate-client` here. It replaces `app/api`; keep handwritten code outside it. Generation from the same document must be deterministic.

If Windows reports a file lock during `npm ci`, stop the Web resource with `aspire resource web stop` from AppHost (or stop the owned AppHost), then retry. If npm blocked esbuild's postinstall, approve it with `npm install-scripts approve esbuild` and retry.

## Workspace and state

The shell confirms access before mounting workspace content. Keep scope explicit in generated API requests, private preview access and the live hub. Use the capability flags returned by Server; clear private state on account/workspace change or revocation.

### State ownership and lifetimes

`OperationalWorkspace` coordinates navigation and the active photograph. [Composables](app/composables) own browsing, a visit's curation drafts, viewer interactions and personal preferences. Cancel obsolete reads and fence late responses by their request and access scope. Live events are hints to reread authorized state.

### Browser preferences

`localStorage` contains account-scoped display preferences and filters. Keep Gallery and Curation settings independent. Hydration must preserve a newer saved record and never transfer one account's pending writes to another.

### Security and concurrency constraints

Keep bearer tokens, private previews and curation drafts in memory; short-lived OIDC transaction state is tab-scoped. Preserve unsaved intent during reconciliation and require explicit conflict resolution. Coalesce curation edits per Capture; an uncertain command requires an authoritative reread before retry. Closing a read cannot establish a write's outcome. Keep credential entry write-only and removal or erasure decisions server-authorized.

## Run and sign in

**Profile → About & licenses** shows the installed product version. The released image builds the SPA and Server from the same version and commit inputs that identify the Compose package. **Profile → Documentation** and camera setup Help hand the installed tag to the [manual's versioned entry points](../../docs/site/README.md#author-content). Development builds use the system Git installation to show their source revision. For a different installation, set `SHUTTERSPOOL_GIT_EXECUTABLE` to the absolute path to Git.

Link to `/?login=1` on the application origin to open interactive sign-in directly. The app removes the login flag before sending the browser to the identity provider.

Use the [Developing lifecycle](../../docs/site/content/develop/index.md#check-the-running-workspace) for the Server-served SPA. For a trusted-phone check, use HTTPS for both the app and issuer and follow the [operator identity setup](../../deploy/README.md). Preserve the exact redirect and sign-out origins, PKCE S256 and previously provisioned workspace grants. Use the hub logging constraints in the [operator guide](../../deploy/operations/README.md) when testing through a proxy.
