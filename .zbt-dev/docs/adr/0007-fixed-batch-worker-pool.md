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

## Deferred work

Do not implement in v1: revit_plan_file_batch, automatic RAM calibration,
recommended_workers, dynamic CPU/RAM/I/O scaling, model-size sampling, or
automatic worker recycling. These remain a separate scheduler milestone.
