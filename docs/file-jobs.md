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
