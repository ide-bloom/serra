# The journal

Every change Serra makes to system settings goes through a crash-safe journal in `%ProgramData%\Serra\journal`. Set `SERRA_DATA_DIR` to move it (the tests do). Two operations change settings:

- **Per-image trial settings** (`ImageTrial`). Some mitigations exist only as per-image settings (payload restrictions, image dependency integrity), and most audit modes are per-image too. Trials of those, and all trials with `--trial-mode image`, set them temporarily with `Set-ProcessMitigation -Name <image> -Enable ...`.
- **Policy apply and rollback** (`PolicyApply`, `PolicyRollback`).

Creation-attribute trials change nothing and are not journaled.

## Records

Each operation is one JSON file, named by a sortable timestamp and a random suffix. It contains:

- the operation, its state, the creation time and the process id of the Serra that wrote it;
- `restore`: the complete Image File Execution Options snapshot of every affected image, which is what recovery must put back if the operation did not finish. For trials and applies this is the state before; for rollbacks it is the target state;
- for applies, the backup folder and the policy path.

A record is written to a `.tmp` file, flushed to disk (`FlushFileBuffers`) and renamed over the previous version. A crash at any point therefore leaves either the old record or the new one, never a torn one.

## Lifecycle

```mermaid
stateDiagram-v2
    [*] --> Pending: snapshot taken, before any change
    Pending --> Completed: operation finished (trial restored, or policy imported)
    Pending --> Recovered: next start restored the snapshot
    Completed --> RolledBack: serra rollback (applies only)
```

The order is always: capture the snapshot, write the Pending record, then change the setting. A trial restores its snapshot when it ends, then marks its record Completed.

## Recovery

Every start of `serra` (except `catalog`, `report`, `export`, `edit` and `fleet merge`, which never touch settings) and of the desktop app looks for Pending records:

- a record whose process is still running (same PID, started before the record, named `serra*`) belongs to a live Serra and is left alone;
- otherwise its snapshots are restored, in reverse order, and the record is marked Recovered;
- restoring needs elevation. Unelevated, Serra warns and leaves the records for the next elevated start.

`serra doctor` reports the number of unfinished entries.

## Tests

- **Unit tests** (`JournalTests`) simulate a crash after a setting changed and check that a fresh journal instance restores the exact snapshot. They also check that images which had no key end up with none, that completed entries are untouched, and that records round-trip.
- **The elevated integration test** starts a real `serra search --trial-mode image`, waits for a Pending trial record, and kills the process tree mid-trial. It confirms that the per-image settings were left behind, runs `serra doctor`, and checks that the Image File Execution Options key is exactly as before.
