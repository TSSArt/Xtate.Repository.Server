# Xtate.Repository.Server Copilot instructions

## Repository at a glance

Xtate.Repository.Server makes an application of ASP.NET Core a central repository that knows in which host each state machine is, in PostgreSQL. The production project is `src/Xtate.Repository.Server/Xtate.Repository.Server.csproj`; tests are in `test/Xtate.Repository.Server.Test`.

Read [`.agents/AGENTS.md`](../.agents/AGENTS.md) for architecture, hazards and commands. Apply every matching file in [`.github/instructions`](instructions); those rules are more specific than this guide.

## Working approach

1. Decide whether the change belongs to the library or to the application that answers the event.
2. Read the terms and the rules in the README before changing `Tree`, `MachineDirectory` or `HostWork`.
3. Add a focused test and see it run against a real PostgreSQL.
4. Run the narrowest useful test before solution-wide validation.

## Before finishing

Confirm both targets (`net11.0` and `net10.0`), what happens without an answer of the application, the log records and their event ids, generated-file safety, and task-scoped changes.
