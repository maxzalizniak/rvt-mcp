# Revit document lifecycle bridge

Updated: 2026-08-17

## Goal and scope

Make the existing `revit_open_document`, `revit_activate_document`,
`revit_save_document`, and `revit_close_document` tools reliable for a real
Revit 2025 upgrade workflow. The representative case is opening a non-workshared
Revit 2019 RVT from the fixed `M:` drive, saving it in Revit 2025, verifying the
saved format, and closing it without UI automation or `send_code_to_revit`.

The investigation is limited to the existing document-lifecycle architecture.
It does not add cloud, central, or workshared document support.

## Acceptance criteria

- A manifest-registered lifecycle bridge can be invoked from an MCP
  `ExternalEvent` request after that request returns control to Revit.
- An upgrade/open or save operation may run longer than 60 seconds without the
  plugin transport returning a premature timeout.
- A hung lifecycle operation still reaches a bounded inactivity result; the
  original 170/180-second total deadline is superseded by ADR 0004.
- The known analytical-model upgrade notice is dismissed by stable dialog ID
  only while MCP is opening a document.
- Normal commands retain their existing 60-second timeout.
- Unit tests cover timeout selection and the lifecycle state transitions.
- The positive scenario and one negative scenario are exercised in Revit 2025.

## Search coverage

The landscape pass covered Autodesk's command-posting contract, external command
registration and execution, `Idling`, and the repository's current and previous
lifecycle implementations. A second pass compared the approaches below against
the observed Revit 2025 failure and the installed `.addin` manifest.

Search terms included `RevitCommandId LookupCommandId`, `PostCommand external
command`, `OpenAndActivateDocument`, `Idling`, `External Tools`, and
`CommandHandler`. The dialog pass also covered `DialogBoxShowing`,
`TaskDialogShowingEventArgs`, `OverrideResult`, and Revit's no-dialog mode.

## Architectural hypotheses

1. Keep `UIApplication.PostCommand`, but discover and persist the external
   command's journal command ID.
2. Restore the previous deferred execution of the manifest command's actual
   Ribbon `CommandHandler`, while retaining the newer lifecycle state machine.
3. Execute `OpenAndActivateDocument` directly from `Idling` and remove the
   manifest bridge.
4. Treat transport timeout as request metadata so long-running lifecycle calls
   can use the same deadline through server and plugin layers.

## Comparison

| Approach | State and evidence | Advantages | Limitations | Fit |
|---|---|---|---|---|
| `PostCommand` with manifest `AddInId` | Current implementation; reproduced as `BRIDGE_UNAVAILABLE` | Uses public API | `LookupCommandId` expects a journal command ID, not the manifest GUID | Rejected |
| `PostCommand` with discovered journal ID | Autodesk documents journal lookup and permits posting external commands | Public execution API after discovery | External command IDs are UI-generated, require prior discovery, and are not represented by the manifest `AddInId` | Possible but brittle |
| Deferred Ribbon `CommandHandler` | Existing repository implementation in commit `7d1d8e0`; same pattern is already used by the personal debug bridge | Produces a real `IExternalCommand` context and works without a pre-recorded journal ID | Depends on internal `Autodesk.Windows` UI objects; requires careful idle dispatch and diagnostics | Recommended for the current bridge |
| Direct `Idling` transition | Autodesk documents `Idling` as a safe API-access context | Avoids internal Ribbon API and the extra manifest command | `OpenAndActivateDocument` has event-context restrictions; moving lifecycle UI transitions here would require a new runtime proof and changes the established architecture | Deferred |
| Per-command hard-coded transport timeout | Simple local edit | Small diff | Duplicates policy in pipe/TCP transports and drifts from server timeout | Rejected |
| Request-carried timeout with validation | Server already owns the requested timeout | One policy for pipe and TCP; preserves 60 s defaults and enables lifecycle calls | Adds one optional envelope field and requires bounded validation | Recommended |
| Global no-dialog mode | Revit supports suppressing some dialogs through configuration | Broad unattended behavior | Changes user-level Revit behavior and does not provide a narrow per-operation safety boundary | Rejected |
| UI automation by title/button text | Can click arbitrary modal windows | Works outside the Revit API | Locale-dependent and unsafe for decision-bearing dialogs | Rejected |
| Scoped `DialogBoxShowing` allowlist | Official Revit event exposes stable dialog IDs and `OverrideResult` | Locale-independent, auditable, limited to MCP-owned opens | Each safe dialog needs explicit classification and a tested result | Recommended |

