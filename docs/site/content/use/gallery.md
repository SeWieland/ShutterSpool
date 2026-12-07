---
title: Find and organize photographs in Gallery
description: Open a photograph in Gallery to inspect its detail, download a copy or collect it with other shots.
---

## Find a missing photograph

Open **Profile** and check the workspace and role. In **Gallery → Photos**, clear filters that might hide the shot. Viewers may see only released, unrejected photographs. Ask a Curator to check the shot, or ask an Owner or Administrator to [check Viewer visibility](../admin/viewers.md).

If neither original appears, ask the Owner or Administrator to check activity for the camera’s Source. A successful login alone does not confirm a received file. If you see the RAW but the JPEG is missing, check the camera’s transfer selection and failed transfers before resending anything.

A RAW-only shot can show **Preview unavailable**. When the JPEG is present, reconnect and reopen the photograph. A missing preview alone tells you nothing about whether the original reached its destination. [Check both delivery outcomes](./delivery.md#send-a-photograph-and-check-the-files).

## Download photographs

Open a photograph in **Gallery → Photos** and choose **Download photograph**. To download several, select photographs in the grid and choose **Download selected**. You can select up to 100 loaded photographs. For a group, choose one JPEG option for every photograph or select individual original files where your role allows it.

| File | What you get |
| --- | --- |
| Default JPEG | Up to 2,048 pixels on the longest side, with the displayed orientation and original proportions. Embedded original metadata is removed. |
| HQ JPEG | The same sharing copy at up to 4,096 pixels on the longest side. |
| Original JPEG | The primary JPEG exactly as received. It may include camera or location metadata. |
| Original file | The exact retained file you select, such as a RAW file from a RAW/JPEG pair. It keeps its embedded metadata. |

Default and HQ keep smaller photographs at their original dimensions. In the browser, Owners, Administrators and Curators can download the three primary JPEG options. Owners and Administrators can also choose individual originals, even when a photograph has no available primary JPEG. Viewers can browse and play the browser Gallery.

Choose a JPEG option or a single original filename to start the first download. For exact originals from several photographs, use **Choose original files**, select the files, then use **Save [number] original files**.

In desktop Chrome over HTTPS, confirm the destination in the browser’s save picker. **Saved** appears after Gallery writes the complete file. Browsers without a streaming picker can receive a file with a known size up to 64 MiB. Check the browser’s Downloads list for the outcome. Use desktop Chrome over HTTPS for larger files or files with an unknown size.

If the browser needs a fresh click after a slow file check or transfer, Gallery offers **Save file** or **Send to browser**.

Choose **Save next file** to start the next download or **Retry** beside a file to try it again. **Cancel download** or **Cancel remaining files** stops the current transfer and cancels pending files. Each download is independent of release, delivery and retention.

## Check focus in the browser

Open a photograph in **Gallery → Photos** or **Curation** and choose **Fullscreen**. In Curation, zoom in and pan to center a detail such as an eye or a feather.

1. Choose **Inspect at 1:1** to see a region of the primary JPEG at native resolution. Inspection starts at the center of the fullscreen view and pauses Gallery playback.
2. Drag the photograph or use the directional controls or arrow keys to move the focus area.
3. Choose **Back to overview** or press Escape to return to the same photograph and framing. Curation keeps unsaved edits. Gallery playback stays paused until you choose **Play**.

Focus detail requires a connection and an available primary JPEG. Viewers can inspect photographs they can see even when JPEG export is disabled.
If the detail is unavailable, choose **Retry focus detail** when offered. If fullscreen cannot verify access and shows **Retry overview**, choose it to check access again and reload the photograph when available.
If the connection drops, fullscreen returns to the available overview. Reconnect before trying again.

## Keep a Favorite

As a Curator, Administrator or Owner, select the heart on a Gallery photograph. A filled heart marks the saved Favorite. Choose **Filters → Favorites only** to find it again. A Viewer can see the heart on eligible photographs.

A Favorite with all its intended deliveries confirmed has no ordinary age expiry. It can still enter Trash under storage pressure. Removing the heart restores ordinary eligibility immediately. Keep a separate copy of photographs you need to preserve. [Trash and recovery](./trash.md)

## Browse a Collection

In **Curation** or **Gallery**, open **Filters** and choose one or more Collections.
Type in **Search collections** to see matching names as you type; use **More Collections** when needed.
Matches appear after you enter a search. **Manage** opens the shared management panel, whose search also updates as you type.
Use **Remove** on a selected Collection to remove that filter, or **All Collections** in the search results to clear the Collection filter.

A photograph matches any selected Collection and must also match the other active filters.
Curation and Gallery remember their filters independently.
An empty result means no available photographs match these filters; it does not establish that a Collection is unused.

## Move existing photographs

As a Curator, Administrator or Owner, choose an existing Collection. For a new Collection, ask a workspace Owner or Administrator to [prepare it](../../../collections.md#prepare-a-collection-before-shooting).

For one photograph, use **Collection** directly below tags in the Curation editor, or open the photograph's detail in Gallery.
Type in **Search collections**, choose the target and choose **Move photograph**.

For a bulk move:

1. Explicitly select photographs in the bulk grid and find the **Collection** control; in Curation it sits below tags.
2. Search for and choose the target Collection, then choose **Move … photographs**, which shows the selected count.

Moving automatically checks the current membership of every selected photograph first.
If a photograph is unavailable or the check fails, nothing is moved; follow the recovery message before trying again.

Bulk moves cover only the explicit selection, up to 100 Captures. They do not select every result matching a filter.
A move may succeed for some photographs and fail for others; inspect the separate moved, failed and unknown counts.
Successful items leave the selection, while unresolved items remain available for inspection.
For a conflict or uncertain response, use **Check outcomes before retry**, review current membership and deliberately retry only unresolved items.
Do not assume that losing the response undid the move.

Only Active Captures can move; Trash and removed or erasing photographs cannot.
You can move released photographs, but this changes their current membership only.
The **At release** details and recorded delivery targets keep their earlier context.
Moving does not edit released rating/tags or repeat delivery.

## Watch a Gallery slideshow

Sign in and [open your workspace](./workspace.md#choose-a-workspace) to watch photographs available to you in Gallery.
If your role is Viewer, the [workspace's Viewer visibility setting](../admin/viewers.md) determines which photographs you can see.
The slideshow follows the current Gallery filters and Newest first or Oldest first order, including photographs beyond the loaded grid.
Selecting tiles does not choose slideshow membership.

1. Open **Gallery**. If you see **Photos** and **Trash**, choose **Photos**. Then choose your filters and order.
2. Choose **Fullscreen photographs** in the Gallery toolbar, then choose **Play**. Opening fullscreen alone does not start playback.
3. Choose **3s**, **5s** or **10s** for each photograph. The default is five seconds, starting when the preview is displayed.
4. Choose **Pause** to stay on a photograph. Previous/Next also pauses playback; **Play** resumes with a full interval.
5. Close fullscreen or press Escape to return to the workspace.

The slideshow loops through current matching photographs.
New arrivals and changed membership can appear as pages are read or on the next loop.
Changing filters or order ends the run; choose Play to use the new query.
Interval choices last only for the current fullscreen visit.

In Gallery and Curation fullscreen, controls hide after three seconds of inactivity.
Move the pointer, tap the photograph or press Tab to bring them back. The first tap wakes hidden controls without activating them.
Keyboard-focused controls and actionable recovery messages stay visible.

## Resume after an interruption

Switching away from the tab or losing the connection pauses playback.
Wait for the workspace to reconnect and refresh, then choose Play when you are ready.
Playback never resumes automatically after an interruption.

If a preview fails or takes longer than 15 seconds, use the viewer's retry action.
After the photograph recovers, choose Play to continue.
A failed preview does not mean the original photograph has been deleted.

If the slideshow cannot load its sequence, choose **Retry** in the viewer.
When it reports that the sequence is available, choose **Play** to continue.

## Viewing does not change your photographs

Playback uses authorized previews, with the full photograph fitted against black.
It does not rate, release or deliver photographs, and it does not extend their availability.
Favorite remains a separate action; read [Favorites and retention](./gallery.md#keep-a-favorite) for its limits.
Removed photographs are no longer available for playback.

Curation and Trash do not offer playback, and video playback and shared invitation galleries are not available.
