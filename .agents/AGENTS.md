# Xtate.Repository.Server repository guide

Use this guide as the first source of repository context. The terms and the rules of the server are in the [README](../README.md).

## Project purpose

Xtate.Repository.Server makes an application of ASP.NET Core a central repository that knows in which host each state machine is and keeps
delayed events, in PostgreSQL.

| Path | Purpose |
| --- | --- |
| `src/Xtate.Repository.Server/Xtate.Repository.Server.csproj` | Library and NuGet package |
| `test/Xtate.Repository.Server.Test/Xtate.Repository.Server.Test.csproj` | MSTest tests |
| `docs/http-api.ru.md` | The HTTP interface with examples, for developers of hosts |
| `Xtate.Repository.Server.sln` | Repository solution |

The library and the tests target `net11.0` and `net10.0`.

## Architecture

- `Hosting/RepositoryServerExtensions.cs` is the composition root: `AddRepositoryServer` and `MapRepositoryServer`.
- `Access` holds the event and `AccessQuestion`, which asks it. Who calls is the decision of the application; who has which tree is that of the library.
- `Endpoints` holds the HTTP requests and their bodies. It checks what comes in and turns refusals into statuses.
- `Trees` holds the rules of who has a tree and which hosts are lost, free of SQL and HTTP.
- `Data` holds the SQL: `MachineDirectory`, `DelayedEvents`, `HostWork`, `TreeTable` and `RepositoryDatabase` (the tables).

The library depends on the ASP.NET Core framework and Npgsql only: on no other library of Xtate, and not on the engine.
Public are the event with its context, the two extension methods and `RepositoryDatabase`. Everything else is internal.

## Code conventions and hazards

- Follow `.editorconfig`: tabs, nullable annotations, analyzer rules, and existing naming/style.
- The container is that of ASP.NET Core with constructor injection, and the log is `Microsoft.Extensions.Logging` with `[LoggerMessage]`.
- No `ConfigureAwait(false)`: ASP.NET Core has no synchronization context.
- Fail closed: no answer and a failed handler both refuse the request.
- Every statement names the tenant of the host.
- Every transaction locks the tree first and what belongs to it afterwards.
- The bodies are read and written with the JSON of the library, never with the options of the application.
- Never log a bearer token or the content of a delayed event.
- Never change a script that was released: add the next one. Its checksum is in every database.
- The folder is `Scripts`, not `Sql`: `.gitignore` ignores every `sql/` folder.
- An event id is from the range of its class in the README.
- Treat `Directory.Build.props` and `Global.Packages.props` as generated; keep package versions in `Directory.Packages.props`.
- Ignore `bin`, `obj`, `TestResults`, and IDE metadata.

Path-specific rules in `.github/instructions` take precedence for matching files.

## Build and test

```powershell
dotnet restore
dotnet build Xtate.Repository.Server.sln
dotnet test Xtate.Repository.Server.sln
```

The tests of the database need the two connection strings of the README; without them they are inconclusive, which is not a pass.

## Change checklist

1. Decide whether the change belongs to the library or to the application that answers the event.
2. Add a focused test; what a host sees is tested over the network.
3. Build and test both targets.
4. A change of a request or an answer is one of the contract: change the README, `docs/http-api.ru.md` and the client (`Xtate.StateMachineRepository.Client` of the main repository) with it.
5. Keep generated files and unrelated existing work untouched.
6. Update the README when the event, a rule, a limit, a table or an event id changes.
