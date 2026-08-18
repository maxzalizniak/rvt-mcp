# Progress-aware Revit document lifecycle operations

Updated: 2026-08-17

## Goal and acceptance criteria

Replace the 170/180-second total deadline used by document lifecycle tools with
progress-aware supervision suitable for large Revit upgrades. A lifecycle call
must remain alive for as long as Revit reports activity, report the latest known
progress through the internal transport, and fail only after a bounded period
without activity. Ordinary MCP tools keep their existing fixed timeout.

The implementation must not use Computer Use, window-title matching, or
screen-pixel inspection. It must continue to return one final response for the
original MCP tool call.

An unknown modal dialog must be distinguished from an inactive Revit process
as soon as `DialogBoxShowing` fires. Allowlisted informational dialogs may be
overridden automatically; every other dialog must remain visible for the user,
pause inactivity supervision at the coordinator, transport, and MCP gateway,
and resume the 60-second inactivity window when Revit reports activity again.

## Landscape scan

The first pass identified four distinct solution classes without ranking them:

1. Increase or remove the existing absolute timeout.
2. Observe Revit's database `ProgressChanged` event and reset a sliding
   inactivity watchdog whenever Revit reports progress-bar activity.
3. Convert document open/save/close into asynchronous jobs with separate
   start/status/result tools.
4. Forward progress notifications through the MCP request using the protocol's
   progress-token facility.
5. Represent a non-allowlisted `DialogBoxShowing` event as an explicit
   `awaiting_user_decision` liveness state rather than ordinary progress.

Local reflection against the installed Revit 2025 `RevitAPI.dll` confirmed that
`ControlledApplication.ProgressChanged` is available. Its event arguments expose
`Caption`, `LowerRange`, `UpperRange`, `Position`, and `Stage`; the stage enum
contains `Started`, `RangeChanged`, `PositionChanged`, `CaptionChanged`,
`Unchanged`, and `Finished`. This is the API counterpart of Revit's visible
lower-left progress indicator.

## Architectural hypotheses

1. A larger total deadline is enough if selected conservatively.
2. A sliding inactivity deadline driven by `ProgressChanged` can supervise one
   synchronous lifecycle request without predicting model duration.
3. MCP progress notifications alone solve the timeout problem.
4. A hybrid design should use Revit progress as the liveness source, forward
   internal heartbeat frames through pipe/TCP, and let every waiting layer use
   inactivity rather than total elapsed time.
5. Unknown-dialog waiting can be represented in three ways: keep touching the
   activity timestamp, pause the watchdog with a separate state flag, or return
   early and convert lifecycle calls into externally pollable jobs.

## Deep comparison

| Approach | Advantages | Limitations | Decision |
|---|---|---|---|
| Larger fixed timeout | Very small change | Still fails on a sufficiently large model; delays detection of a real stall | Rejected |
| No timeout anywhere | Never aborts a legitimate upgrade | A modal dialog, Revit bug, or broken event path can hold the request forever | Rejected |
| Revit `ProgressChanged` + sliding watchdog | Uses the same operation state that drives Revit's progress UI; total duration is unbounded while activity continues | Requires propagation across coordinator, transport, and server; not every Revit operation guarantees fine-grained events | Recommended |
| MCP progress notifications | Standard client-visible progress when the caller supplies a progress token | Notifications do not replace completion or timeout policy; client support and request-context plumbing vary | Follow-up enhancement |
| MCP task start/status/result | Survives client request deadlines and enables reconnect/polling | Larger public API and persistence change; task support is newer and unnecessary for the current single-session workflow | Deferred |
| Repeatedly touch activity while a dialog is visible | No new state in the protocol | Falsely reports user waiting as Revit computation and cannot distinguish a forgotten dialog from real progress | Rejected |
| Explicit `awaiting_user_decision` state | Immediately distinguishes a modal decision from a stall; preserves the original synchronous operation and safely disables only inactivity expiry | Revit has no generic dialog-closed event, so resumption must be inferred from later progress or final completion | Recommended |
| Return `USER_ACTION_REQUIRED` immediately | Makes the modal visible to the MCP caller without keeping that call open | The original Revit API call is still blocked and the single plugin transport cannot safely accept a replacement lifecycle request | Rejected |

## Recommendation

Subscribe each plugin build to `ControlledApplication.ProgressChanged` and keep
an operation-scoped, thread-safe snapshot. Every event updates the last-activity
timestamp and records caption, range, position, percentage, stage, and sequence.

Replace the coordinator's one-shot 170-second timer with a periodic inactivity
watchdog. Use 60 seconds as the initial stall threshold: it is not a limit on
total upgrade duration, because each progress event resets it. The timeout error
must include the last progress snapshot and explicitly report inactivity rather
than total elapsed duration.

