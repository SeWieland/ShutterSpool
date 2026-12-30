---
title: Run ShutterSpool from source
description: Start the local app, sign in and open Gallery to verify that your checkout works.
---

## Prepare the checkout

Install Git with Git LFS, [.NET SDK 11.0.101](../../../../global.json), [Node.js 26 and npm 12.2.3](../../../../src/ShutterSpool.Web/package.json), Aspire CLI **17.0.1**, and Docker with Linux containers. Start Docker. Restore and build fetch public dependencies, including pinned camera-edge image metadata from Docker Hub.

Clone the repository into your development folder.

```sh
git clone https://github.com/SeWieland/ShutterSpool.git
cd ShutterSpool
```

For a released edition, replace `EDITION_TAG` with the full tag shown on the manual, including its prerelease suffix.

```sh
git switch --detach EDITION_TAG
```

For a preview, **Read the Markdown source** gives you the commit to use in place of the tag. On a topic branch, follow this page in your own checkout.

At the repository root, restore dependencies and build the browser app.

```sh
git lfs pull
dotnet tool restore
dotnet restore ShutterSpool.slnx --locked-mode
cd src/ShutterSpool.Web
npm ci
npm run build
cd ../ShutterSpool.AppHost
```

The Web build copies the browser app into Server's `wwwroot`.

## Start the development environment

If you already run ShutterSpool on this machine, keep its database, workspace files, User Secrets and encryption key together. To start fresh alongside it, use a separate Docker environment, user profile and checkout. Docker volume names are fixed, checkouts under one profile share secrets, and each checkout stores workspace files in `.data/workspaces-dev` by default.

If you're restarting with saved settings, go straight to `aspire start`. For a new workspace, create a JSON file outside the checkout that only your account can read. Fill it in using a text editor. This keeps passwords and the encryption key out of your shell history.

```json
{
  "Parameters": {
    "postgres-password": "<random database password>",
    "keycloak-administrator": "<local Keycloak administrator username>",
    "keycloak-administrator-password": "<random Keycloak password>",
    "shutterspool-administrator": "<local ShutterSpool username>",
    "shutterspool-administrator-password": "<random ShutterSpool password>",
    "shutterspool-administrator-subject": "<new UUID>",
    "security-encryption-key": "<32 random bytes encoded in base64>"
  }
}
```

From `src/ShutterSpool.AppHost`, import the file with `dotnet user-secrets set < /path/to/private/settings.json` in a POSIX shell. In PowerShell, use `Get-Content -Raw -LiteralPath 'C:\private\settings.json' | dotnet user-secrets set`. Keep the saved settings private for as long as you use the workspace.

Start the app and wait for Server.

```sh
aspire start --non-interactive
aspire wait server --timeout 180 --non-interactive
```

## Check the running workspace

Open [Server readiness](http://localhost:5089/health/ready) and check that it reports `Healthy`. Open [the app](http://localhost:5089), choose **Sign in**, and use the ShutterSpool username and password you set. Open **Studio → Gallery**. A fresh workspace shows an empty gallery. This checks provisioning, browser sign-in and authorized reads using the local Server. Camera ingress is off by default.

Run `aspire stop` in `src/ShutterSpool.AppHost` when you finish. It leaves local workspace data in place.

## Try the operations dashboard locally

Use the prepared checkout and Docker environment above. The dashboard is optional. It uses a separate, disposable Keycloak instance and the existing Studio registry. No participant account or workspace grant is required. Keep ports 7443 and 8446 free and use a trusted .NET HTTPS development certificate covering `*.dev.localhost`.

Build the [operations client](../../../../src/ShutterSpool.Operations.Web/README.md) before starting the dashboard. Repeat the build after changing its frontend and reload the page.

From `src/ShutterSpool.AppHost`, stop this AppHost first if it is already running. In PowerShell, run the following commands. In a POSIX shell, replace the first line with `export ShutterSpool__Development__Operations=true`.

```powershell
$env:ShutterSpool__Development__Operations = 'true'
aspire start --non-interactive
aspire wait operations --timeout 180 --non-interactive
```

Open [local operations](https://operations.dev.localhost:7443) and sign in as `operator`. Use the generated `operations-password` parameter in the local Aspire dashboard. Keep it private. The operator realm is recreated on startup. The participant realm stays separate.

Use **Refresh** to check Server readiness, Studio activity and instance settings. The local AppHost provisions Studio through its usual setup. First Owner setup stays closed here. For a prepared slot on a packaged installation, follow the [maintenance window procedure](../../../../deploy/operations/README.md#provision-a-prepared-slot).

Sign out and run `aspire stop` when finished. Unset the environment variable to return to the default resource graph.

## When startup fails

| Symptom | What to check |
| --- | --- |
| Docker unavailable or an address is in use | Start Docker and use `aspire ps` to identify a running AppHost. See the [development ports and storage](../../../../src/ShutterSpool.AppHost/README.md#development-workspace) before changing settings. |
| `aspire wait` times out | Check the dashboard for the first failed resource, especially `keycloak-reconciler`, `workspace-control-init` or `workspace-provision`. Preserve existing identities and storage while resolving the cause. |
| npm reports `EPERM` or skips esbuild installation | Use the [Web build checks](../../../../src/ShutterSpool.Web/README.md#build-and-check) for the corresponding recovery step. |
| Browser assets are missing or stale | Stop the AppHost, rerun `npm run build` in the Web folder and start again. |

## Find the code to change

Before changing a project reference, check [where Server may reference Infrastructure](./architecture.md#where-may-server-reference-infrastructure). Before changing a media endpoint, follow [the protected read and its denied branch](./architecture.md#when-may-a-protected-read-return-media).

For changes to an upload, trace [acceptance and recovery](./architecture.md#what-does-a-successful-camera-upload-reply-acknowledge), then [release and delivery](./architecture.md#what-survives-an-uncertain-destination-write). Use the [source map](../../../../src/README.md) to find the owning component and its local check. For Android, start with the [Mobile guide](../../../../src/ShutterSpool.Mobile/README.md#build-and-check).

## Edit the manual

The [manual workspace guide](../../README.md) supplies the standalone Aspire preview, static build and authoring instructions. It runs from the public checkout on its own.
