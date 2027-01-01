# Xtate.Repository.Server

[![NuGet](https://img.shields.io/nuget/v/Xtate.Repository.Server.svg)](https://www.nuget.org/packages/Xtate.Repository.Server)
[![CodeQL](https://github.com/TSSArt/Xtate.Repository.Server/actions/workflows/codeql.yml/badge.svg)](https://github.com/TSSArt/Xtate.Repository.Server/actions/workflows/codeql.yml)
[![License: AGPL-3.0-or-later](https://img.shields.io/badge/license-AGPL--3.0--or--later-blue.svg)](LICENSE)

What it does: makes an application of ASP.NET Core a central repository of state machines. That is an HTTP service that several hosts share.
It knows in which host each state machine is, gives the trees of a lost host to the others, and keeps the delayed events of those that
sleep, in PostgreSQL. Any number of instances of the application may run.

It knows state machines, trees, the hosts that run them and their delayed events, and nothing else. What a state machine stores is not here but on a persistence server, for example
[Xtate.Persistence.Server](https://github.com/TSSArt/Xtate.Persistence.Server). Who may call is the decision of the application, which the
library asks by an event. It knows nothing of the engine either: a delayed event is bytes.

## Installation

```shell
dotnet add package Xtate.Repository.Server
```

The library targets .NET 11 and .NET 10.

## Usage

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddNpgsqlDataSource(connectionString);		// package Npgsql.DependencyInjection
builder.Services.AddRepositoryServer(events =>
{
	events.OnBearer = async context =>
	{
		if (await FindHost(context.Bearer, context.CancellationToken) is { } host)
		{
			context.Accept(host.Name, host.Tenant, host.Addresses);
		}
	};
});

var app = builder.Build();
app.MapRepositoryServer();
app.Run();
```

`FindHost` is the application's. Its services are in `context.HttpContext.RequestServices`. To have the endpoints under a prefix, map them in
a group: `app.MapGroup("/repository").MapRepositoryServer()`. Give hosts on other machines `https`, because their tokens are in every request.

## The event

`OnBearer` is required: without a handler the application does not start. It is asked at the start of every request, before the server reads the
body. The handler answers with `Accept(host, tenantId, addresses)`: who calls, whose state machines it runs, and where it takes events.

- **No answer is a refusal:** 401. That is the answer to a wrong token.
- **A handler that throws says that it cannot find out now:** the request ends with 503, which the host may repeat. The exception is logged and not
  sent to the host. No host counts as lost for the next 30 seconds, because it may have been any of them that was not heard. So never throw for a
  wrong token: a stranger could keep the trees of a lost host from the others.
- **The handler has 3 seconds,** then `context.CancellationToken` is cancelled. It has to pass this token on to whom it asks. A host waits about 5
  seconds for an answer.
- **The bearer token and the tenant are optional for a host, and the application decides whether it needs them.** `OnBearer` is asked without them too:
  `Bearer` and `TenantId` are `null` then. An application that accepts everybody has a repository that is open to everybody.
- **A malformed or repeated token or tenant** is refused with 401, and nobody is asked.
- **The tenant a host names, in the header `tenant-id`, is only its claim.** What separates the state machines is the tenant in `Accept`; `null` is
  that of no tenant. A host that names another tenant than the accepted one is refused.
- **The addresses come from the application,** never from what the host says about itself: other hosts send their events there. Without one
  the others learn only that the state machine is not theirs.
- **Who has which state machine is not asked.** That is what the server itself knows: the rules are below.
- **The server remembers no answer.** An application that asks somebody else about a token decides itself how long an answer is good.
- **The token is a secret.** The server writes it to no log record; a handler must not either.
- `MapRepositoryServer` returns the convention builder of the endpoints. An application that authorizes its endpoints adds its own policy
  there, and one that denies by default calls `AllowAnonymous()`: the event is asked in both cases.

## The database

The tables come from `RepositoryDatabase.Migrate`, never from a start of the server:

```csharp
await using var migrator = NpgsqlDataSource.Create(migratorConnectionString);
await app.Services.GetRequiredService<RepositoryDatabase>().Migrate(migrator, runtimeRole: "repository_runtime", CancellationToken.None);
```

- The tables are in the schema that the search path of the connection names. The schema has to exist. Both connections name it and no
  other one (`Search Path=repository`); a migration with several names is refused.
- The migrator owns the tables. The runtime role, with which the server connects, may only read and change their rows. It has to exist.
- It may run again and at several places at once. A script that was changed after it was applied, or one this version does not have, is an
  error, and nothing changes.
- The health check `repository` (tag `ready`) says whether the database answers and has the tables of this version.

## Terms

| Term | Means |
| --- | --- |
| State machine | One session of a state machine; its id is `scxmlSessionId` |
| Tree | A root state machine with all it invoked. It is in one host as a whole; its id is `rootScxmlSessionId` |
| Host | A process that runs state machines, by the name the application accepts |
| Owner | The host that claimed the tree last and did not give it up |
| Claim | A host takes a tree, new or not, or adds a state machine to one it has |
| Lost host | One that was silent for 30 seconds: others may claim its trees |
| Unfinished tree | One that left the memory of its host before its work was done: a host resumes it without an event |
| Tenant | Whose hosts and state machines they are. Nobody sees those of another one |

## Rules

- A tree (a root state machine with all it invoked) is registered at the host that claimed it last.
- Messages about a state machine count only from that host. A request that needs an answer is refused
  with 409 and the addresses of the owner; what a host only tells (ended, suspended, resume failed) is ignored and logged.
- Every request tells that the host is there, but for `GET /host` and `POST /machines/confirm`: a persistence server sends these with the token of the host. After 30 seconds of silence others may claim its trees; until one does, they stay its own.
  When the server, its database or the answer of the application was away, every host has 30 seconds again to be heard.
- A host that starts gets the trees registered at it back at once.
- A tree that leaves its host unfinished within a minute of its claim, twice or more in a row, is offered again after 1, 2, 4 …
  seconds, at most 5 minutes. An event resumes it at any time.
- A host that could not resume an unfinished tree is offered it again after 5 minutes, or when it starts; the other hosts get it at once.
- A tree of which a host found nothing kept is forgotten, unless a lost host may still have it in memory. The repository believes the
  host: **all hosts use the same persistence server.**
- The hosts and the instances of the application need clocks that agree within a few seconds: one instance hears a host,
  another one asks when that was, and `fireOn` is the time of the host.
- **Each host has a name of its own,** the one the application accepts. Two processes with one name are one host here and spoil what the other one has.
- **The addresses of a host are those of its last request.** The other hosts of the tenant learn them when a state machine is in it.

## HTTP interface

With examples, errors and the rules of repeating, for developers of hosts: [docs/http-api.ru.md](docs/http-api.ru.md) (Russian). Change it with
this section.

Bodies are JSON unless said otherwise; an id has 1 to 512 characters. Without a row in "Answer" it is 204, or 409 where noted.

| Request | Body or query | Answer |
| --- | --- | --- |
| `GET /host` | – | 200 `{tenant, name}`: whom the application accepted; `tenant` is `null` without one |
| `POST /host/start` | – | Once, when the process of the host starts: what an earlier one was given is given again |
| `POST /host/work` | what the host has, see below | 200 with what it has to do |
| `POST /machines/claim` | `rootScxmlSessionId`, `scxmlSessionId` (the same for a root), `claimId`: a UUID the host makes, the same when it repeats the claim | 200 `{known}`: whether the tree was known before this claim; 409 |
| `POST /machines/root` | `scxmlSessionId` | 200 `{rootScxmlSessionId}`, `null` when it is not known; 409 |
| `POST /machines/confirm` | `scxmlSessionId` | 204 when the machine is registered at the host; 409 otherwise |
| `POST /machines/ended` | `scxmlSessionId` | Forgets it with its events, a root with its tree |
| `POST /trees/suspended` | `rootScxmlSessionId`, `idle` | |
| `POST /trees/resume-failed` | `rootScxmlSessionId`, `nothingKept` | |
| `POST /events` | `scxmlSessionId`, `events: [{id, sendId, fireOn, data}]`; `id` is a UUID the host makes, `data` base64 | 409 |
| `POST /events/cancel` | `scxmlSessionId`, `sendId` (`null`: all) | |
| `POST /events/complete` | `id` | |

Each request may be repeated when its answer was lost. The host sends what concerns one tree one after another, never at once.

The body of a 409 is `{kind, addresses}`: `anotherHost` (`addresses` of the owner, empty when it is in no host), `anotherTree`
(the session belongs to another tree).

### Work

The host always has one `POST /host/work` open; the answer comes when there is something to do or after `waitMs` (at most 15000).

| Request | Means |
| --- | --- |
| `trees` | The roots it claimed, until `suspended`, `resume-failed` or `ended` of the tree is answered |
| `leavingTrees` | Those it was told it lost, until their old copies left its memory, and those whose `suspended`, `resume-failed` or `ended` is not answered yet; not in `trees` any more |
| `offeredTrees` | The roots it was told to resume and did not claim yet, those it is claiming, and those it failed to claim a moment ago |
| `events` | The due events it was given, until `complete` of the event is answered |
| `maxTrees`, `maxEvents` | How many more it takes now, 0 and up; one answer has at most 100 of each |

| Answer | The host |
| --- | --- |
| `lostTrees` | suspends them without saving |
| `unfinishedTrees` | resumes them |
| `dueEvents: [{id, scxmlSessionId, fireOn, data}]` | has the state machine send them, then `POST /events/complete` |
| `canceledEvents` | does not send them |

The server remembers nothing of what it answered: what the host does not name it does not have, and it is given again. The
request says what the host had when it was sent, so the host ignores a tree of the answer that it claimed or gave up meanwhile.
A delayed event of a suspended tree may be up to a second late.

## Who is responsible for what

| Object | Responsibility |
| --- | --- |
| `RepositoryServerEvents`, `BearerContext` | The question who calls, and what the application may answer |
| `AccessQuestion` | Reads the token and the tenant and asks the application; without a clear answer the request is refused |
| `RepositoryEndpoints` | The HTTP requests: checks what comes in, turns a refusal into 409 |
| `Tree` | The rules of who has a tree and when it is offered |
| `HostSilence` | Which hosts are lost |
| `MachineDirectory` | In which host each state machine is |
| `DelayedEvents` | Takes delayed events over, cancels and completes them |
| `HostWork` | What a host has to do now |
| `RepositoryDatabase` | The tables: creates them and knows whether they are those of this version |

## Limits

They are constants, no settings: the hosts rely on them.

| What | Limit |
| --- | --- |
| The silence after which a host is lost | 30 seconds |
| The answer of the application who calls | 3 seconds |
| A body of `POST /events` and `POST /host/work`; any other one | 64 MiB; 1 MiB. IIS has a limit of its own in `web.config` |
| An id of a session or of a sent event | 512 characters |
| A tenant; a name of a host; an address | 128; 128; 512 characters |

## What it does not do

- It keeps no definitions of state machines and starts none: a host does.
- A root of which nothing is kept and whose lost host never comes back stays registered. Remove its row of `tree` by hand.
- It gives no list of what it knows.

## Building from source

```shell
git clone https://github.com/TSSArt/Xtate.Repository.Server.git
cd Xtate.Repository.Server
dotnet restore
dotnet build Xtate.Repository.Server.sln
dotnet test Xtate.Repository.Server.sln
```

The tests need an installed PostgreSQL (`winget install PostgreSQL.PostgreSQL.19`) and nothing else: no service, database, role or variable.
`TestPostgres` finds its programs in `PATH` or in the usual directories and starts a server for the run, with its data in the temporary
files; the end of the run removes it, and the next run what a killed one left. Each test has a schema `xe_<random>`. Without an
installed PostgreSQL the tests of the database are inconclusive, which is not a pass.

| Path | Description |
| --- | --- |
| `src/Xtate.Repository.Server` | Event, endpoints, rules and tables |
| `test/Xtate.Repository.Server.Test` | MSTest tests over the network |
| `docs` | The HTTP interface with examples |
| `.github/instructions` | Path-specific guidance for coding agents |
| `.github/workflows` | Security analysis and publishing workflows |
| `.agents` | Repository guide for maintainers and coding agents |

## Event ids

The log records of this project use the event ids 36000–36999. An id belongs to one record and is used nowhere else in the solution. Each class takes the next free hundred.

| Ids | Class |
| --- | --- |
| 36000–36099 | `AccessQuestion` |
| 36100–36199 | `MachineDirectory` |
| 36200–36299 | `DelayedEvents` |
| 36300–36399 | `HostWork` |
| 36400–36499 | `RepositoryDatabase` |
| 36500–36599 | `RepositoryEndpoints` |

## Contributing

Contributions are welcome. Read the [repository guide](.agents/AGENTS.md), follow `.editorconfig`, and add focused tests for a changed
behaviour.

Use [GitHub Issues](https://github.com/TSSArt/Xtate.Repository.Server/issues) for bug reports and feature requests.

## License

Xtate.Repository.Server is licensed under the [GNU Affero General Public License v3.0 or later](LICENSE).
