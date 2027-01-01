# Hard links on macOS

Open Hard Links (⌘1). Add files or folders and choose a writable destination on the same volume. Check the final path. Folder selections keep the top-level folder. Filters only affect the preview. The estimate adds the logical sizes of pending files and does not measure disk space reclaimed.

Matching names are skipped by default. Select a conflict to compare file data. Only files with matching SHA-256 digests qualify for conversion. Review permissions, resource forks and extended attributes separately. Applying choices returns to the preview. Confirm the destination list again when starting. A new preflight clears all approvals.

Conversion verifies both files again and saves the original alongside the destination as DuoLinnk-UUID.backup. Other links to the old file still point to it. The new link shares data and metadata with the source. After interruption, check both the target and any proposed backup path. A temporary .duolinnk-link- entry may remain.

Jobs run sequentially. Pause one or all, cancel a job or remove a waiting job. Cancellation keeps completed links. For interrupted or cancelled tasks, select Continue Creating in History. Review the fresh draft and confirm again. Linked files are skipped. A changed source list or identity requires a new task. Waiting jobs are session-only. Turning off history also disables recording for queued jobs. Save any backup paths before quitting if recording is off.

In History, choose Review Conversions after an interruption. Restore Original checks the folder, backup identity and SHA-256, then moves the backup back only if its destination is vacant. Review any temporary links separately. Imported and older records without a local journal require manual review. With recording disabled, recovery is unavailable after quitting.

The local history stores the initial manifest, changes every 1,024 entries and a journal before moving an original. Final saves consolidate the record. After an interruption the disk can be ahead of the last checkpoint.

Build 21 records a completed restoration separately. For unresolved Build 20 records, a later conversion can establish recovery if the destination is linked and its later backup matches the original identity and digest. Review Conversions lets you locate a verified temporary link and confirm moving it to Trash after recovery. It may still count as a link in Trash. There is no permanent deletion fallback.

Dashes indicate unverified counts. List progress includes folders and skipped items. The creation count tracks new links only.
