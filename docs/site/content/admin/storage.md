---
title: Check space for incoming photographs
description: See how much of the workspace’s storage allowance remains before a shoot or after uploads pause.
---

1. As Owner or Administrator, open **Settings → Storage** and choose **Refresh capacity**. Read **Remaining allowance** to see how much is left after current use and reservations for uploads.
2. Open **Storage details** if uploads are paused. Trash still takes up space during its recovery window. Planned reclamation shows what cleanup may free later.
3. To change the workspace limit, edit **Storage limit (GiB)** within the displayed allocation and choose **Review changes**. Check the effect on incoming uploads. If automatic cleanup is on, **Planned movement to Trash** estimates how many photographs may move. Acknowledge the review and choose **Save settings**. A lower limit takes effect immediately. Ask the installation operator if the workspace needs a larger allocation.

Automatic cleanup is a separate choice. Before enabling it, [check which originals can enter Trash and how long recovery lasts](./retention.md#default-lifetimes-and-clocks). [Review and save a cleanup policy](./retention.md#settings-and-safe-activation)

## Set camera upload limits

In **Settings → Storage → Camera uploads**, set **Maximum file size** and **Simultaneous uploads**, then choose **Review changes** and **Save settings**. The installation and the workspace’s configured storage allowance bound both sliders. Your changes apply to new uploads.

All Sources share the upload slots. One Source can use every free slot. On each FTP or FTPS endpoint, the same number limits open sessions per Source, including idle sessions. Only active transfers use upload slots.

Each upload reserves a small amount of space when it starts and asks for more as the file arrives. More slots can reduce the starting reservation while leaving the maximum file size unchanged. If a file exceeds the selected size, raise the limit within the available range before retrying. Ask the installation operator if you need a higher ceiling or allocation. If space or slots run out, retry when they are available. The camera controls how it reports the failure and whether it retries automatically.
