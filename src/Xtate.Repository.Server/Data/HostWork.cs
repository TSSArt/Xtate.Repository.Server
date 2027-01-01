// Copyright © 2019-2026 Sergii Artemenko
// 
// This file is part of the Xtate project. <https://xtate.net/>
// 
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU Affero General Public License as published
// by the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
// 
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU Affero General Public License for more details.
// 
// You should have received a copy of the GNU Affero General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

using Microsoft.Extensions.Logging;
using Npgsql;

namespace Xtate.Repository.Server;

/// <summary>
///     Finds what a host has to do. The host tells each time what it has, so nothing is lost with an answer that did
///     not arrive: what the host does not name it does not have.
/// </summary>
internal sealed partial class HostWork(
	NpgsqlDataSource dataSource,
	HostSilence silence,
	TimeProvider timeProvider,
	ILogger<HostWork> logger)
{
	/// <summary>The most trees, and the most events, of one answer.</summary>
	private const int MaxCount = 100;

	/// <summary>
	///     How often the tables are read while a host waits: a delayed event of a suspended tree may be late by this.
	/// </summary>
	public static readonly TimeSpan ReadInterval = TimeSpan.FromSeconds(1);

	/// <summary>Waits until there is something to do, at most <see cref="WorkRequestBody.WaitMs" />.</summary>
	public async Task<WorkBody> Wait(MachineHost host, WorkRequestBody request, CancellationToken token)
	{
		var deadline = timeProvider.GetUtcNow() + TimeSpan.FromMilliseconds(request.WaitMs);

		await TakeBack(host, request, token);

		while (true)
		{
			var work = await Find(host, request, token);

			if (!work.IsEmpty)
			{
				LogGiven(logger, host.Name, work.LostTrees.Count, work.UnfinishedTrees.Count, work.DueEvents.Count, work.CanceledEvents.Count);

				return work;
			}

			if (timeProvider.GetUtcNow() + ReadInterval > deadline)
			{
				return work;
			}

			await Task.Delay(ReadInterval, timeProvider, token);
		}
	}

	/// <summary>
	///     What the host was given and does not name is given again. So is an event whose tree is in another host that is
	///     there: this one was given the event while that one was lost, and cannot send it.
	/// </summary>
	private async Task TakeBack(MachineHost host, WorkRequestBody request, CancellationToken token)
	{
		await using var connection = await dataSource.OpenConnectionAsync(token);
		await using var transaction = await connection.BeginTransactionAsync(token);

		await transaction.Command(
							 sql: @"update tree set offered_to = null where tenant_id = @tenant and offered_to = @host and root_id <> all(@offered)",
							 (@"tenant", host.TenantKey), (@"host", host.Name), (@"offered", request.OfferedTrees))
						 .Execute(token);

		await transaction.Command(
							 sql: @"update delayed_event set given_to = null where tenant_id = @tenant and given_to = @host and id <> all(@events)",
							 (@"tenant", host.TenantKey), (@"host", host.Name), (@"events", request.Events))
						 .Execute(token);

		await transaction.Command(
							 sql: @"update delayed_event e set given_to = null from machine m
			  join tree t on t.tenant_id = m.tenant_id and t.root_id = m.root_id
			  join host h on h.tenant_id = t.tenant_id and h.name = t.owner and h.heard_at > @lost
			  where e.tenant_id = @tenant and e.given_to = @host and m.tenant_id = e.tenant_id and m.session_id = e.session_id and t.owner <> @host",
							 (@"tenant", host.TenantKey), (@"host", host.Name), (@"lost", silence.LostBefore))
						 .Execute(token);

		await transaction.CommitAsync(token);
	}

	private async Task<WorkBody> Find(MachineHost host, WorkRequestBody request, CancellationToken token)
	{
		var now = timeProvider.GetUtcNow();
		var lostBefore = silence.LostBefore;

		await using var connection = await dataSource.OpenConnectionAsync(token);
		await using var transaction = await connection.BeginTransactionAsync(token);

		var lostTrees = await transaction.Command(
											 sql:
											 @"select known.id from unnest(@trees) known (id) where not exists (select from tree where tenant_id = @tenant and root_id = known.id and owner = @host)",
											 (@"tenant", host.TenantKey), (@"host", host.Name), (@"trees", request.Trees))
										 .Read(static reader => reader.GetString(0), token);

		var canceledEvents = await transaction.Command(
												  sql:
												  @"select known.id from unnest(@events) known (id) where not exists (select from delayed_event where tenant_id = @tenant and id = known.id and given_to = @host)",
												  (@"tenant", host.TenantKey), (@"host", host.Name), (@"events", request.Events))
											  .Read(static reader => reader.GetGuid(0), token);

		string[] known = [.. request.Trees, .. request.LeavingTrees, .. request.OfferedTrees];
		var maxTrees = Math.Min(request.MaxTrees, MaxCount);
		var unfinishedTrees = await FindOwnTrees(transaction, host, known, maxTrees, token);

		if (unfinishedTrees.Count < maxTrees)
		{
			unfinishedTrees.AddRange(await OfferTrees(transaction, host, known, maxTrees - unfinishedTrees.Count, now, lostBefore, token));
		}

		var dueEvents = await GiveEvents(transaction, host, Math.Min(request.MaxEvents, MaxCount), now, lostBefore, token);

		await transaction.CommitAsync(token);

		return new WorkBody(lostTrees, unfinishedTrees, dueEvents, canceledEvents);
	}

	/// <summary>
	///     The trees registered at the host that it does not have: its process was started again, or left them while the
	///     repository did not hear it.
	/// </summary>
	private static Task<List<string>> FindOwnTrees(NpgsqlTransaction transaction,
												   MachineHost host,
												   string[] known,
												   int count,
												   CancellationToken token) =>
		transaction.Command(
					   sql: @"select root_id from tree where tenant_id = @tenant and owner = @host and root_id <> all(@known) order by claimed_at limit @count",
					   (@"tenant", host.TenantKey), (@"host", host.Name), (@"known", known), (@"count", count))
				   .Read(static reader => reader.GetString(0), token);

	/// <summary>
	///     The unfinished trees that are in no host, and those of lost hosts. Each one is offered to one host at a time,
	///     and not to one that could not resume it a short time ago or still has its old copy.
	/// </summary>
	private static Task<List<string>> OfferTrees(NpgsqlTransaction transaction,
												 MachineHost host,
												 string[] known,
												 int count,
												 DateTimeOffset now,
												 DateTimeOffset lostBefore,
												 CancellationToken token) =>
		transaction.Command(
					   sql: @"with alive as (select name from host where tenant_id = @tenant and heard_at > @lost),
				   free as materialized (select t.root_id from tree t
							where t.tenant_id = @tenant
							  and (t.owner is null and t.unfinished and (t.resume_after is null or t.resume_after <= @now)
								   or t.owner is not null and t.owner <> @host and t.owner not in (select name from alive))
							  and (t.offered_to is null or t.offered_to not in (select name from alive))
							  and t.root_id <> all(@known)
							  and not exists (select from failed_resume f where f.tenant_id = t.tenant_id and f.root_id = t.root_id and f.host = @host and f.failed_at > @failed)
							order by t.claimed_at limit @count for update of t skip locked)
			  update tree t set offered_to = @host from free where t.tenant_id = @tenant and t.root_id = free.root_id returning t.root_id",
					   (@"tenant", host.TenantKey), (@"host", host.Name), (@"lost", lostBefore), (@"now", now), (@"failed", now - Tree.OfferAgainDelay), (@"known", known), (@"count", count))
				   .Read(static reader => reader.GetString(0), token);

	/// <summary>
	///     The events whose time has come, of the trees of this host and of those in no host. One that a lost host has is
	///     given again.
	/// </summary>
	private static Task<List<DueEventBody>> GiveEvents(NpgsqlTransaction transaction,
													   MachineHost host,
													   int count,
													   DateTimeOffset now,
													   DateTimeOffset lostBefore,
													   CancellationToken token) =>
		transaction.Command(
					   sql: @"with alive as (select name from host where tenant_id = @tenant and heard_at > @lost),
				   due as materialized (select e.id from delayed_event e
						   join machine m on m.tenant_id = e.tenant_id and m.session_id = e.session_id
						   join tree t on t.tenant_id = m.tenant_id and t.root_id = m.root_id
						   where e.tenant_id = @tenant and e.fire_on <= @now
							 and (e.given_to is null or e.given_to <> @host and e.given_to not in (select name from alive))
							 and (t.owner = @host
								  or (t.owner is null or t.owner not in (select name from alive))
								  and not exists (select from failed_resume f
												  where f.tenant_id = t.tenant_id and f.root_id = t.root_id and f.host = @host and f.failed_at > @failed))
						   order by e.fire_on limit @count for share of t skip locked for update of e skip locked)
			  update delayed_event e set given_to = @host from due where e.tenant_id = @tenant and e.id = due.id returning e.id, e.session_id, e.fire_on, e.data",
					   (@"tenant", host.TenantKey), (@"host", host.Name), (@"lost", lostBefore), (@"now", now), (@"failed", now - Tree.FailedHostDelay), (@"count", count))
				   .Read(static reader => new DueEventBody(reader.GetGuid(0), reader.GetString(1), reader.GetFieldValue<DateTimeOffset>(2), reader.GetFieldValue<byte[]>(3)), token);

	[LoggerMessage(
		EventId = 36301, Level = LogLevel.Debug,
		Message = "The host {Host} is given work: {LostTrees} trees it lost, {UnfinishedTrees} trees to resume, {DueEvents} due events, {CanceledEvents} canceled events.")]
	private static partial void LogGiven(ILogger logger,
										 string host,
										 int lostTrees,
										 int unfinishedTrees,
										 int dueEvents,
										 int canceledEvents);
}
