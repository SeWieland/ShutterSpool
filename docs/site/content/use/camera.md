---
title: Connect your camera over FTPS
description: Verify an FTPS connection with one photograph before enabling batch transfer.
---

## Send a test photograph

1. Get the server hostname, control port, Source username and password from your workspace Owner or Administrator. If you manage the workspace yourself, [create a Source for the camera](../admin/index.md#create-a-source-for-the-camera).
2. On the camera, add an FTP server using that hostname, port and Source login. Use passive mode, explicit FTPS and certificate validation. Send to the server’s root folder. On the Sony α7C, leave **Specify Directory** empty. If your camera needs the CA root, verify its SHA-256 fingerprint with the operator before importing it.
3. Send one selected photograph. Confirm it appears in the intended ShutterSpool workspace before enabling automatic transfer.

Stop and check the profile, certificate and credentials with the operator if authentication fails or the photograph is missing.
Camera confirmation and destination delivery are separate outcomes.

[See tested camera conditions and model-specific instructions](../../../camera-compatibility.md#camera-setup).
