---
title: Check space for incoming photographs
description: See how much of the workspace’s storage allowance remains before a shoot or after uploads pause.
---

1. As Owner or Administrator, open **Settings → Storage** and choose **Refresh capacity**. Read **Remaining allowance** to see how much is left after current use and reservations for uploads.
2. Open **Storage details** if uploads are paused. Trash still takes up space during its recovery window. Planned reclamation shows what cleanup may free later.
3. To change the workspace limit, edit **Storage limit (GiB)** within the displayed allocation and choose **Review changes**. Check the effect on incoming uploads. If automatic cleanup is on, **Planned movement to Trash** estimates how many photographs may move. Acknowledge the review and choose **Save settings**. A lower limit takes effect immediately. Ask the installation operator if the workspace needs a larger allocation.

Automatic cleanup is a separate choice. Before enabling it, [check which originals can enter Trash and how long recovery lasts](./retention.md#default-lifetimes-and-clocks). [Review and save a cleanup policy](./retention.md#settings-and-safe-activation)

## Set camera upload limits

In **Settings → Storage → Camera uploads**, set **Maximum file size**, **Simultaneous uploads** and **Upload start size**, then choose **Review changes** and **Save settings**. The workspace’s configured storage allowance and the installation’s camera connection limit bound the sliders. Your changes apply to new uploads.

All Sources share the upload slots. One Source can use every free slot. On each FTP or FTPS endpoint, the same number limits open sessions per Source, including idle sessions. Only active transfers use upload slots.

Both size sliders use preset sizes. Choose an **Upload start size** that reflects the typical largest file size of standard shots across all Sources in the workspace. The presets run from 1 to 100 MiB when space and the file cap allow. Lowering the start size or the file cap can make more upload slots selectable immediately.

With automatic cleanup on, the starting reservations for all selected slots must fit between **Start cleanup above** and **Storage limit**. For example, a 10 GiB limit and a 9.5 GiB cleanup threshold leave 512 MiB for starting reservations. That fits eight 64 MiB uploads or sixteen 32 MiB uploads. With automatic cleanup off, the reservations must fit within the storage limit. Current usage, existing reservations and free disk space still determine whether an individual upload can start and grow.

If existing settings no longer fit, the workspace keeps the start size and makes fewer slots available for new uploads. If one starting reservation cannot fit, new uploads pause. Slots become available again when the budget allows. The installation connection limit defaults to 16. An operator can raise it up to 128 by configuring sufficient camera connections and passive ports, then restarting the instance.

If a file exceeds **Maximum file size**, raise that limit within the available range before retrying. Ask the installation operator if you need a higher connection ceiling or allocation. If space or slots run out, retry when they are available. The camera controls how it reports the failure and whether it retries automatically.

## Set preview storage and sizes

In **Settings → Storage → Preview storage**, choose **Disk** or **Memory only**. Memory only keeps previews in Server memory and releases them on restart or as the cache fills. Disk remains the default. Changing the mode leaves existing disk previews in place.

Use **Memory budget** to set the workspace's allowance in Memory only mode. The largest choice is 8 GiB or the active **Storage limit**, whichever is smaller. The installation operator can lower the shared Server ceiling further. A budget saved in Disk mode stays available for later use. Choose a budget within the current limit before switching to Memory only.

Use **Grid size** and **Detail size** to choose a pixel bound for new previews. Both sliders run from **Tiny** to **Large**. **Large** sets the Grid bound to 1,024 pixels and the Detail bound to 4,096 pixels. Existing custom dimensions stay in place until you change the slider. Choose **Review changes** and **Save settings**, then ask the installation operator to [apply the saved preview settings](../operate/index.md#apply-saved-preview-settings). Compare the running values with your saved settings in **Preview storage** after the restart.
