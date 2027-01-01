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

/// <summary>The delayed events of state machines that may not be in memory when the time of an event comes.</summary>
internal sealed partial class DelayedEvents(NpgsqlDataSource dataSource, ILogger<DelayedEvents> logger)
{
	/// <summary>
	///     Takes over events of the state machine. An event that was taken over before is not taken again, so the call
	///     may be repeated.
	/// </summary>
	public async Task<Refusal?> TakeOver(MachineHost host,
										 string scxmlSessionId,
										 IReadOnlyList<DelayedEventBody> events,
										 CancellationToken token)
	{
		await using var connection = await dataSource.OpenConnectionAsync(token);
		await using var transaction = await connection.BeginTransactionAsync(token);

		var tree = await TreeTable.Find(transaction, host.TenantKey, scxmlSessionId, TreeLock.Shared, token);

		if (Refusal.Of(tree, host) is { } refusal)
		{
			LogRefused(logger, host.Name, scxmlSessionId, refusal.Owner);

			return refusal;
		}

		foreach (var delayedEvent in events)
		{
			await transaction.Command(
								 sql: @"insert into delayed_event (tenant_id, id, session_id, send_id, fire_on, data) values (@tenant, @id, @session, @send, @fire, @data) on conflict do nothing",
								 (@"tenant", host.TenantKey), (@"id", delayedEvent.Id), (@"session", scxmlSessionId), (@"send", delayedEvent.SendId), (@"fire", delayedEvent.FireOn.ToUniversalTime()),
								 (@"data", delayedEvent.Data))
							 .Execute(token);
		}

		await transaction.CommitAsync(token);
		LogTakenOver(logger, events.Count, scxmlSessionId, host.Name);

		return null;
	}

	/// <summary>
	///     Drops the events the state machine sent with <paramref name="sendId" />, or all of them, when it is registered
	///     at the host.
	/// </summary>
	public async Task Cancel(MachineHost host,
							 string scxmlSessionId,
							 string? sendId,
							 CancellationToken token)
	{
		await using var connection = await dataSource.OpenConnectionAsync(token);
		await using var transaction = await connection.BeginTransactionAsync(token);

		var tree = await TreeTable.Find(transaction, host.TenantKey, scxmlSessionId, TreeLock.Shared, token);

		if (Refusal.Of(tree, host) is { } refusal)
		{
			LogCancelIgnored(logger, host.Name, scxmlSessionId, refusal.Owner);

			return;
		}

		var count = await transaction.Command(
										 @"delete from delayed_event where tenant_id = @tenant and session_id = @session" + (sendId is null ? string.Empty : @" and send_id = @send"),
										 (@"tenant", host.TenantKey), (@"session", scxmlSessionId), (@"send", sendId ?? string.Empty))
									 .Execute(token);

		await transaction.CommitAsync(token);
		LogCanceled(logger, host.Name, count, scxmlSessionId);
	}

	/// <summary>
	///     The event is with its state machine. One that was given to another host meanwhile is that one's to complete.
	/// </summary>
	public async Task Complete(MachineHost host, Guid id, CancellationToken token)
	{
		await using var connection = await dataSource.OpenConnectionAsync(token);
		await using var transaction = await connection.BeginTransactionAsync(token);

		var count = await transaction.Command(
										 sql: @"delete from delayed_event where tenant_id = @tenant and id = @id and given_to = @host", (@"tenant", host.TenantKey), (@"id", id), (@"host", host.Name))
									 .Execute(token);

		await transaction.CommitAsync(token);

		if (count == 0)
		{
			LogCompleteIgnored(logger, host.Name, id);
		}
	}

	[LoggerMessage(EventId = 36201, Level = LogLevel.Debug, Message = "{Count} delayed events of the state machine {ScxmlSessionId} are taken over from the host {Host}.")]
	private static partial void LogTakenOver(ILogger logger,
											 int count,
											 string scxmlSessionId,
											 string host);

	[LoggerMessage(EventId = 36202, Level = LogLevel.Warning, Message = "The delayed events of the state machine {ScxmlSessionId} are not taken from the host {Host}: the owner is {Owner}.")]
	private static partial void LogRefused(ILogger logger,
										   string host,
										   string scxmlSessionId,
										   string? owner);

	[LoggerMessage(EventId = 36203, Level = LogLevel.Information, Message = "The host {Host} cancels events of the state machine {ScxmlSessionId}, which is ignored: the owner is {Owner}.")]
	private static partial void LogCancelIgnored(ILogger logger,
												 string host,
												 string scxmlSessionId,
												 string? owner);

	[LoggerMessage(EventId = 36204, Level = LogLevel.Debug, Message = "The host {Host} canceled {Count} delayed events of the state machine {ScxmlSessionId}.")]
	private static partial void LogCanceled(ILogger logger,
											string host,
											int count,
											string scxmlSessionId);

	[LoggerMessage(
		EventId = 36205, Level = LogLevel.Information,
		Message = "The host {Host} completes the delayed event {DelayedEventId}, which it does not have: the event was completed or canceled before, or another host sends it too.")]
	private static partial void LogCompleteIgnored(ILogger logger, string host, Guid delayedEventId);
}
