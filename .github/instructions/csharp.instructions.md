---
applyTo: "src/**/*.cs"
---

# C# source instructions

## Style and compatibility

- Follow `.editorconfig`: tabs, nullable annotations, analyzer rules, using order, and existing naming conventions.
- Match the AGPL header and current style in adjacent source files.
- Preserve both target frameworks: use no API that only .NET 11 has.

## Architecture

- Use the container of ASP.NET Core with constructor injection, and `ILogger<T>` with `[LoggerMessage]`.
- Leave the question who calls to the event. Refuse the request when there is no answer.
- Keep SQL in `Data`, HTTP in `Endpoints`, and the rules of a tree in `Trees`.
- Log a refused request, a failed handler and a tree that changes its host, each with an event id of its own. Never log a token or the content of a delayed event.

## Generated and dependency files

- Keep dependency versions in `Directory.Packages.props` and omit versions from `PackageReference` items.
- Do not edit generated build-property files or build output.

## Verification

- Add focused tests for behavior changes, including error paths when relevant.
- Build both targets.
