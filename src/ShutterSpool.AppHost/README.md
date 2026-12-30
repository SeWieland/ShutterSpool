# ShutterSpool.AppHost

AppHost wires the local Server, Web, PostgreSQL, Valkey, Keycloak, Imaginary and opt-in camera edges. Publish mode builds the Compose resource graph. Use the [project dependency view](../../docs/site/content/develop/architecture.md#where-may-server-reference-infrastructure) to locate each owner.

## Build a Compose package

[ComposePackage](ComposePackage.cs) adds file secrets, persistent volumes and private callbacks to the Aspire graph. The [package builder](../../tools/build-release.py) combines it with additive Compose components and offline guides. The Server image serves the production Web assets.

Use the SDK in [global.json](../../global.json), the CLI pin in the [release tool manifest](../../.github/.config/dotnet-tools.json), Python and [Web's Node and npm versions](../ShutterSpool.Web/package.json). Hydrate Git LFS. From the repository root, use the manifest digest of an already built Linux amd64 Server image for the selected version and checkout HEAD.

```sh
python3 tools/build-release.py --version 0.1.0-alpha.1 --revision <exact-commit-sha> --image-digest sha256:<image-digest> --output <new-output-directory>
```

The builder validates HEAD and pins the supplied digest. Verify the image source identity before running it. See [package checks](../../tests/README.md#public-python-and-shell-checks), [installation](../../deploy/README.md) and [the release workflow](../../docs/contributing/release-policy.md#publish-from-a-version-tag).

## Start the development environment

Follow the [Developing startup guide](../../docs/site/content/develop/index.md#prepare-the-checkout) for the required secrets, Aspire lifecycle and first check. The bundled identity uses the [native Keycloak login theme](Themes/README.md). Local browser callbacks use the exact Server origin `http://localhost:5089`; if it changes, update [the realm client definition](Realms/shutterspool-web-client.json) and retain exact routes and PKCE S256.

## Prepare a local Android sign-in test

Expose Server and Keycloak at trusted HTTPS origins reachable from the emulator. Before provisioning a fresh workspace, set `ShutterSpool:Security:MobileOrigin` to the Server origin and `ShutterSpool:Development:IdentityOrigin` to the Keycloak origin. Supply canonical origins without paths or trailing slashes. The existing grant retains its original issuer, so changing the issuer does not rebind a workspace.

The test APK needs the [Android association](../../deploy/README.md#android-sign-in-with-bundled-keycloak) for live browser return. See [synthetic Android checks](../ShutterSpool.Mobile/README.md#verification-boundaries) if that callback is unavailable.

## Development workspace

To [try operations with real Keycloak sign-in](../../docs/site/content/develop/index.md#try-the-operations-dashboard-locally), enable the optional development resources before starting Aspire. The dashboard waits for the control registry and its own operator realm so that you can inspect readiness even when Server fails to start.

The one-off `workspace-databases`, `workspace-control-init` and `workspace-provision` resources prepare separate control and Studio databases before Server starts. Inspect the first failed resource on startup. The generated runtime credentials belong with the volume, just as the administrator subject belongs with the provisioned grant. If Keycloak reports an existing username with a different subject, verify the existing account ID. Preserve credentials and grants while correcting the setup.

PostgreSQL uses port 54329 and Keycloak 8082. Set `ShutterSpool:Development:DatabasePort` or `ShutterSpool:Development:IdentityPort` before first setup if a port is occupied. `ShutterSpool:Development:RootPath` selects the parent of `studio` (default parent `.data/workspaces-dev` at the repository root). Studio has a 10 GiB application allocation. Ordinary development directories do not qualify native filesystem quotas.

Keep legacy databases, workspace directories and keys intact. Follow [workspace provisioning](../../deploy/operations/README.md#workspace-provisioning) to add a workspace and [database upgrades](../../deploy/operations/README.md#upgrade-databases) for schema recovery.

## Camera ingress

Camera profiles default to disabled. Follow [development FTPS setup](CameraFtps.md) if you need to connect a camera. Editing a Source does not require restarting Aspire.
