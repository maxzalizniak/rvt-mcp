# ADR 0003: Preserve Revit add-in trust across updates

Date: 2026-08-17

Status: Accepted locally for implementation

## Context

Revit displays `TaskDialog_Security_Unsigned_File_Loading` before an unsigned
add-in starts. The add-in cannot handle this dialog itself because none of its
code has loaded yet. The user explicitly selected `Always Load` for `RvtMcp`.

After that choice, a full rebuild replaced `RvtMcp.Plugin.dll`. A subsequent
Revit 2025 launch loaded `RvtMcp` automatically without showing the security
dialog. This confirms that the current update path preserves Revit's stored
trust while the manifest identity remains stable.

## Decision

- Never rotate a published `RvtMcp` application `AddInId` during an ordinary
  update.
- Never rotate the published document-lifecycle bridge `AddInId` during an
  ordinary update.
- Keep `VendorId` equal to `bimwright`.
- Add a regression test containing the published IDs for Revit 2022–2027.
- Treat an intentional identity rotation as a breaking security change that
  requires an explicit migration note and a new user trust confirmation.

The updater does not click or suppress Revit's security dialog. Trust must be
granted by the user once. Production code signing remains the preferred future
way to provide verifiable publisher identity.

## Consequences

- `Always Load` survives normal DLL replacement and rebuild-based updates.
- A pull request that accidentally regenerates manifest GUIDs fails tests.
- A fresh machine or deliberate identity rotation still requires one explicit
  trust decision from the user.

## Verification

Verified on Revit 2025: after the user selected `Always Load`, Revit was closed,
the plugin was fully rebuilt and redeployed, and Revit was launched again. The
new session loaded `RvtMcp` without another security dialog and created its
`revit-2025.json` discovery record for process 22700.
