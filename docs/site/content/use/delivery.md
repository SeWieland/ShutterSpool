---
title: Rate and release a RAW+JPEG shot
description: Follow one photograph from the camera to a RAW folder for editing and a JPEG folder for sharing.
---

<a id="set-up-the-folder-before-release"></a>

As a **Curator**, start with a **Manual** camera Source. Ask your Owner or Administrator for its connection profile and the tag for the two folders. Setting up the workspace yourself? [Connect the first camera](../admin/index.md#create-a-source-for-the-camera) and [set up the RAW and JPEG rules](../admin/delivery.md#send-raw-and-jpeg-to-separate-folders) before releasing the shot.

## Send a photograph and check the files

1. On the Sony α7C with firmware 2.03, use the supplied standard FTPS profile on the local network. Shoot one RAW+JPEG pair. Protect just that shot, then transfer the protected files with **RAW+JPEG** selected. For first-time connection settings, [send a test photograph](./camera.md#send-a-test-photograph).
2. In **Curation**, open the shot. Look for both originals, for example `DSC01234.ARW` and `DSC01234.JPG`. Choose **4 stars**. In **Add a tag…**, enter the routing tag (for example, `send-to-studio`) and tap the plus button. If the files appear as separate photographs, rate and tag each one.

   ![The Curation editor shows the orange mug, both variants held, four selected stars and the send-to-studio tag.](../../public/media/curation-rating.webp)

   The screenshots use a generated photograph sent over FTPS by a test client. [Open the full-size Curation screen](../../public/media/curation-rating.webp).

3. Once the edits have saved, choose **Release now** for each waiting photograph. Release fixes the rating, tags and routing context used to send the originals. If the Source already released the shot, [check its release policy](../admin/index.md#choose-when-photographs-release) before trying a new one.
4. In **Gallery → Photos**, tap the photograph’s delivery-status icon. If it is hidden, turn on **Appearance → Show details**. In **Delivery details**, check for **RAW · Delivered** and **JPEG · Delivered**. With separate photographs, open each one. An Owner or Administrator can inspect the destination and recorded paths. Someone with access to those folders can verify both files there.

   ![Delivery details shows a green double check and Delivered for RAW and for JPEG.](../../public/media/delivery-outcomes.webp)

   [Open the full-size delivery results](../../public/media/delivery-outcomes.webp).

## When one original is still waiting

**Queued**, **Delivering** or **Retry scheduled** means that original still has work outstanding. Reopen **Delivery details** to check again. For **Delivery failed**, a Curator can choose **Retry now** when offered to retry the recorded target. For **Delivery needs checking**, ask an Owner or Administrator to check the destination for an existing copy first.

**No matching delivery rule** means release scheduled no folder copy for that shot. Ask the Owner or Administrator to check the tag and rules. In the meantime, [download the JPEG from Gallery](./index.md#download-the-jpeg-on-your-phone).

A **Viewer** can open the same status on photographs their workspace lets them see. Ask a Curator to rate, release or retry. Keep an independent copy of originals you need to keep. Workspace cleanup can eventually reclaim a shot even with unfinished delivery. [Check Trash and recovery](./trash.md).
