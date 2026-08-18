# Revit sessions and autonomous file jobs

## Interactive work

Use revit_list_available_targets, then either select an exact target_id or
create one with revit_ensure_session. revit_open_document activates the model
and deliberately leaves it open. Later tools continue in the same Revit until
revit_close_document or revit_stop_session is explicitly requested.

## Autonomous work

revit_start_file_job and revit_start_file_batch return job_id immediately.
Poll revit_get_file_job; change parallelism through
revit_set_file_job_workers; cancel through revit_cancel_file_job.

`worker_count` remains the explicit desired pool size. For batches, worker
process starts are separated by `worker_start_delay_ms`, which defaults to
10,000 ms and accepts 0 through 600,000 ms. The first worker starts immediately;
the interval applies to every later start, including scale-up workers and
replacements after an unexpected exit. `worker_count=1` therefore has no added
startup wait. Set the delay to 0 only when intentionally restoring the legacy
simultaneous-start behavior.

The supervisor stops launching replacements after three consecutive workers
fail to launch or exit without claiming a file while pending work remains. A
new worker's first file claim resets this counter; reaching plugin `ready`
alone does not, because a licensing failure can happen later in Revit startup.
If another healthy worker remains, it continues draining the durable queue at
reduced parallelism. If none remains, pending items fail with
`WORKER_START_FAILURE_LIMIT`; the original launch exception or exit code is
retained in job status. This bounds licensing or identity startup storms
instead of hiding them behind unlimited retries.

The chosen delay is stored in `job.json`. `revit_get_file_job` reports it as
`worker_start_delay_ms` and exposes durable launch timing and circuit-breaker
state from `supervisor.json`. This is an additive tool API change; no global
config, environment variable, or server CLI flag is required.

Server-managed Revit processes do not inherit the MCP host's environment
verbatim. Before interactive, test, or batch launches, the server rebuilds the
standard Windows environment for the current user and then adds only the
required `RVT_MCP_*` variables. This keeps Autodesk Licensing startup
independent of hosts that intentionally sanitize child-process environments
and avoids forwarding host-specific secrets into Revit.

Every batch step must be an object with a non-empty `tool`. `params` may be
omitted (equivalent to `{}`), but when present it must be an object. Invalid
steps are rejected before a job directory, supervisor, or Revit worker is
created.

Example step payload:

    [
      {
        "tool": "revit_analyze_model_statistics",
        "params": { "maxElements": 100000 }
      }
    ]

The worker uses the same command handler as an interactive MCP call. With
open_mode=auto, handlers marked Either or BackgroundDocument receive a
background DB.Document; unmarked handlers require the isolated worker's active
UI document. save_mode is none, in_place, or copy.

`audit_on_open` is an explicit opt-in and defaults to `false`, matching
RevitBatchProcessor. When enabled, the worker opens through `OpenOptions.Audit`;
it is never silently retried because Audit may delete or repair model data.

Jobs always skip numbered Revit backups. File-version selection is explicit:

- `version_policy=same_or_older` (default) processes both older files and files
  already in `target_version`; target-version files execute every step without
  an upgrade;
- `version_policy=upgrade_only` processes only older files;
- `version_policy=same_version_only` processes only files already in
  `target_version`.

A source newer than `target_version` fails before Revit opens it. A file
excluded by an explicit policy is a controlled `VERSION_POLICY_EXCLUDED` skip.
Durable schema-v1/v2 jobs retain their historical selection behavior when a
newer worker resumes them; only newly created schema-v3 jobs receive the new
default. Status and per-file results report the effective policy and whether an
upgrade was required.

For non-workshared files, `save_mode=none` still closes without persisting model
mutations. Use `save_mode=in_place` or `copy` when steps must change the RVT.

For newly created jobs, a local file-based workshared central or local model defaults to
`workshared_mode=detach_preserve_worksets`. The worker opens it detached while
preserving worksets, runs the requested steps, and uses Revit
`SaveAsCentral=true` with overwrite enabled directly at the input path. Before
Revit opens the model, the worker creates, flushes, hashes, and verifies a
unique immutable backup. After save and close, it verifies the target version,
`IsWorkshared`, `IsCentral`, and normalized `CentralPath == input path`.
For a workshared local input this intentionally converts the file at the input
path into a new file-based central; its recorded upstream central is never
modified or synchronized.
This applies regardless of the legacy `save_mode`, which continues to control
only non-workshared files. Set `workshared_mode=reject` for the former controlled
skip behavior.

`workshared_save_mode=replace_original_central` is the only supported central
save mode. `workset_open_mode` accepts `open_all` (default), `close_all`, or
`last_viewed`. An older model is never upgraded and replaced unless
`allow_version_upgrade=true`; a newer model is always rejected. Existing
schema-v1 jobs that do not contain these fields remain reject-on-read.

Same-path central replacement is deliberately restricted to local fixed
volumes. UNC/mapped/network locations, Revit Server, Autodesk Docs/cloud paths,
reparse-point paths, workshared files that are neither local nor central, locked targets, insufficient
free space, and mismatched central paths fail before the detached open. Run it
only in a maintenance window after users synchronize and stop working: the
sidecar lease prevents competing rvt-mcp workers but cannot prove that no other
Revit user has pending local changes.

Lifecycle manifests and the unique backup are retained beside the source and
in the job directory. A crash at or after `direct_save_started` is never
retried destructively.
Proven commits become completed with recovery metadata. Ambiguous states enter
the `recovery` queue and the overall job reports `attention_required`; preserve
all artifacts for manual recovery. Every ordinary saved result is re-read
through BasicFileInfo, checked for non-zero size and timestamp, and reports any
newly created numbered backup.

`inactivity_timeout_seconds` is the soft inactivity threshold for a job. It
defaults to 60 seconds, accepts 30 through 300, is stored in `job.json`, and is
reported by `revit_get_file_job`. Legacy job definitions without the field use
60 seconds.

Every Revit `ProgressChanged` event refreshes activity, so a long upgrade may
run indefinitely while Revit keeps reporting progress. Heartbeat persistence
is throttled to one write per second so high-frequency events do not slow
Revit.

When the soft threshold is reached, the supervisor writes a durable
`FILE_JOB_INACTIVITY_WARNING` for the exact worker and file attempt instead of
killing Revit immediately. `revit_get_file_job` returns the warning ID, last
activity, phase, default hard deadline, and maximum hard deadline. Without an
extension, a fixed 60-second decision grace applies and the worker is then
terminated by the existing PID-scoped watchdog behavior.

To keep a legitimate silent upgrade/regeneration/save alive, call
`revit_extend_file_job_watchdog` with `job_id`, the active `warning_id`, an
`extension_seconds` value from 61 through 1800, and a concise non-empty
`reason`. The value is an absolute number of seconds after `warning_utc`, not
an additive renewal. Each warning accepts one extension; an identical retry is
idempotent and a different second request is rejected. New activity,
cancellation, worker exit, replacement, item change, or terminal job state
invalidates the warning. The extension never carries into another file or a
later inactivity warning. The update tool durably queues the request; poll
`revit_get_file_job` until that warning reports `extension_status=accepted` or
`rejected` before assuming the deadline changed.

The batch failure processor follows RBP semantics: warnings are deleted;
errors prefer UnlockConstraints, DetachElements, then SkipElements; when none
applies, Revit's current/default resolution is executed. Every dialog and
failure decision is written under the job's logs directory.
