# ADR 0007: Explicit fixed worker pool before resource-aware scheduling

Date: 2026-08-17

Status: Accepted locally for implementation

## Context

Large upgrade campaigns may contain thousands of RVT files. Automatically
choosing concurrency requires reliable RAM calibration by model size, CPU and
I/O observation, startup cost measurement, and worker memory-leak recycling.
Those controls are useful but substantially expand the first implementation.

## Decision

Version 1 exposes host CPU, RAM, disks, and Revit process memory without making
a recommendation. Jobs start with explicit worker_count=1 by default and are
limited by configuration batchMaxWorkers=4. The agent may change the desired
pool during a job:

- increasing the count launches independent Revit processes;
- decreasing it lets excess workers finish their current file and exit;
- each worker atomically claims the next file from one durable queue;
- a worker crash fails only its claimed file and does not stop the queue.

The supervisor state and per-file results live under
%LOCALAPPDATA%\RvtMcp\jobs\<job-id>.

Worker process creation is deliberately paced. `worker_start_delay_ms` is a
per-job value with a 10-second default and a supported range of 0 through 10
minutes. The first process starts immediately; the minimum start-to-start
interval applies equally to the initial pool, later scale-up, and replacement
workers. A zero value is the explicit compatibility escape hatch for the
original simultaneous-start behavior.

Replacement is bounded by a startup circuit breaker. Three consecutive launch
failures or exits without a file claim while pending work remains stop further
launches. A new worker's first claim resets the counter; plugin `ready` alone
does not, because licensing can still fail later in Revit startup. Existing
healthy workers keep draining the queue, but if none remains the pending files
fail with `WORKER_START_FAILURE_LIMIT`. This preserves the underlying launch
error or exit code and prevents licensing failures from becoming an infinite
retry storm.

## Deferred work

Do not implement in v1: revit_plan_file_batch, automatic RAM calibration,
recommended_workers, dynamic CPU/RAM/I/O scaling, model-size sampling, or
automatic worker recycling. These remain a separate scheduler milestone.
