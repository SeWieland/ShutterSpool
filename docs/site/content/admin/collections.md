---
title: Prepare Collections for a shoot
description: Choose where new photographs from a Source will appear in Gallery and organize future deliveries by Collection.
---

## Prepare a Collection before shooting

1. As an Owner or Administrator, open **Sources**, then the Source's **General** settings.
2. Beside **Incoming Collection default**, choose **Manage**, then **New Collection**.
3. Enter a name such as `Berlin` and choose **Create Collection**. You can do this before any photographs exist.
4. Close management, type the name in **Search collections**, choose the matching Collection and choose **Save settings**. For a new Source, choose **Create Source** after completing its connection settings.

Each Capture has one Collection for all of its originals. New Sources start with the built-in **ShutterSpool** Collection. The default applies when ShutterSpool groups an accepted upload into a new Capture.
An upload accepted before a default change can therefore use the new default if it has not yet been grouped.
Existing Captures keep their membership. A later file joining that shot follows its current Collection, even if a Curator moved it.
Changing a Collection never copies originals, moves delivered files, releases a shot or extends its retention. If you still need an incoming connection, [create a Source for the camera](./index.md#create-a-source-for-the-camera).

### Choose a name

Plain names need no slash. `Berlin` and `/Berlin` mean the same name; display and routing omit the leading slash.
For optional nested delivery folders, use `Events/Berlin`.
The final segment is the short name, `Berlin`; the full relative path is `Events/Berlin`.
Parent segments are not separate Collections, so renaming one Collection does not rename other paths.

Names are unique regardless of letter case or equivalent Unicode representation.
`Events/Berlin` and `Travel/Berlin` are distinct, while `Berlin`, `berlin` and `/Berlin` conflict.
Use portable folder names: empty segments, `.`/`..`, trailing or repeated slashes, backslashes, surrounding segment whitespace and reserved filesystem names are rejected.
Each segment allows at most 255 UTF-16 code units, and the full name at most 1,024.
A valid name still cannot guarantee that a particular storage provider accepts the final delivery target.

If a name is invalid or already used, your entry stays editable. Correct it and choose **Create Collection** or **Rename** again.
If a save has an uncertain outcome, choose **Check saved Collections** before retrying.

## Rename or delete an unused Collection

Open **Manage**, search for the Collection and select it to rename or delete it.
The built-in `ShutterSpool` Collection is fixed and cannot be renamed or deleted.
Other Collections can be deleted only when no Source or retained Capture references them.
Disabled and archived Sources, Trash and retained historical Capture records still count; the displayed counts are advisory.
An archived Source cannot be edited to remove its reference in this version.

If deletion is blocked, review the Source and retained-photograph references.
An empty Gallery does not override those references, and Collection deletion is not a way to remove photographs.
Copied release/delivery history can survive deletion of an otherwise unused Collection.

To remove several unused Collections, choose **Clear unused** in management.
This checks Collections beyond the current search and presents up to 100 unused candidates per confirmation.
Review the names, then choose **Delete … unused Collections**, or **Cancel** to keep them.
The built-in Collection and Collections referenced by Sources or retained photographs are kept.
The server checks current references when each deletion is attempted; a Collection that changed or became referenced is skipped.
Inspect the deleted and skipped counts. More unused Collections may remain after a full batch; choose **Clear unused** again to review another batch.

Cleanup stops if an outcome is uncertain, and earlier deletions may already have succeeded.
Choose **Check saved Collections** to see which names remain before trying again.

To organize shots already in Gallery, [move them to an existing Collection](../use/gallery.md#move-existing-photographs). To send future originals into folders by Collection, [use the Collection in a delivery rule](./delivery.md#use-collection-names-in-delivery-rules).
