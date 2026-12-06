# Retention policies and storage recovery

Owners and Administrators manage storage and see capacity under **Settings → Storage**. Curation and Gallery show Favorites and retention status. Viewers cannot change Favorites or storage policy, or browse Trash. [Workspace roles](workspaces.md#understand-your-role)

## What makes a Capture eligible?

Clocks and delivery evidence belong to individual Assets. Automatic cleanup moves the whole Capture to Trash once every available original qualifies and protections allow it. A younger or protected JPEG can keep its older RAW sibling. The deadline marks the earliest possible selection.

Unknown and quarantined bytes still occupy space and stay outside automatic selection. Unexpectedly missing originals are recovery incidents. An empty delivery list, lost cache, missing telemetry or Capture COMPLETE supplies no deletion authority. An enabled finite policy can eventually select an original even if delivery failed. [Architecture decisions for retention and erasure](site/content/develop/architecture.md#retention-and-erasure)

## Default lifetimes and clocks

These defaults govern eligibility to enter Trash. Pressure eligibility applies when storage is under pressure. Ordinary eligibility applies without it.

| Asset category | Pressure | Ordinary | Clock starts at |
| --- | --- | --- | --- |
| Every intended delivery confirmed | 1 hour | 24 hours | Final intended delivery confirmation |
| Explicit **No delivery intended** or ordinary waiting/unmatched | 24 hours | 7 days | Durable acceptance |
| Held or any intended delivery unfinished | 14 days | 180 days | Durable acceptance |
| Favorite with every intended delivery confirmed | 1 hour | No age expiry | Final intended delivery confirmation |

Every intended delivery includes optional destinations. COMPLETE reflects required deliveries, so unfinished optional work still uses the longer finite interval. An unmatched route is informational. Investigate routing or delivery failures separately. **No delivery intended** cannot cancel existing obligations or count as a successful delivery.

New lifetime settings apply to newly accepted Assets. Existing Assets keep their policy revision and clocks, including when their category changes. Move those Captures manually to Trash or explicitly confirm permanent deletion if eligible.

Recognized replays rely on a recorded link between variants and positive delivery evidence. A confirmed replay uses the later of its own acceptance and the applicable final confirmation. Sibling clocks stay in place. Unfinished or ambiguous replay suppliers use their own held/unfinished interval. Active supplier use blocks incompatible removal.

## Favorites and other protections

The heart controls retention. Ratings, labels, release, Hold and routing are separate. Changing the heart never sends a file. Reject changes the rating, leaving any released delivery obligations in place.

A Favorite has no ordinary age expiry if it has intended deliveries and every one is positively confirmed. It can still enter Trash under pressure. If it loses that exemption, the first recorded loss starts one held/unfinished interval with the defaults above. Repeated commands or retries do not restart it.

Removing the heart restores ordinary eligibility immediately. A Capture already due can enter Trash with its full recovery window. A late Favorite cannot undo a Trash transition or purge, or recover removed bytes.

| Protection | Effect | When it ends |
| --- | --- | --- |
| Curation Hold | Pauses release. The finite held policy still applies. | Explicit curation action |
| Trash recovery | Retains recoverable originals for 72 hours by default. | The saved deadline makes purge eligible, subject to removal checks. |
| Restore protection | Blocks automatic age and pressure selection for 72 hours by default. | The saved Restore protection deadline |
| Gallery availability promise | Protects the available originals explicitly admitted to the promise, for up to 30 days by default. | The promise expires. Extensions require fresh admission. |
| Preservation hold | Blocks incompatible removal, including privacy erasure. | Explicit resolution. A review date is a reminder. |

Gallery promises check that the originals are available when admitted. Losing Viewer access leaves the promise intact. Future uploads need their own admission. These protections persist through restarts and cache loss. They consume the same quota without making a second copy, and can prevent new uploads. Expiry removes a blocker. Cleanup still needs authority, and protection supplies no backup or uptime guarantee.

## Trash, Restore and Resume

Trash keeps originals in place and charged to quota. Its Captures leave normal Curation and Gallery and stop receiving grouping or replay attachments, routing, delivery claims and preview prewarming. Owners can preview recoverable photographs. Restore first to download an original from [Gallery](gallery.md#download-photographs).

Moving to Trash records the originals in scope, reason, policy revision, delivery evidence and recovery deadline. The default 72 hours starts at durable entry. Retries, policy edits and storage pressure cannot change it. At expiry, purge becomes eligible. Once purge claims any original, Restore is unavailable even if the files remain. Partial or failed removal stays visible and remaining bytes count toward quota. [Restore a Capture from Trash](site/content/use/index.md#restore-a-capture-from-trash)

Restore keeps identities, Favorite, curation, the release snapshot and delivery history. It starts temporary protection without resetting original clocks. A repeated Restore leaves its deadline in place. The original policy applies again when that protection expires, so an overdue Capture can return to Trash. Restore frees no space.

New uploads can join an eligible Active Capture or create a separate Capture with new acceptance clocks. Restore never merges the Captures made while the older one was in Trash.

Restored release and unfinished delivery stay paused. An Owner or Administrator can **Resume** eligible work. A Curator, Administrator or Owner can **Retry** a delivery to its recorded target. Confirmed deliveries stay recorded. Resend and Reevaluate require their own confirmations.

## Quota pressure and admission

Each workspace has its own admission budget. Its storage limit cannot exceed the assigned filesystem allocation or borrow room from another workspace. Physical free space and its reserve still matter. Only the operator can resize an allocation, with writers stopped. [Resize an allocation](../deploy/operations/README.md#resize-an-allocation)

The capacity ring counts Photographs, Trash, Disk previews, Temporary / quarantined files and Reserved space. Written upload bytes count once, with only the unwritten remainder still reserved. PostgreSQL, memory-only previews, and delivered or downloaded copies sit outside the spool cap. **Storage details** shows Favorites and protected usage as overlapping subsets, with planned reclamation and historical removals shown separately. Amounts are always visible. Point to, focus or tap a segment to highlight its explanation.

**Remaining allowance** subtracts current usage and reservations from the saved limit. An over-limit workspace shows zero allowance and lists the excess. Without an active limit, the ring shows usage and reservations. Unconfirmed accounting appears as unavailable. A cached observation carries its timestamp and **Last known** label.

Cleanup starts at its high watermark and works toward its lower target. Set `0 < recovery target < high watermark <= quota`. The following priority applies to eligible Captures.

1. Ordinary, fully confirmed deliveries.
2. Explicit **No delivery intended**.
3. Fully confirmed Favorites.
4. Ordinary waiting or unmatched media.
5. Held or unfinished media.

A mixed Capture uses its most protective tier and latest eligibility boundary. Within a tier, the oldest common boundary comes first, with stable ordering for ties. Stars and file size do not set priority. Selection covers the deficit and counts the reclaimable space already selected in Trash, so waiting for those removals does not trigger more selection.

**Moving to Trash frees no space.** Pending reclamation cannot fund another upload. Unknown accounting blocks reservations until reconciliation. Unavailable storage, protected bytes or failed cleanup can also block admission. The capacity report lists concurrent blockers and the next possible purge deadline, if known.

Incoming uploads reserve space before acknowledgement. Acknowledgement requires durable bytes and their Asset record. It can proceed independently of cleanup, grouping, previews and delivery. When space runs out, admission pauses or fails while existing protections stay in force.

## Settings and safe activation

Every workspace starts with its required quota set to its allocation, including a single-workspace installation. You can lower the limit. Automatic original removal starts disabled. Open **Settings → Storage** from the header, or use **Storage settings** in Trash.

1. Check the limit and thresholds against the displayed allocation. Leave **Allow automatic cleanup** off. If the saved values suit your needs, go to step 3.
2. Choose **Review changes**. Check the changed fields and consequences, acknowledge the impact and choose **Save settings**. A lower quota takes effect immediately, even if occupancy exceeds it. You can save the quota alone with incomplete accounting, but uploads can stay paused until usage is confirmed.
3. Choose **Refresh capacity** and inspect **Storage details**. If usage remains unknown, verify that the spool root is available and belongs to this installation. A newer **Checked** timestamp alone does not confirm usage.
4. To enable automatic cleanup, first confirm the active saved limit and known usage. Review the change again and acknowledge it before saving. Incomplete impact evidence blocks activation.

**Allowance after proposed limit** compares current usage and reservations with your draft. An excess can block uploads. Expect no confirmed estimate without an active proposed limit and known usage. **Eligible now**, planned moves to Trash and planned reclamation show different stages. Incomplete plans remain unknown. **Back to editing** retains the draft and editor position. Change a field before reviewing and review again after editing.

Refreshing capacity preserves unsaved edits. You can refresh if saved settings are unavailable, but both reads must succeed before saving. If settings changed elsewhere, choose **Reload saved settings** before reviewing again. Changes to lifetimes affect newly accepted Assets. Updated recovery and protection durations apply to future actions and preserve existing promises.

## Permanent deletion and privacy erasure

**Delete permanently** and **Empty Trash** require explicit scope and confirmation. They can bypass the Trash recovery window. Gallery promises and preservation holds still apply.

Administrator privacy erasure can revoke Gallery promises and stop future work. An unresolved preservation hold keeps the request visibly pending. Removal must account for active readers, exports, previews, delivery or resync work, and writes. A worker lease expiring supplies no proof that I/O stopped. Uncertain remote delivery stays uncertain.

If storage is unavailable, removal remains pending. Only verified absence of an object already authorized for removal can establish that it is gone. After interruption, the worker uses the recorded authorization and verified progress. [Removal and recovery view](site/content/develop/architecture.md#retention-and-erasure)

Erasure removes known temporary copies and prevents stale jobs or recovery from recreating erased identities. It redacts private metadata, matching and history. Minimal suppression identities remain while old backups could recreate erased media. A genuine new upload is still possible. Erasure does not securely overwrite storage or remove backups, downloads or delivered copies. Disconnected Android devices can keep offline previews until they confirm loss of access. People can also [clear the offline copies](gallery.md#browse-saved-photos-offline-on-android).

Before restoring any backup, verify a complete, consistent recovery set and confirm that no erasure occurred since that recovery point. Uncertain erasure history blocks supported recovery. Keep the complete current suppression package and its identity outside the database backup and reapply it before exposing restored media. Startup alone cannot establish that the evidence is current. [Supported recovery boundary](../deploy/operations/README.md#supported-recovery-boundary)

1. Open **Storage and recovery** for the photograph. Choose **Erase photograph and private data**. If all originals are recorded removed, choose **Erase remaining private data**.
2. Review the photograph, all original variants and their availability, removal scope, holds and active or uncertain delivery. Originals already recorded removed show historical sizes and supply no available bytes to remove.
3. After checking the scope and irreversible consequences, select the acknowledgement and choose **Erase permanently**. Use **Cancel** or Escape to close the dialog before submission.

Find saved requests under **Settings → Storage → Privacy erasure requests** and choose **Check removal progress**. **Private metadata**, **Previews**, and **Originals and temporary copies** each report completed, pending, blocked or unconfirmed status. Check every surface before treating erasure as complete. Resolve the stated blocker, then use **Continue removal** to review and confirm the saved request. If submission or progress is uncertain, use **Check status** before submitting another request.

## Previews, history and visible status

Bounded memory-only caching writes no derivative files and loses previews on eviction or restart. Storage settings show the running cache mode, which changes after Server restarts. Choosing Memory keeps existing disk previews. Paging and crash dumps still need operator custody. Preview files may evict before originals. Purge removes retained derivatives, and erasure prevents their regeneration. Cache state supplies no proof of delivery or authority to delete.

Completed delivery-attempt detail expires after **90 days** and completed pressure history after **30 days**. Evidence for unfinished or ambiguous work, unresolved cleanup and preservation remains. Compact identities and matching evidence, frozen routing and curation, final outcomes and removal tombstones stay until explicit erasure. Expiry supplies no proof of delivery or deletion authority.

Retention status shows the deadlines, protections, pause reasons and byte/removal state for each variant. Time bars reflect observed intervals. Pressure selection can occur without advance warning, and there is no exact purge countdown. A stale view keeps its dated last-known status. SignalR hints prompt authorized reads, and periodic foreground reconciliation catches missed hints.

For implementation details, see the [Server retention API](../src/ShutterSpool.Server/README.md#retention-api), [persistence and restore evidence](architecture/persistence.md#privacy-erasure-and-restore-evidence), and [Infrastructure cleanup guide](../src/ShutterSpool.Infrastructure/README.md#retention-persistence-and-cleanup).