## Useful architectural patterns

- A lifecycle request must leave the MCP `ExternalEvent` before invoking a UI
  transition. The bridge command is the explicit context boundary.
- The coordinator owns semantic timeout and outcome-unknown behavior; transport
  timeouts must be slightly longer and the server timeout must be longer again.
- Transport request metadata should be validated and capped before it controls a
  blocking wait.
- State-machine tests remain independent of Revit, while the final proof must run
  in a real Revit session.

## Recommendation

Restore deferred execution of the installed External Tools command by finding
the unique Ribbon item by its manifest text and invoking its Revit-provided
`CommandHandler` at `DispatcherPriority.ApplicationIdle`. Keep the hardened
state machine, event correlation, timeout reporting, and manifest command.

Carry a bounded `timeout_seconds` value in the server-to-plugin request envelope.
The plugin transport should use the requested value, while document lifecycle
tools use 180 seconds and the coordinator returns an outcome-unknown result at
170 seconds. `save_document` must use the same 180-second server timeout as open,
activate, create, and close.

## Impact on the implementation

- Replace `LookupCommandId(BridgeAddInId)` in
  `DocumentLifecycleCoordinator.RevitDocumentLifecycleHostAdapter.PostBridge`.
- Add a small shared timeout policy used by both named-pipe and TCP transports.
- Include the requested timeout in `ToolGateway.SendToRevit` envelopes.
- Add pure unit tests for timeout normalization and lifecycle command deadlines.
- Add targeted debug logging for bridge discovery and execution failures.
- Subscribe to `DialogBoxShowing`, auto-close only the allowlisted analytical
  upgrade notice during `open`, and report all observed lifecycle dialogs.

## Risks and open questions

- `Autodesk.Windows` is not a public Revit API surface. The implementation uses
  reflection and a unique text identifier to contain that dependency.
- The bridge item must remain present in the installed `.addin` manifest.
- Very large upgrades may exceed 170 seconds. ADR 0004 replaces this total
  deadline with progress-aware inactivity supervision.
- Some TaskDialogs may expose an empty ID. Those remain manual blockers unless
  a stable, non-localized discriminator and safe result are established.

## Sources

- https://help.autodesk.com/cloudhelp/2018/ENU/Revit-API/Revit_API_Developers_Guide/Advanced_Topics/Commands.html — Autodesk Revit API Developers Guide, command lookup and posting contract, checked 2026-08-17.
- https://help.autodesk.com/cloudhelp/2026/ENU/Revit-API-MainReference/files/html/b0df464d-1733-ea9e-ac40-399fa9c9a037.htm — Autodesk `UIApplication.PostCommand` reference, checked 2026-08-17.
- https://help.autodesk.com/cloudhelp/2026/ENU/Revit-API-MainReference/files/html/56145d84-e948-730a-dc72-2a7b88a50a99.htm — Autodesk `UIApplication.Idling` reference, checked 2026-08-17.
- https://help.autodesk.com/cloudhelp/2025/ITA/Revit-API/files/Revit_API_Developers_Guide/Introduction/Add_In_Integration/Revit_API_Revit_API_Developers_Guide_Introduction_Add_In_Integration_Add_in_Registration_html.html — Autodesk add-in registration guide, checked 2026-08-17.
- https://help.autodesk.com/cloudhelp/2026/ENU/Revit-API-MainReference/files/html/a5b8870c-d2b8-d3e8-fa35-e9e2166d54f5.htm — Autodesk `DialogBoxShowing` reference and `OverrideResult` example, checked 2026-08-17.
- https://help.autodesk.com/view/RVT/2025/ENU/?guid=GUID-AB2415E9-FA1A-43F1-820E-D3F7127D30DB — Autodesk no-dialog mode documentation, checked 2026-08-17.
- Local repository commits `7d1d8e0` and `c8cbe2a` — previous and current lifecycle bridge implementations, inspected 2026-08-17.

## Change history

- 2026-08-17 — Initial investigation of `BRIDGE_UNAVAILABLE` and the premature
  60-second transport timeout in the Revit 2025 upgrade scenario.
- 2026-08-17 — Added the operation-scoped dialog policy after reproducing
  `TaskDialog_Views_Related_To_Analytical_Changed` in the supplied 2019 model.
- 2026-08-17 — Superseded the fixed lifecycle deadline with the progress-aware
  watchdog researched in `revit-document-lifecycle-progress.md`.
