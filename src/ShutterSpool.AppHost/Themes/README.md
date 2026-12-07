# Keycloak login theme

The bundled login theme extends `keycloak.v2`. Keycloak owns forms, messages and the authentication flow.

The theme was checked with the repository's `26.6` image resolving to Keycloak **26.6.4**.
`quay.io/keycloak/keycloak@sha256:0aae0de7fca85525f727d3354df17896092de8bb26ae4c12d89c77e5df8cbce4`.

Run `git lfs pull` before installing the theme. Preflight rejects LFS pointers, so package the binary assets.

AppHost mounts the complete `shutterspool` directory read-only at `/opt/keycloak/themes/shutterspool` in the companion and reconciler. Run `select-login-theme.sh --check` to verify the required files. The realm display name supplies accessible brand text when the logo fails to load.

## Upgrade and fallback

Keep production theme caching enabled. Roll out or restore a complete versioned artifact using the [maintenance guide](../../../deploy/operations/README.md). Version changed asset filenames and their CSS references. Test the fixed `favicon.ico` URL in a fresh browser profile. When the [pinned Keycloak image](../../../deploy/README.md) changes, check the inherited templates and enabled required actions again.

To select the bundled fallback on a running companion, authenticate `kcadm` using the operator's secret-handling mechanism. Keep the session and bootstrap credentials out of logs. Run `/bin/sh /opt/shutterspool/select-login-theme.sh` in the companion with `SHUTTERSPOOL_LOGIN_THEME=keycloak.v2`. It changes only the `shutterspool` realm's `loginTheme`.

Persist `ShutterSpool:Keycloak:LoginTheme=keycloak.v2` in AppHost configuration so subsequent reconciliation keeps the fallback. After installing and checking a compatible artifact, set the value back to `shutterspool` and select it directly.
