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

Jobs skip numbered Revit backups and target-version files. Central/workshared
models are controlled skips in v1. Every saved result is re-read through
BasicFileInfo, checked for non-zero size and timestamp, and reports any newly
created numbered backup.

The 60-second limit is inactivity, not total duration. Every Revit
ProgressChanged event refreshes it, so a long upgrade may run indefinitely
while Revit keeps reporting progress. Heartbeat persistence is throttled to
one write per second so high-frequency progress events do not slow Revit.

The batch failure processor follows RBP semantics: warnings are deleted;
errors prefer UnlockConstraints, DetachElements, then SkipElements; when none
applies, Revit's current/default resolution is executed. Every dialog and
failure decision is written under the job's logs directory.
