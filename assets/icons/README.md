# ShutterSpool icon set

The [full-color SVG master](master/emblem.svg) has three blue and cyan ribbon folds around a six-blade shutter.
The [one-ink SVG master](minimal/outline-blue.svg) keeps the folds and opens the hexagonal aperture to the background.
Both marks share a rotation center. Preserve the SVG canvas center when resizing or applying a circular mask.
All square store icons have sharp canvas corners; the stores apply their own masks.

| Platform                      | Use                                                                                                                                                                                         |
| ----------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| iOS App Store / asset catalog | `ios/AppIcon-1024.png` (1024 x 1024 RGB, opaque)                                                                                                                                            |
| Google Play listing           | `android/play-store-512.png` (512 x 512 sRGB RGBA, opaque pixels)                                                                                                                           |
| Android adaptive launcher     | `android/adaptive/` background, foreground, monochrome and XML template; put the files in the appropriate `res/drawable` and `res/mipmap-anydpi-v26` directories for Android resources |
| Android legacy launcher       | `android/legacy/mipmap-*/ic_launcher.png`                                                                                                                                                   |
| Windows desktop               | `desktop/ShutterSpool.ico` or `desktop/ShutterSpool-transparent.ico`, each containing 16, 24, 32, 48, 64, 128 and 256 px images                                                             |
| Web favicon                   | `web/favicon.svg`                                                                                                                               |
| PWA / browser                 | `web/pwa-192.png`, `web/pwa-512.png`, `web/apple-touch-icon-180.png`                                                                                                                        |
| Tiny UI, toolbar, notification | `minimal/outline-*.svg` in blue (`#527dff`), white or navy |

For prominent application-header and sign-in branding, use the supplied full-color artwork at a legible size
alongside the ShutterSpool name. The desktop PNGs and ICO frames use the one-ink mark at 16, 24 and 32 px
and the full-color mark at larger sizes. The web favicon uses the blue one-ink mark on deep navy.

The Android adaptive foreground and monochrome artwork fit inside the centered 66/108 safe area.
The background is a plain deep blue, so Android can apply its device-specific mask.

The [Android companion](../../src/ShutterSpool.Mobile/README.md) uses the Android launcher assets.
Other platform variants remain artwork resources, not app availability claims.

## Origin and license

The SVG masters are geometric redraws of the original AI-generated ShutterSpool artwork. The masters
and platform exports were made for this project without third-party artwork.
They are provided under the project's [MIT License](../../LICENSE). Their use does not imply endorsement by the project.
