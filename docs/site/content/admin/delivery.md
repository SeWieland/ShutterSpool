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
3. Return to the destination’s **Settings** and choose **Enable destination**. Give the photographer the tag you saved in the rule so they can [tag and release the shot, then check each original](../use/delivery.md#rate-and-release-the-shot).

ShutterSpool uses the settings in effect when the photograph is released. If your first shot was already released before setup, try the rule with a new shot from a Manual Source.

## Send RAW and JPEG to separate folders

For a tagged shoot, you can use the same destination with a separate subfolder for each original. In its tag rule, set **Folder template** to `{variant}` and keep **Filename template** at `{suppliedName}`. Save the rules and enable the destination before the Curator releases the shot. For example, `DSC09162.ARW` goes under `RAW` and `DSC09162.JPG` under `JPEG`.

If the originals need different destinations, configure and test each destination separately. On each, keep the tag condition and add a second condition with **All conditions (AND)**. Choose **Fact → variant**, **Condition → equals**, then **RAW** on the editing destination or **JPEG** on the sharing destination. Save each rule and enable both destinations.

## Use Collection names in delivery rules

As an Owner or Administrator, open the destination’s rule editor in **Delivery**. Choose from `collectionName` and `collectionPath` text conditions.
For `Events/Berlin`, their values are `Berlin` and `Events/Berlin` respectively.
Use `{collectionName}` in a folder or filename template; `{collectionPath}` is allowed only in a folder template because it can expand to several segments.
Review the target preview and keep the destination root and provider's restrictions in mind.

| Action | Collection context used |
| --- | --- |
| Release and automatic routing, including a late complementary original | ID, name and path frozen at release |
| Explicit Reevaluate | Current membership and name/path; preview and confirmation are required |
| Retry or Resend | The recorded target |

Renaming changes future name/path rule matches. Literal rules keep their text, so reusing a deleted name can match an existing rule.
Rename or move alone starts no routing work. If either changes after a Reevaluate preview, refresh that preview before confirming.
Older releases and decisions may say **Collection not recorded**; this means the historical value is unknown, even when today's membership is `ShutterSpool`.

[Set the incoming Collection for a Source](./collections.md#prepare-a-collection-before-shooting).
