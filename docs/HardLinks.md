# Hard links on macOS

Open Hard Links (⌘1). Add files or folders and choose a writable destination on the same volume. Check the final path. Folder selections keep the top-level folder. Filters only affect the preview. The estimate adds the logical sizes of pending files and does not measure disk space reclaimed.

Matching names are skipped by default. Select a conflict to compare file data. Only files with matching SHA-256 digests qualify for conversion. Review permissions, resource forks and extended attributes separately. Applying choices returns to the preview. Confirm the destination list again when starting. A new preflight clears all approvals.

Conversion verifies both files again and saves the original alongside the destination as DuoLinnk-UUID.backup. Other links to the old file still point to it. The new link shares data and metadata with the source. After interruption, check both the target and any proposed backup path. A temporary .duolinnk-link- entry may remain.

Jobs run sequentially. Pause one or all, cancel a job or remove a waiting job. Cancellation keeps completed links. Run preflight again to skip linked files. Waiting jobs are session-only. Turning off history also disables recording for queued jobs. Save any backup paths before quitting if recording is off.
