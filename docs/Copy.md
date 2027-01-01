# Smart Copy on macOS

Open Copy (⌘4), add files or folders, choose an existing destination and review the proposed paths. Start the copy or add it to the queue. Advanced settings apply to one job. Quitting discards waiting jobs. Cancelling a running job keeps completed files and allows the next job to start.

## Choosing a mode

Automatic mode prefers independent APFS clones on a compatible local volume. Otherwise it streams files starting at 16 MiB locally or 8 MiB on a mounted network share. Physical mode always streams. Clones share storage initially and do not protect against disk failure.

Incremental checks use size, modification time and available history. Strict comparison reads both files to check SHA-256. Enable verification separately to check new copies. Replacement, rsync and compatibility uploads always verify file data. Digests do not verify metadata or cloud synchronization.

## Conflicts and backups

Matching names are skipped by default. Select individual replacements and confirm the list. Each original moves to a sibling DuoLinnk-UUID.backup before the new file takes its place. Other hard links still refer to the original. A recorded job saves the proposed backup path before moving the original. If saving fails, replacement stops. After an interruption, review the job and check the backup before acting. Keep the mapping from the session summary if history is off.

## Interrupted copies

Open the job in Copy history and preview recovery. Select missing items, then confirm. Recovery never inherits replacement permission. A partial result means other entries still need attention. Quick review checks paths, identities and sizes. Use SHA-256 review to confirm content. Damaged summaries are counted and skipped without erasing their records.

Recorded, resumable streams of at least 8 MiB checkpoint every 8 MiB and at the end, except for replacements. Reconnect the original volume first. If identities change or partial data fails verification, review the files and start a fresh job in an empty directory. Transient failures can retry twice. Turning off history also disables persistent recovery for queued new jobs. See the [privacy notice](../PRIVACY.md).

## Mounted shares and rsync

Mount SMB in Finder first. Where exclusive rename is unavailable, new files use exclusive creation and a verified second write. Allow extra space for the largest file. A final name can appear before the file is complete. Check interrupted uploads before using them. Replacement still requires exclusive rename.

Choose only a trusted local rsync executable. The app passes mounted paths to it, with no remote rsync login. Pause takes effect between files. There is no in-file resume for rsync. A staging folder may contain plaintext after a failure. Inspect any reported path before handling it.