While a lifecycle request is outstanding, pipe/TCP transports should emit
correlated internal `progress` frames when the snapshot changes and periodic
heartbeat frames while it remains active. The MCP server must keep such frames
attached to the pending request and apply the same sliding inactivity rule.
Non-lifecycle requests retain their fixed 60-second behavior.

When `DialogBoxShowing` fires during an owned lifecycle operation, apply the
operation-scoped allowlist first. A successful `OverrideResult` is ordinary
activity. For every non-allowlisted dialog, set
`awaiting_user_decision=true`, retain the stable dialog ID, runtime argument
type, and exposed message where available, and send that state in the same
correlated progress frame. All inactivity watchdog layers must treat this flag
as a pause rather than continually changing `last_activity_utc`.

The next Revit `ProgressChanged` event clears the flag and records that event as
the new inactivity baseline. A final success/error also ends the wait directly.
Revit exposes no generic dialog-closed companion event, so a user dismissal
followed by a silent Revit phase remains paused until progress or completion;
this is safer than declaring an operation stalled while Revit is still inside
a known user-decision boundary. Process/transport disconnect remains an
immediate failure and is not suppressed by this state.

Progress frames require an explicit `supports_progress_frames=true` capability
bit in the request envelope. Without it, the plugin returns only the final frame;
this preserves compatibility when a plugin DLL is updated before its server.

The first implementation keeps the public MCP call synchronous. Official MCP
progress notifications can be added later without changing the Revit-side
liveness model; asynchronous MCP tasks remain an option only if host-level
request limits still terminate healthy upgrades.

## Verification strategy

- Unit-test progress percentage normalization, sequence/activity updates, and
  inactivity policy selection.
- Build plugin projects for every supported Revit year and the MCP server.
- Sign the freshly deployed local DLL before starting Revit.
- Open an older local RVT in Revit 2025, confirm runtime progress events in the
  plugin log/internal heartbeat path, and verify that the original call returns
  after an operation longer than the former 180-second ceiling.
- Negative test: simulate stale activity and confirm a bounded
  `DOCUMENT_OPERATION_STALLED` response with the last known progress.
- Modal test: mark a request as awaiting a user decision, verify that all
  inactivity policies stay paused beyond 60 seconds, then deliver new Revit
  progress and verify that the 60-second window restarts from that event.

## Risks and open questions

- `ProgressChanged` is application-wide. Snapshots must only be captured while
  the MCP coordinator owns a lifecycle operation.
- A Revit operation may have a long phase that emits no progress-bar event. The
  60-second inactivity threshold intentionally preserves upstream's fast failure
  behavior. Record the maximum observed silence so production measurements can
  show whether a particular Revit phase needs a larger configurable threshold.
- Internal heartbeat frames keep this server implementation alive, but an MCP
  host may impose its own hard tool-call deadline. If observed, expose the same
  progress through MCP notifications or adopt MCP tasks rather than increasing
  another fixed deadline.
- `DialogBoxShowing` is a pre-display notification and does not expose a generic
  close event. Resumption therefore depends on later Revit progress or the
  lifecycle result; the protocol must not pretend it observed a close.

## Sources

- https://help.autodesk.com/cloudhelp/2026/ENU/Revit-API-MainReference/files/html/35859972-2407-3910-cb07-bbb337e307e6.htm — Autodesk `ControlledApplication` reference, including `ProgressChanged`, checked 2026-08-17.
- https://help.autodesk.com/cloudhelp/2026/ENU/Revit-API-MainReference/files/html/a5b8870c-d2b8-d3e8-fa35-e9e2166d54f5.htm — Autodesk `DialogBoxShowing` reference, including event timing, argument subtypes, `OverrideResult`, and API restrictions, checked 2026-08-17.
- https://help.autodesk.com/cloudhelp/2021/ENU/Revit-API/files/Revit_API_Developers_Guide/Advanced_Topics/Events/Revit_API_Revit_API_Developers_Guide_Advanced_Topics_Events_Database_Events_html.html — Autodesk database events guide, checked 2026-08-17.
- https://help.autodesk.com/cloudhelp/2026/ENU/Revit-API-MainReference/files/html/7e5bc7a1-0475-b2ec-0aec-c410015737fe.htm — Autodesk `DocumentOpened` completion event reference, checked 2026-08-17.
- https://modelcontextprotocol.io/specification/2024-11-05/basic/utilities/progress — MCP progress notification specification, checked 2026-08-17.
- https://csharp.sdk.modelcontextprotocol.io/concepts/progress/progress.html — MCP C# SDK progress guidance, checked 2026-08-17.
- https://modelcontextprotocol.io/specification/2025-11-25/basic/utilities/tasks — MCP task lifecycle specification, checked 2026-08-17.
- Installed `C:\Program Files\Autodesk\Revit 2025\RevitAPI.dll` and `RevitAPI.xml` — reflected/inspected locally 2026-08-17.

## Change history

- 2026-08-17 — Added explicit unknown-dialog waiting semantics and compared
  pause propagation with timestamp touching and early MCP return.
