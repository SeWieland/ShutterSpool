# Development FTPS setup

Finish [local startup](README.md#start-the-development-environment) before enabling camera ingress. Follow the [first camera task](../../docs/site/content/admin/index.md) to create a Source and check a transfer. For installed deployments, use the [packaged certificate guide](../../deploy/certificates/README.md).

## Supply and validate certificates

For explicit FTPS, configure `ShutterSpool:CameraIngress:CertificateDirectory` to a directory containing:

- `server.pem`: the leaf certificate, required intermediate certificates, and matching private key.
- `root.pem`: the public CA root that the camera should trust.

Keep private keys outside source control. AppHost validates the chain, hostname, validity period, server-authentication usage and key match before starting an enabled edge. Use synthetic certificates only in automated tests.

Supply a separate `CallbackCertificateDirectory` for the private HTTPS connection from every enabled edge. It needs its own `server.pem` and a `root.pem` with exactly one public CA certificate. Put `aspire.dev.internal` in the callback certificate's SAN, or use the configured `AppHost:ContainerHostname`. Keep the Aspire tunnel enabled and the callback off the LAN and out of public proxy routes.

Allow only the camera LAN to reach TCP 2121 and 2122–2137. Use the hostname from the FTPS certificate and a LAN IPv4 address the camera can reach. `ListenAddress` controls host bindings. `AdvertisedAddress` controls passive replies and defaults to `ListenAddress`.

Run these commands from AppHost. If a camera edge is already running, pause uploads and wait for active transfers to finish before stopping it. Build before configuring camera ingress so OpenAPI generation avoids incomplete callback settings.

```powershell
aspire stop --non-interactive
dotnet build
aspire secret set ShutterSpool:CameraIngress:Profiles:ModernFtps:Enabled true --non-interactive
aspire secret set ShutterSpool:CameraIngress:ListenAddress YOUR_LAN_IPV4 --non-interactive
aspire secret set ShutterSpool:CameraIngress:AdvertisedAddress YOUR_LAN_IPV4 --non-interactive
aspire secret set ShutterSpool:CameraIngress:CertificateDirectory 'ABSOLUTE_PATH_TO_CERTIFICATE_DIRECTORY' --non-interactive
aspire secret set ShutterSpool:CameraIngress:CallbackCertificateDirectory 'ABSOLUTE_PATH_TO_CALLBACK_CERTIFICATE_DIRECTORY' --non-interactive
aspire secret set ShutterSpool:CameraIngress:Hostname YOUR_INGEST_HOSTNAME --non-interactive
aspire start --no-build --non-interactive
aspire wait server --timeout 60 --non-interactive
aspire wait camera-edge --timeout 60 --non-interactive
```

Both channels require TLS 1.2 or later. Start with a client that trusts `root.pem` and verifies the configured hostname.

## Replace a certificate

Arrange a maintenance window. Stop new camera uploads and wait for every active transfer to finish while Server remains available.
If transfers do not finish, leave the certificate files unchanged and investigate before proceeding.
Then stop the AppHost and confirm every enabled FTPS edge has stopped:

```powershell
aspire stop --non-interactive
```

Replace `server.pem` and `root.pem` together, preserving private-key permissions. Start AppHost again and wait for Server and each enabled edge.

```powershell
aspire start --no-build --non-interactive
aspire wait server --timeout 60 --non-interactive
aspire wait camera-edge --timeout 60 --non-interactive
aspire wait camera-edge-legacy --timeout 60 --non-interactive
```

Skip the wait for each disabled edge. AppHost validates the new files when it rebuilds the resource graph. Verify a new connection with hostname and chain validation before resuming uploads. After replacing the callback bundle, confirm a controlled upload produces both the Asset and original. If validation or startup fails, keep ingress stopped and restore the last known-good pair before restarting.

## Older cameras with legacy ciphers

Check the latest firmware and retry standard FTPS first. Consult the [observed camera results](../../docs/site/content/use/camera.md#which-cameras-have-been-tested) before enabling the separate compatibility edge. Allow TCP 2138 and 2139–2154 only from the camera LAN. Use the same stop and start procedure to apply the new profile.

```powershell
aspire secret set ShutterSpool:CameraIngress:Profiles:LegacyFtps:Enabled true --non-interactive
```

Start AppHost with `--no-build` after applying the profile settings and wait for `camera-edge-legacy`.

The Source must use **FTPS — compatibility (legacy)**, and the camera connects on the compatibility control port, 2138 by default. This profile adds static RSA ciphers without forward secrecy. A later compromise of the server key can expose recorded transfers. Both profiles still require encrypted connections and certificate validation. Reconnect after changing the Source profile. Admitted uploads can finish.

## Connection failures before TLS

`500 Access denied: banned client IP` before the `220` greeting indicates a temporary abuse-protection ban. Check the Source profile and credentials, then wait for the ban to expire. If restarting a local edge through Aspire, wait for active transfers to finish first. Keep Defender and certificate validation enabled.

## Runtime contract

Use [camera ingress settings](CameraIngressConfiguration.cs) for overrides and limits. Enabled profiles require disjoint control and passive ports. `EdgeBufferBytes` limits disposable buffering per edge. Server's upload admission limit is shared.

Retain the spool and PostgreSQL state together across restarts. The [acceptance and recovery view](../../docs/site/content/develop/architecture.md#what-does-a-successful-camera-upload-reply-acknowledge) follows the private receive and completion calls through durable publication.
