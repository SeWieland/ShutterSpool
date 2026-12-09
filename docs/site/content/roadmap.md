---
title: Roadmap
description: Where your photographs can go today, and plans for photo libraries, Memories, client galleries and more ways to bring a shoot home.
---

## Send a photograph to your library

**Available today.** Rate a shot once, release it, and [deliver the RAW to your editing folder and the JPEG to a sharing folder](use/delivery.md). The destinations can be writable local or mounted folders, or WebDAV collections.

**Planned.** If you keep your family photographs in Immich, releasing a keeper would add it to the native album for its ShutterSpool Collection, with the curation metadata Immich supports. Immich is the first planned native photo-library destination. Nextcloud follows with support for photo metadata and albums in Nextcloud Photos and its Memories app. Today, WebDAV can put a file in a Nextcloud folder.

**Under investigation.** For photographers who use Apple Photos, the open question is how to add a photograph to the library and tell when it has reached iCloud. A successful import on a Mac confirms only the local step.

## Reach storage on your home network

**Under investigation.** Imagine releasing the day's selects from a hotel and sending the originals to your NAS at home. An opt-in WireGuard connection could provide the private network path. The destination would still transfer each original and confirm its arrival.

**Proposed.** A studio could configure an SMB or NFS share directly as a destination. Other proposed outputs include an S3-compatible bucket for originals and a remote FTP, FTPS or SFTP folder for an editor who already collects files there.

## Bring photographs in from more places

**Planned.** Pick a handful of photographs on your phone, or use its Share menu to send them into the same rating and delivery workflow as your camera shots. You would choose what leaves the phone and keep the files on it. Automatic camera-roll import is a separate idea under investigation.

**Proposed.** A watched folder could pick up completed files from a tethered studio shoot. A remote FTP or FTPS folder could serve a photographer whose camera already uploads there. A WebDAV source could bring in photographs from an existing Nextcloud phone-upload folder. The remote imports would copy the photographs and leave the files on the server.

## Write down what the photograph cannot show

**Planned.** ShutterSpool Memories would give you two places to write while you curate. A Collection could hold the story of a whole family gathering. On one Capture, you could add the name of the song that made your grandmother laugh just before you pressed the shutter. Its RAW and JPEG would share that one note. You could search your notes while the photographs are in ShutterSpool and type into those same Memories from your phone.

For long-term keeping, the first planned exports are plain Markdown and Obsidian. You could open a Collection summary and its individual photo notes in your own folder or vault after the shoot has left ShutterSpool. The words and ordinary links would remain readable in another Markdown reader.

**Under investigation.** Dictation could help when your hands are full on a shoot. Device and language support, microphone permissions and where speech is processed all need testing. Typed notes are part of the plan in their own right.

## Choose a keeper and put it with the right shoot

**Available today.** [Inspect focus in the browser](use/gallery.md#check-focus-in-the-browser) before rating a portrait, or [reopen recently viewed previews offline in the Android development app](use/android.md#browse-saved-photos-offline-on-android). A RAW-only shot can currently show **Preview unavailable**.

**Proposed.** Extracting a preview from supported RAW files would let you see what you shot even when the camera sent no JPEG. A longer-term idea is to flag small differences in eye sharpness between nearby frames in a burst. You would still decide which expression to keep.

**Planned.** After a weekend away, the time and location recorded by your cameras could suggest which shots belong together in a Collection. You would review the suggestion before anything moved. That matters when two events use the same venue or one camera is still set to another time zone.

## Give each client their own selection

**Available today.** An Owner or Administrator can [choose what signed-in Viewers see](admin/viewers.md) across the workspace and allow them to save or share eligible JPEGs on Android.

**Planned.** A wedding photographer could give one client access to a particular Collection and narrow it to the final selects by tag or rating. The photographer could promise a download window for a chosen set of available originals. A time-limited browser invitation would let a customer open that gallery without an account or app.

## Bring home phone stills and short clips

**Planned.** On a trip you might take HEIC stills on your phone and record a short video on your camera. The aim is to preserve the files you send, show a still preview for supported phone formats or a first-frame preview for a supported clip, and let you rate and deliver the original. If the phone supplies separate still and video files for a motion photo, the first version would keep them as separate Captures. Playback and richer video workflows are longer-term investigations.

## Hand a shoot to an editor

**Proposed.** An editor working in Frame.io could receive released originals in the project folder they already use. Importing originals from a Frame.io project is a separate direction for teams who start their work there. Another proposed option is a delivery rule that sends a sidecar or edits metadata on the outgoing copy. An editor could receive the extra information they need while the accepted original stays intact.

For cameras that already upload directly, see the [tested models and settings](use/camera.md#which-cameras-have-been-tested). If a missing step keeps you from using ShutterSpool on a shoot, [share your equipment, destination or workflow](feedback.md).
