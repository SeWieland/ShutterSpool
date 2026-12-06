---
title: Developing ShutterSpool
description: Start the app from a public checkout, verify the local workspace, and find the code behind a photograph’s path.
---

## Prepare the checkout

Install Git with Git LFS, [.NET SDK 11.0.100](../../../../global.json), [Node.js 26 and npm 12.2.3](../../../../src/ShutterSpool.Web/package.json), Aspire CLI **17.0.0**, and Docker with Linux containers. Start Docker. Restore and build fetch public dependencies, including pinned camera-edge image metadata from Docker Hub.

To start with a new checkout, open a terminal in the folder where you want the repository.

```sh
git clone https://github.com/SeWieland/ShutterSpool.git
cd ShutterSpool
```

For a released edition, switch to the full product tag shown on the manual, including any prerelease suffix. Replace `EDITION_TAG` with that tag before running the command.

```sh
git switch --detach EDITION_TAG
```

For an unreleased preview, **Read the Markdown source** opens the Git revision used by the manual. You can pass that commit to `git switch --detach` to follow the preview. If you're working on a topic branch, use that checkout's `docs/site/content/develop/index.md` and continue from its repository root.

Run the following at the repository root.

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

For the new workspace, choose local usernames and strong random passwords. Generate a UUID for the ShutterSpool administrator and a random 32-byte encryption key encoded in base64. From `src/ShutterSpool.AppHost`, substitute these values in the commands below. If you're restarting an existing workspace with its saved settings, skip the secret commands and go straight to `aspire start`.

```sh
dotnet user-secrets set Parameters:postgres-password '<local database password>'
dotnet user-secrets set Parameters:keycloak-administrator '<local Keycloak administrator username>'
dotnet user-secrets set Parameters:keycloak-administrator-password '<local Keycloak administrator password>'
dotnet user-secrets set Parameters:shutterspool-administrator '<local ShutterSpool username>'
dotnet user-secrets set Parameters:shutterspool-administrator-password '<local ShutterSpool password>'
dotnet user-secrets set Parameters:shutterspool-administrator-subject '<UUID>'
dotnet user-secrets set Parameters:security-encryption-key '<base64-encoded 32-byte key>'
aspire start --non-interactive
aspire wait server --timeout 180 --non-interactive
```

## Check the running workspace

Open [Server readiness](http://localhost:5089/health/ready) and check that it reports `Healthy`. Open [the app](http://localhost:5089), choose **Sign in**, and use the ShutterSpool username and password you set. Open **Studio → Gallery**. A fresh workspace shows an empty gallery. This checks provisioning, browser sign-in and authorized reads using the local Server. Camera ingress is off by default.

Run `aspire stop` in `src/ShutterSpool.AppHost` when you finish. It leaves local workspace data in place.

## When startup fails

| Symptom | What to check |
| --- | --- |
| Docker unavailable or an address is in use | Start Docker and use `aspire ps` to identify a running AppHost. See the [development ports and storage](../../../../src/ShutterSpool.AppHost/README.md#development-workspace) before changing settings. |
| `aspire wait` times out | Check the dashboard for the first failed resource, especially `keycloak-reconciler`, `workspace-control-init` or `workspace-provision`. Preserve existing identities and storage while resolving the cause. |
| npm reports `EPERM` or skips esbuild installation | Use the [Web build checks](../../../../src/ShutterSpool.Web/README.md#build-and-check) for the corresponding recovery step. |
| Browser assets are missing or stale | Stop the AppHost, rerun `npm run build` in the Web folder and start again. |

## Find the code to change

Trace an upload in [Acceptance and recovery](./architecture.md#acceptance-and-recovery), then follow [release and delivery](./architecture.md#release-and-delivery). Use the [source map](../../../../src/README.md) to choose the owning component and its local check. For Android, start with the [Mobile guide](../../../../src/ShutterSpool.Mobile/README.md#build-and-check).

## Edit the manual

The [manual workspace guide](../../README.md) supplies the standalone Aspire preview, static build and authoring instructions. It runs from the public checkout on its own.
