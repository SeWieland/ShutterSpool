# Use the Gallery

In the browser Gallery, you can inspect photographs fullscreen, download files and play a slideshow. The Android development companion supports fullscreen inspection, Favorites and single-photograph JPEG save and share.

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

## Inspect a photograph on Android

Use the [Android development build](../src/ShutterSpool.Mobile/README.md#connect-and-sign-in) with a mobile-enabled instance.

In the grid under your workspace name, tap a photograph to open its details. Tap the picture again to view it fullscreen. Pinch or use the zoom buttons to inspect it. Drag to pan while enlarged. At **Fit photograph**, swipe left for the next photograph or right for the previous one in the current filter. The arrow buttons also move between photographs.

From the fullscreen overview, **Close fullscreen** or Android Back returns to the details of the photograph on screen.

After the phone wakes, the app checks your workspace access. If the service is unreachable, see [browse saved photos offline on Android](#browse-saved-photos-offline-on-android).

### Check focus at 1:1

Focus inspection requires a Server version that supports it and a photograph with an available primary JPEG.
Zoom in on the fullscreen photograph and drag to center a detail such as an eye or a feather.
At deep zoom, the app can load an overview up to 4,096 pixels on its longest edge while keeping the current image visible.

Choose **Inspect at 1:1** to see a region at native resolution. Each physical screen pixel represents one decoded pixel from the primary JPEG.
Drag or use the directional controls to inspect another area.

Viewers can inspect photographs they can see even when JPEG downloads are disabled.
If the detail fails to load, choose **Retry focus detail** when offered, or use **Close focus view** to return to the fullscreen overview.

## Browse saved photos offline on Android

Open your workspace while connected to a Server that supports offline browsing. After the app confirms the workspace policy, it saves eligible previews as you view them.
Every workspace role can reopen those photos in the same workspace without service, including after restarting the app.
If the offline grid is empty, reconnect and view the photos you want to have available.

If the [workspace Owner requires device unlock](workspaces.md#require-device-unlock-for-offline-browsing), use Android’s screen lock or supported biometrics before viewing offline and again when returning from the background.
After cancelling, choose **Unlock offline photos** to try again. If the phone has no screen lock set, configure one in Android settings or reconnect to browse online.

Open a saved photo to pan, zoom or browse fullscreen. A photo you only saw in the grid opens at thumbnail resolution.
Native **1:1**, Favorites changes, edits, release, saving JPEGs and sharing require a connection.

The grid shows the last successful workspace access check. A separate message indicates when checks of individual photos are still pending.
The app retries when service returns and removes copies when it confirms that a photo or workspace is unavailable to you or the primary JPEG has changed.
A phone that stays offline can retain a withdrawn photo indefinitely.

Previews and their photo details stay in app-private storage outside the device backup and photo library.
Under **Account and workspaces → Offline photo storage**, choose **100 MiB**, **250 MiB** (default) or **1 GiB** for the whole device. The app removes the least recently viewed photos first.
**Clear offline photos** removes the previews and their photo details for all accounts and workspaces on the phone and keeps you signed in.

## Mark or remove a Favorite on Android

In the [Android development build](../src/ShutterSpool.Mobile/README.md#connect-and-sign-in), double-tap a photograph in the grid to mark it as a Favorite.
A filled heart appears on the tile once the change is saved. Double-tap a photograph with a filled heart to remove it from Favorites.

Choose **Mark Favorite** or **Remove Favorite** in photograph detail, or tap **Select**, tap the photographs, and open **Curate selected** to apply either action to the selection.
Owners, Administrators and Curators can make changes. Viewers can see the filled heart on photographs they can access.

Removing a Favorite applies ordinary cleanup rules immediately.
A photograph may already be due for cleanup, and automatic cleanup still keeps the Trash recovery window. See [Favorites and retention](retention.md#favorites-and-other-protections).

If the app cannot confirm a change, refresh and check the heart before trying again.

## Save or share a JPEG on Android

Use the [Android development build](../src/ShutterSpool.Mobile/README.md#connect-and-sign-in) with a mobile-enabled instance.
Owners, Administrators and Curators can save or share a JPEG. Viewers need the [workspace's Viewer JPEG setting](workspaces.md#allow-viewer-jpeg-downloads-and-sharing).

1. Open a photograph and choose **Download JPEG** or **Share JPEG**.
2. Select **Default JPEG**, **HQ JPEG** or **Original JPEG**. The Original JPEG may include embedded camera or location metadata. A RAW-only photograph has no JPEG to export.
3. For a download, choose a folder in the Android picker. The app creates a new file and reports **JPEG saved** after the write completes. For sharing, choose a recipient in the Android share sheet. Check the recipient app for the outcome.

If a transfer is incomplete, check the destination and try again while you still have access. A document provider may leave a partial file if cleanup fails.

## Move selected photographs to Trash

In **Gallery → Photos**, select photographs in the grid and choose **Move selected to Trash**. Review the listed originals and confirm. Read the recovery window and Restore instructions before moving your only copy. [Trash and recovery](retention.md#trash-restore-and-resume)

## Watch a Gallery slideshow

Sign in and [open your workspace](workspaces.md#choose-a-workspace) to watch photographs available to you in Gallery.
If your role is Viewer, the [workspace's Viewer visibility setting](workspaces.md#control-what-viewers-can-see) determines which photographs you can see.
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
Favorite remains a separate action; read [Favorites and retention](retention.md#favorites-and-other-protections) for its limits.
Removed photographs are no longer available for playback.

Curation and Trash do not offer playback, and video playback and shared invitation galleries are not available.
