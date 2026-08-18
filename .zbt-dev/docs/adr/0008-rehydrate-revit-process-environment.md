# ADR 0008: Rehydrate the Windows user environment before starting Revit

Date: 2026-08-18

Status: Accepted locally for implementation

## Context

An MCP host may intentionally start `rvt-mcp` with a sanitized environment.
`ProcessStartInfo` then propagates that environment through the batch supervisor
to Revit. In the observed Codex launch, Revit exposed 22 variables to Autodesk
Licensing Agent versus 63 in a terminal-launched smoke test. The agent timed out
before registration and Revit exited with `vendor:SERVICE`.

## Decision

Before every server-managed Revit launch, build a fresh environment with
Windows `CreateEnvironmentBlock` for the current process token and
`bInherit=false`. Replace the inherited `ProcessStartInfo.Environment` with
that block, then add only the explicit `RVT_MCP_*` variables required by the
session or batch worker.

Apply this invariant to both interactive/test sessions and autonomous batch
workers. Failure to create the user environment is a launch failure; do not
fall back to the sanitized parent environment.

## Consequences

- Revit startup no longer depends on MCP-host environment policy.
- Codex-specific variables and secrets are not copied into Revit.
- Windows P/Invoke is added to the server, which is acceptable because Revit is
  Windows-only.
- Runtime acceptance must launch the server with a deliberately minimal
  environment, not only from a normal developer terminal.

Batch step parsing also fails fast when `tool` is absent/blank or `params` is
present but is not an object. This prevents a valid Revit launch from silently
running an empty or malformed operation.
