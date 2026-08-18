# ADR 0001: Invoke document lifecycle transitions through a deferred manifest command

Date: 2026-08-17

Status: Accepted locally for implementation

## Context

Document open, activation, and active-document close cannot be completed inside
the MCP `ExternalEvent` that receives the original request. The repository uses
a manifest-registered `IExternalCommand` as a second Revit UI context.

The hardened implementation attempted to post that command using
`RevitCommandId.LookupCommandId` with the manifest `AddInId`. Revit 2025 returned
no usable command, producing `BRIDGE_UNAVAILABLE` even though the `.addin`
manifest and command assembly were installed.

The same scenario also exposed a deadline mismatch: document tools request 180
seconds from the server, the coordinator waits 170 seconds, but both plugin
transports returned a timeout after 60 seconds.

## Decision

Invoke the manifest command through the Revit-created Ribbon item's
`CommandHandler`, scheduled on the WPF dispatcher at
`DispatcherPriority.ApplicationIdle`. Locate the item by the unique manifest
text `RvtMcp Document Lifecycle Bridge`. Keep the manifest command and the
existing lifecycle state machine.

Propagate a validated, capped request timeout from the server envelope to both
plugin transports. Document write tools use 180 seconds; the coordinator keeps
its 170-second semantic timeout so it can report outcome-unknown before outer
layers expire.

## Alternatives considered

- Manifest GUID through `LookupCommandId`: rejected because a manifest
  `AddInId` is not the journal command ID required by that API.
- Discover a journal command ID: rejected for now because discovery requires a
  prior UI invocation and the generated external-command ID is a UI detail.
- Run directly from `Idling`: deferred because it changes the context boundary
  and requires additional proof for `OpenAndActivateDocument` restrictions.
- Keep hard-coded 60-second transport waits: rejected because they contradict
  the lifecycle contract and mask the coordinator's outcome-unknown result.

## Consequences

- The bridge depends on internal `Autodesk.Windows` Ribbon objects, isolated
  behind reflection and a unique display name.
- Failures can distinguish missing Ribbon item, missing command handler, and
  deferred execution failure.
- Pipe and TCP transports share the same timeout semantics.
- Normal tools retain a 60-second request timeout.
- Revit restart remains necessary after rebuilding the plugin because the
  loader and manifest are not hot-reloadable.

## Confidence and verification

Confidence is high after runtime testing. Revit 2025 opened a local copy of the
supplied 2019 RVT through `revit_open_document`, remained connected for an open
lasting longer than the old 60-second transport deadline, saved it through
`revit_save_document`, and closed it through `revit_close_document` with
`document_closed_event` as the completion source.
