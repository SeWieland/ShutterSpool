---
title: Set up a destination for tagged originals
description: Choose a folder where ShutterSpool should deliver originals when a photographer releases a shot tagged send-to-studio.
---

## Connect the destination

As workspace Owner or Administrator, open **Delivery → New destination**. Enter a recognizable name, choose an available provider and select **Create destination**. Open the destination’s **Settings**.

- **WebDAV / Nextcloud** — Enter the writable folder’s HTTPS **WebDAV collection URL** and **Username**, then enter its password or app password in **Replace secret**. Choose **Save and test provider settings**.
- **Local / mounted storage** — Choose **Browse**, open the workspace’s `destinations` folder or an existing folder inside it and choose **Use this folder**. ShutterSpool needs write access to this folder on the server. Choose **Save and test folder**.

Wait for the test to confirm the saved settings are writable. The installation operator controls which providers are available.

## Choose which originals to send

1. Under **Rules**, choose **Add rule**, open **New rule** and choose **Add condition**. Set **Fact** to `tags`, **Condition** to `contains` and **Value** to `send-to-studio`.
2. Leave **Filename template** as `{suppliedName}` to keep each original’s camera filename. Choose **Save rules**.
3. Return to the destination’s **Settings** and choose **Enable destination**. Tell the photographer to [tag and release the shot, then check each original](../use/delivery.md#send-a-photograph-and-check-the-files).

ShutterSpool uses the settings in effect when the photograph is released. If your first shot was already released before setup, try the rule with a new shot from a Manual Source.
