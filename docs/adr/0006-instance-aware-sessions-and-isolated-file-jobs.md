# ADR 0006: Instance-aware sessions, persistent test targets, and isolated file jobs

Date: 2026-08-17

Status: Accepted locally for implementation

## Context

One discovery file per Revit year cannot distinguish two processes of the same
release. It also forces interactive work, add-in tests, and unattended file
upgrades through one lifecycle even though their safety requirements differ.
RevitBatchProcessor demonstrates that unattended file work is more robust when
each worker owns a Revit process, opens a DB.Document in the background, and
records durable progress outside Revit.

## Decision

Provide two production routes and one development route:

1. Interactive sessions are explicit target_id instances with role
   interactive. Opening a model leaves both the model and Revit open.
2. Autonomous jobs use a durable queue and isolated Revit workers. Workers do
   not publish discovery, transport, Ribbon, toast, or History UI.
3. Add-in development reuses an explicitly selected test target until a core
   add-in or manifest change makes a restart technically necessary.

Discovery schema v3 publishes target_id, year, pid, and role in
revit-<year>-<pid>.json. A legacy per-year alias remains for older servers.
Selecting by year remains compatible only when exactly one instance matches;
otherwise the server returns an ambiguity error.

Autonomous jobs pass steps that name existing MCP handlers. The shared
CommandDispatcher remains the only handler registry. RevitCommandContext
carries an explicit background document, while handler capabilities declare
BackgroundDocument, ActiveUiDocument, or Either. Unmarked handlers remain
UI-only.

Only batch workers use the RBP-like aggressive dialog policy, Win32 PID-scoped
button fallback, warning deletion/failure resolutions (including Revit's
default resolution when no preferred RBP resolution applies), and a 60-second
sliding inactivity watchdog driven by throttled Revit ProgressChanged
heartbeats. Interactive and test sessions keep conservative dialog handling.

## Consequences

- Multiple Revit processes of one year are deterministic and addressable.
- A crash or stuck dialog in a batch worker cannot terminate an interactive or
  test Revit.
- Background-compatible commands avoid the cost and fragility of UI document
  activation; UI-only commands can still use the isolated worker UI route.
- Runtime target/PID state remains under %LOCALAPPDATA%\RvtMcp, outside Git.
- Existing clients may keep using a unique year selector, but automation should
  persist the returned target_id for the current session.
