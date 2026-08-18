# ADR 0005: Pause lifecycle inactivity watchdogs for unknown dialogs

Date: 2026-08-17

Status: Accepted locally for implementation

## Context

ADR 0004 resets a 60-second inactivity deadline from Revit progress. A modal
dialog intentionally stops progress while Revit waits for a person, so treating
that interval as computational inactivity produces a false stall. Revit raises
`DialogBoxShowing` immediately before display and permits a narrow allowlist to
call `OverrideResult`, but exposes no generic dialog-closed event.

## Decision

Represent every non-allowlisted lifecycle dialog as an explicit
`awaiting_user_decision` state. Include the dialog ID, argument type, and exposed
message when available in correlated progress frames. The coordinator, plugin
transport, and MCP gateway pause inactivity expiry while the state is active.

Allowlisted dialogs retain their explicit override result and do not enter the
waiting state. A subsequent `ProgressChanged` event clears the waiting state and
becomes the new 60-second inactivity baseline. A final lifecycle result ends the
state without requiring a separate resume event. Connection loss and Revit
process failure remain terminal and are never hidden by the pause.

Keep the original synchronous MCP request open. Do not auto-dismiss unknown
dialogs, synthesize clicks, inspect pixels, or return early while Revit is still
executing the original operation.

## Alternatives considered

- Refresh the activity timestamp periodically: rejected because it conflates
  user waiting with actual Revit progress.
- Let the existing 60-second timeout fire: rejected because a known modal wait
  is not a stall.
- Return immediately and poll: rejected for this iteration because the Revit
  call remains blocked and requires a larger asynchronous job protocol.
- Detect dialog closure through Windows UI Automation: rejected because Revit
  progress/completion already supplies a safe resume signal without UI control.

## Consequences

- Unknown dialogs remain fully under user control and may wait indefinitely
  while the Revit process and transport stay alive.
- The current MCP client may not render internal progress frames, so the user
  may see the decision only in Revit until standard MCP progress forwarding is
  added.
- If dismissal is followed by neither progress nor completion, watchdogs remain
  paused because Revit provides no authoritative generic close notification.
