# ADR 0004: Supervise document lifecycle calls by Revit activity

Date: 2026-08-17

Status: Accepted locally for implementation

## Context

ADR 0001 aligned the server, plugin transport, and coordinator around a
170/180-second total deadline. That repaired the earlier 60-second mismatch but
still assumes an upper bound on model upgrade duration. Large models can
legitimately exceed it, while simply removing every timeout would make a modal
dialog or stalled Revit operation wait forever.

Revit exposes `ControlledApplication.ProgressChanged`, the API event backing
operations that have progress-bar data. It supplies the caption, range,
position, and lifecycle stage required to distinguish ongoing work from a
silent stall.

## Decision

For `activate_document`, `create_project`, `open_document`, `save_document`, and
`close_document`, replace total elapsed deadlines with a 60-second sliding
inactivity watchdog. Any Revit progress event owned by the pending lifecycle
operation resets the watchdog. Total runtime is therefore unbounded while Revit
continues to report activity.

Carry correlated progress/heartbeat frames over the existing newline-delimited
pipe/TCP connection. These frames do not complete the request; they update the
server-side pending request's last-activity time. Only the final response removes
the request from the pending map.

The server must explicitly advertise `supports_progress_frames=true` in each
request. A newer plugin suppresses intermediate frames for older servers, so a
rolling local update cannot make an old reader mistake progress for completion.

Keep fixed 60-second deadlines for ordinary commands. Return the last progress
snapshot in both successful lifecycle results and stalled-operation errors.

This decision supersedes only the fixed lifecycle deadline portion of ADR 0001.
Its deferred manifest-command bridge remains unchanged.

ADR 0005 refines this decision for known modal waits: a non-allowlisted
`DialogBoxShowing` event pauses inactivity expiry instead of being treated as
missing Revit progress.

## Alternatives considered

- Increase the absolute timeout: rejected because model duration remains
  unknowable.
- Remove all timeouts: rejected because genuine stalls become permanent.
- MCP progress notifications only: deferred because notification support does
  not itself define completion or stall semantics.
- Asynchronous start/status/result jobs: deferred as a larger public-contract
  change; reconsider if a host imposes an unavoidable hard request deadline.

## Consequences

- Plugin startup/shutdown must subscribe/unsubscribe `ProgressChanged` in every
  supported Revit version.
- Transport and server parsers gain a non-terminal progress envelope.
- Progress supervision remains safe if percentage moves backward or the range
  changes; liveness depends on event time/sequence, not monotonic percentage.
- A long Revit phase with no progress event can still be classified as stalled
  after 60 seconds. The error includes the measured maximum silence between
  events so this threshold can be validated against real upgrades and tuned
  threshold from measured runs.
- Existing MCP tool names and synchronous return values do not change.
