---
title: Send tagged originals to a folder
description: Choose which photographs go to a folder on your server or mounted drive. ShutterSpool copies each matching original with its camera filename.
---

## Set up the folder before release

A workspace Owner or Administrator does this once. Use the workspace’s `destinations` folder on the server or an existing folder inside it. ShutterSpool must be able to write there. If **Local / mounted storage** is unavailable, ask the operator to enable it for this installation.

1. Open **Delivery → New destination**. Give the folder a recognizable name, choose **Local / mounted storage**, then **Create destination**.
2. In the destination’s **Settings**, browse to the folder and choose **Use this folder**. Choose **Save and test folder** and wait for confirmation that it is writable.
3. Under **Rules**, choose **Add rule**, open **New rule** and choose **Add condition**. Set **Fact** to `tags`, **Condition** to `contains` and **Value** to `send-to-studio`. Keep **Filename template** as `{suppliedName}` and choose **Save rules**.
4. Return to the destination’s **Settings** and choose **Enable destination**.

## Send a photograph and check the files

1. In **Curation**, open the photograph waiting for release. If the first shot has already been released, send a new one from a **Manual** Source. Enter `send-to-studio` in **Add a tag…** and tap the plus button. If you want to rate the shot, choose its stars now.
2. For RAW+JPEG, wait until you can see both originals. If they appear as separate photographs, tag and release each one. Once the edits have saved, choose **Release now**.
3. In **Gallery → Photos**, tap the delivery-status icon on the photograph. If it is hidden, turn on **Appearance → Show details**. In **Delivery details**, look for **Delivered** beside each original. For a RAW+JPEG pair, check both rows. Your Owner or Administrator can open the destination folder to see the two files.
