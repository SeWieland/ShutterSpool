---
title: Browse offline previews on Android
description: Open a shoot without service and inspect focus when you’re back online.
---

## Browse saved photos offline on Android

While connected in the [Android development app](../../../../src/ShutterSpool.Mobile/README.md#connect-and-sign-in), open your workspace and view the photographs you will need. Once the app confirms workspace access and policy, it saves eligible previews. A shot seen only in the grid will open at thumbnail size.

While connected, scroll down to load more photographs. If loading stops with a connection error, pull down to refresh.

The app shows a matching saved preview first, even when connected. If only a thumbnail is available, you can still see it while the app requests a larger preview. A temporary preview service outage can delay that upgrade. Photos without a saved copy may remain unavailable until the service recovers.

When offline, reopen the same workspace to browse, pan or zoom. Reconnect before editing or releasing a shot. If [device unlock is required](../admin/viewers.md#require-device-unlock-for-offline-browsing), unlock with Android’s screen lock or biometrics. After cancelling, tap **Unlock offline photos** to try again. A phone without a screen lock must reconnect or set one up.

The grid shows the last successful workspace access check. After reconnecting, checks for individual photographs may still be pending. The app removes a cached preview when it confirms you can no longer see the shot or its primary JPEG changed. A phone that stays offline can retain a withdrawn photograph indefinitely.

Previews stay in app-private storage outside the photo library and device backup. Under **Account and workspaces → Offline photo storage**, choose **100 MiB**, **250 MiB** (default) or **1 GiB**. The app removes the least recently viewed previews first. **Clear offline photos** removes saved previews and details for all accounts and workspaces on this phone.

## Inspect a photograph on Android

Tap a shot for its details, then tap the picture to go fullscreen. Pinch to zoom and drag to pan. At **Fit photograph**, swipe or tap an arrow to browse the current filter. **Close fullscreen** or Android Back returns to the details of the photograph on screen.

### Check focus at 1:1

While online, center a detail and choose **Inspect at 1:1** to see it at the primary JPEG’s native resolution. Drag or use the directional controls to move across the frame. Viewers can inspect visible photographs even when downloads are disabled. If detail is unavailable, choose **Retry focus detail** or **Close focus view**.

## Mark or remove a Favorite on Android

While online as a Curator, Administrator or Owner, double-tap the photograph in the grid. A filled heart confirms the Favorite. Double-tap it again to remove it. For several shots, tap **Select**, choose the photographs and open **Curate selected**. If the change is uncertain, refresh and check the heart before trying again.

Removing a Favorite restores ordinary cleanup eligibility immediately. [How Favorites affect retention](./gallery.md#keep-a-favorite)

To keep a file outside the app or send it to someone, [save or share a JPEG](./index.md#in-the-android-app) while connected.
