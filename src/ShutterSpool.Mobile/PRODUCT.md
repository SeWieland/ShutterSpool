# Android companion

<!-- impeccable:product-schema 1 -->

## Platform

android

The companion follows the shared [product context](../../PRODUCT.md) and [visual system](../../DESIGN.md).
Use Material controls, Android system Back, safe insets and 48 dp touch targets with the existing dark photographic palette.
The phone's primary tasks are browsing photographs, curation and explicit single-JPEG file save or sharing.
Viewers receive a read-only Gallery and only the export choices authorized by their workspace.
Sign-in opens the system browser; credentials stay outside the app's views.
Connected views need a current workspace access check. During a service outage, returning members can inspect only previously displayed previews for their verified account and selected workspace. Show the last successful access check and distinguish pending photo checks. When the Owner requires device unlock, cover photographs and identifying text until the device confirms unlock on offline entry or return from background.
Keep pending edits, confirmed release and destination delivery distinct.
