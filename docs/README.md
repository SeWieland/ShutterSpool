# Documentation

Choose the guide for the task you are doing. These pages describe the implemented runtime; installation and compatibility limits remain explicit.

## Using ShutterSpool

- [Camera setup and compatibility](camera-compatibility.md): connect a camera, send a first photograph and understand tested hardware limits.
- [Collections](collections.md): prepare an event, choose incoming defaults, move photographs and use Collection names in delivery folders.
- [Gallery](gallery.md): [check focus in the browser](gallery.md#check-focus-in-the-browser), download photographs or play a slideshow. In the Android development build, inspect focus, mark Favorites, save or share JPEGs, and [browse saved photos offline](gallery.md#browse-saved-photos-offline-on-android).
- [Retention and recovery](retention.md): understand lifetimes, Favorites and Trash before removing photographs.
- [Workspaces and access](workspaces.md): join an invited workspace, understand roles and manage Viewer permissions and device unlock for offline browsing.

### Choose a workspace

On a shared installation, choose a confirmed workspace after signing in. Each tab retains its own selection.
See [Workspaces and access](workspaces.md#choose-a-workspace) for switching, incomplete discovery and access recovery.

## Operating ShutterSpool

- [Packaged installation](../deploy/README.md#tldr): configure the bundled single-host installation or select external dependencies.
- [Android sign-in with bundled Keycloak](../deploy/README.md#android-sign-in-with-bundled-keycloak): prepare a mobile-enabled test instance and understand callback requirements.
- [Operator setup](setup/README.md): installation navigation and the incompatible older-data transition.
- [Workspace provisioning](../deploy/operations/README.md#workspace-provisioning): separate databases, fixed storage allocations, explicit setup and upgrades on one Server.
- [Certificates](../deploy/certificates/README.md): supply, validate and replace HTTPS/FTPS material.
- [Maintenance and recovery](../deploy/operations/README.md): stop writers, preserve matching state, restore, upgrade and roll back.
- [Storage policy](retention.md#settings-and-safe-activation): capacity, admission, safe activation and privacy-erasure limits.

A locally built package is not a published release. Inspect its manifest and version-specific compatibility information before installation.

## Developing ShutterSpool

The [manual workspace guide](site/README.md) lists the pinned toolchain and commands for building the standalone Docus preview.

Start with [contributing](../CONTRIBUTING.md), then choose a reference:

| Guide | What you will learn |
| --- | --- |
| [System boundaries](architecture/system-boundaries.md) | Ownership, dependency direction and extension recipes. |
| [A photograph's journey](core-workflow.md) | Acceptance, grouping, curation, routing, delivery and recovery. |
| [Authentication and authorization](architecture/authentication-and-authorization.md) | Management access, camera credentials and secret custody. |
| [Persistence](architecture/persistence.md) | Transaction boundaries, lock order and recovery constraints. |
| [Source map](../src/README.md) | Component responsibilities and runnable guides. |
| [AppHost](../src/ShutterSpool.AppHost/README.md) | Development resources, persistent secrets and startup. |
| [Android companion](../src/ShutterSpool.Mobile/README.md) | Build, run and verify the Flutter companion and Android handoff. |
| [Tests](../tests/README.md) | .NET, frontend and public script checks, dependencies and evidence limits. |
| [Server](../src/ShutterSpool.Server/README.md) | HTTP behavior, configuration and limits. |
| [Infrastructure](../src/ShutterSpool.Infrastructure/README.md) | Spool, providers, persistence and restore details. |
| [Style](style.md), [logging](logging.md), [UI guidance](ui.md) | Contribution conventions. |
| [Product context](../PRODUCT.md), [visual system](../DESIGN.md) | Purpose and implemented interface language. |
| [Release conventions](release-policy.md) | Shared version, immutable artifact identity, compatibility and published notes. |

[AGENTS.md](../AGENTS.md) gives coding agents the same public safety and contribution boundaries.
