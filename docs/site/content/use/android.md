---
title: View and save photographs on Android
description: Use the Android development companion to inspect a shot, keep an offline preview or share its JPEG.
---

## Inspect a photograph on Android

Use the [Android development build](../../../../src/ShutterSpool.Mobile/README.md#connect-and-sign-in) with a mobile-enabled instance.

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

If the [workspace Owner requires device unlock](../../../workspaces.md#require-device-unlock-for-offline-browsing), use Android’s screen lock or supported biometrics before viewing offline and again when returning from the background.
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

In the [Android development build](../../../../src/ShutterSpool.Mobile/README.md#connect-and-sign-in), double-tap a photograph in the grid to mark it as a Favorite.
A filled heart appears on the tile once the change is saved. Double-tap a photograph with a filled heart to remove it from Favorites.

Choose **Mark Favorite** or **Remove Favorite** in photograph detail, or tap **Select**, tap the photographs, and open **Curate selected** to apply either action to the selection.
Owners, Administrators and Curators can make changes. Viewers can see the filled heart on photographs they can access.

Removing a Favorite applies ordinary cleanup rules immediately.
A photograph may already be due for cleanup, and automatic cleanup still keeps the Trash recovery window. See [Favorites and retention](./gallery.md#keep-a-favorite).

If the app cannot confirm a change, refresh and check the heart before trying again.

## Save or share a JPEG on Android

Use the [Android development build](../../../../src/ShutterSpool.Mobile/README.md#connect-and-sign-in) with a mobile-enabled instance.
Owners, Administrators and Curators can save or share a JPEG. Viewers need the [workspace's Viewer JPEG setting](../admin/viewers.md#let-viewers-save-jpegs-on-android).

1. Open a photograph and choose **Download JPEG** or **Share JPEG**.
2. Select **Default JPEG**, **HQ JPEG** or **Original JPEG**. The Original JPEG may include embedded camera or location metadata. A RAW-only photograph has no JPEG to export.
3. For a download, choose a folder in the Android picker. The app creates a new file and reports **JPEG saved** after the write completes. For sharing, choose a recipient in the Android share sheet. Check the recipient app for the outcome.

If a transfer is incomplete, check the destination and try again while you still have access. A document provider may leave a partial file if cleanup fails.
