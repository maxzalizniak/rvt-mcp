# ADR 0002: Handle upgrade dialogs with an operation-scoped allowlist

Date: 2026-08-17

Status: Accepted locally for implementation

## Context

Opening a Revit 2019 model in Revit 2025 can display modal upgrade notices.
During the representative MCP run, `Structural Analytical Model Upgrade`
blocked `OpenAndActivateDocument` until a person pressed Close. The Revit
journal identified it as
`TaskDialog_Views_Related_To_Analytical_Changed`.

Generic UI automation would be locale-dependent and could accept destructive
choices in unrelated dialogs. A global "dismiss every dialog" handler would
also interfere with normal manual Revit work.

## Decision

Subscribe to `UIControlledApplication.DialogBoxShowing` for the add-in lifetime,
but override a result only when all of these conditions hold:

- a lifecycle operation is currently owned by MCP;
- the action is `open`;
- the dialog ID is explicitly allowlisted;
- the selected result is explicitly assigned for that stable dialog ID.

The allowlist contains `TaskDialog_Views_Related_To_Analytical_Changed` with
`TaskDialogResult.Close` and `Dialog_Revit_DocWarnDialog` with Win32 `IDOK=1`.
The latter was observed during an 18-minute Revit 2019 → 2025 upgrade and
reported `0 Errors, 23 Warnings`; accepting OK lets Revit continue after
presenting its warnings. Both overrides are limited to MCP-owned `open`.
Record every dialog observed
during a lifecycle operation in diagnostics and in the operation response.
Unknown dialogs remain visible for a person and enter the explicit
`awaiting_user_decision` state defined by ADR 0005. Inactivity supervision is
paused until Revit reports progress or completes the original operation.

## Consequences

- The known analytical-model upgrade notice no longer blocks unattended opens.
- Matching is independent of localized captions and button text.
- Security, missing-link, save, overwrite, and other decision-bearing dialogs
  are not automatically accepted; they remain under user control without being
  misclassified as a 60-second Revit stall.
- New safe upgrade notices require an observed stable ID, an explicit policy
  addition, and a regression test.

## Verification

Verified in Revit 2025 against a fresh copy of the same Revit 2019 fixture.
`revit_open_document` completed without manual UI input in 99,360 ms and
reported `TaskDialog_Views_Related_To_Analytical_Changed` with
`dismissed: true`. Typed `revit_save_document` and `revit_close_document` then
completed successfully.

The document-warnings case was first verified negatively: progress stopped at
`Dialog_Revit_DocWarnDialog` and the 60-second inactivity watchdog returned
`DOCUMENT_OPERATION_OUTCOME_UNKNOWN`. A fresh end-to-end run is required after
adding the explicit `IDOK` policy.
