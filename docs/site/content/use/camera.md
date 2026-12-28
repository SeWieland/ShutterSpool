---
title: Connect your camera over FTPS
description: Use the profile from your workspace Owner or Administrator to send a photograph on the local network.
---

## Send a test photograph

1. Get the server hostname, control port and Source login from your Owner or Administrator. If you manage the workspace yourself, [create a camera Source](../admin/index.md#create-a-source-for-the-camera).
2. In your camera’s FTP settings, enter the supplied hostname, port, username and password. Choose **explicit FTPS**, enable passive mode and keep server certificate validation on. Use the server root as the upload directory. If the camera needs a trusted root, [check the public certificate with the operator](#ftps-certificate-preparation).
3. Select one new shot and transfer its JPEG, or choose both RAW and JPEG. When the transfer finishes, open **Gallery** in the same workspace, choose **Photos** if shown and check the filenames against the camera. [Save the JPEG on your phone](./index.md#in-your-browser) or [rate and release the pair](./delivery.md).

If you cannot sign in to the Source, have the Owner or Administrator check its enabled state, saved profile and credentials. Ask the deployment operator to check the hostname, port and certificate trust if the secure connection fails. [Find a missing photograph or preview](./gallery.md#find-a-missing-photograph).
If a transfer starts but fails, ask a workspace Owner or Administrator to [check the file size, storage and slot limits](../admin/storage.md#set-camera-upload-limits).

A workspace Owner or Administrator can check recent activity in **Sources**. **Preview pending** includes transfers awaiting grouping, eligible queued previews, and previews being prepared on demand. Captures in Trash may still have a cached preview. Background preview preparation can resume after you restore a capture and resume its workflow. [Recover a photograph](./trash.md#recover-a-photograph).

If your camera is unlisted or the transfer failed, [share your result](../feedback.md).

## Which cameras have been tested?

**Project-tested** means a physical camera transferred files to ShutterSpool under the stated conditions. These Sony α7C / ILCE-7C results cover the private LAN.

- **Firmware 2.03, standard explicit FTPS.** RAW and JPEG transferred. The physical checks included Manual release and confirmed controlled deliveries. They establish integrity of the received bytes. They do not establish camera-card equality, public-network operation or power-loss recovery.
- **Firmware 2.00, compatibility FTPS.** The standard handshake failed. A JPEG and a RAW transferred over explicit TLS 1.2 with `TLS_RSA_WITH_AES_128_CBC_SHA` after the operator enabled compatibility. Certificate validation stayed on with ISRG Root X1 imported. Factory trust was not tested separately.
- **Firmware 2.00, passive unencrypted FTP.** JPEG, RAW and RAW+JPEG transfers were exercised on a trusted LAN. This profile exposes credentials and photographs in transit.

**Manufacturer-documented** means the manufacturer gives FTPS setup instructions. ShutterSpool interoperability for these models is untested. See the [Sony α7 IV / ILCE-7M4 guide](https://helpguide.sony.net/di/ftp_2110/v1/en/print.pdf), [Canon EOS R6 Mark II guide](https://cam.start.canon/en/C012/manual/html/UG-07_Network_0070.html) and [Nikon Z6III guide](https://onlinemanual.nikonimglib.com/z6III/en/ftp_servers_connecting_via_wireless_lan_95.html).

**Community-reported** means a photographer described their own setup. A report that JPEG worked covers JPEG. A partial transfer or failed connection keeps that outcome. If results differ, each stays attributed to its own profile and known conditions. Only a physical project test can establish a project-tested configuration.

## Choose a connection profile

Start with standard explicit FTPS. Check the manufacturer’s current firmware before considering compatibility. The decision to update firmware is yours. Ask the operator about compatibility only for a known older-encryption requirement. This profile lacks forward secrecy, so a later server-key compromise could expose recorded transfers. Keep certificate validation enabled in both profiles. Camera-facing SFTP is unavailable.

If several cameras share a Source, revoking its credential affects them all. Ask for separate Sources when devices need their own routing or credentials.

## FTPS certificate preparation

Use the supplied hostname. If your camera allows it, try its existing trust first. The Canon and Nikon guides above require a root import. Get the endpoint’s **public CA root** and verify its SHA-256 fingerprint with the operator before importing it. Keep private keys and server bundles off the camera.

For a Let’s Encrypt/X1 endpoint, check the [official ISRG Root X1 information](https://letsencrypt.org/certificates/#root-cas). Leaf renewal under the same usable root normally needs no import. A root change or camera reset may require a new import. For host configuration, use the [operator’s certificate procedure](../../../../deploy/certificates/README.md).

## Sony α7C FTP settings and retransfers

In **Network → FTP Transfer Func. → Server Setting**, set **Passive Mode** and **Secure Protocol** to **On**. Set **Root Certificate Error** to **Does Not Connect**. For a required root import, copy the public root to the card root as `cacert.pem`, then choose **Network → Imp Root Certificate**. Import may replace trust used by other FTP profiles.

- To send one shot with the protected-files transfer group, protect just that shot and select **RAW+JPEG** to send both files.
- Leave **Specify Directory** empty and choose **Directory Hierarchy → Standard**. Use **Same as in Camera** only if you want to keep the incoming card folder labels. Delivery folders are set by workspace rules.
- Choose **Same File Name → Overwrite** to keep incoming names. ShutterSpool retains each accepted upload as a separate original, including repeat uploads. **Does Not Overwrite** numbers repeated filenames on the camera.
- Use **Only Non-transfer** for routine batches, **Only Failed Transfer** to retry failures, and **All** only for an intentional resend. A full resend can create another Asset.
- Let transfers finish before switching FTP off. An interruption can look like a clean end of stream and leave a truncated original even when the camera reports success. Check the result against the card and resend the complete original if uncertain.

[Sony server settings](https://helpguide.sony.net/di/ftp/v1/en/contents/TP1002006124.html) · [Sony batch transfer and status filters](https://helpguide.sony.net/di/ftp/v1/en/contents/TP0002432599.html) · [Sony transfer and retry notes](https://helpguide.sony.net/di/ftp/v1/en/contents/TP1000228692.html)
