// Copyright © 2019-2027 Sergii Artemenko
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
///     Knows in which host each state machine is. What a host tells about a tree that is not registered at it is
///     ignored: another host has it.
/// </summary>
internal sealed partial class MachineDirectory(
	NpgsqlDataSource dataSource,
	HostSilence silence,
	TimeProvider timeProvider,
	ILogger<MachineDirectory> logger)
{
	/// <summary>The host is there: what is registered at it stays its own. Its addresses are those of now.</summary>
	public async Task Hear(MachineHost host, CancellationToken token)
	{
		try
		{
			await using var connection = await dataSource.OpenConnectionAsync(token);
			await using var transaction = await connection.BeginTransactionAsync(token);

			await TreeTable.Hear(transaction, host, timeProvider.GetUtcNow(), token);
			await transaction.CommitAsync(token);
		}
		catch (NpgsqlException)
		{
			silence.Interrupted();
			LogNotHeard(logger, host.Name, Tree.HostTimeout.TotalSeconds);

			throw;
		}
	}

	/// <summary>
	///     The process of the host started: what was given to an earlier one is given again, also what the earlier one
	///     could not resume.
	/// </summary>
	public async Task Start(MachineHost host, CancellationToken token)
	{
		await using var connection = await dataSource.OpenConnectionAsync(token);
		await using var transaction = await connection.BeginTransactionAsync(token);

		await transaction.Command(sql: @"update tree set offered_to = null where tenant_id = @tenant and offered_to = @host", (@"tenant", host.TenantKey), (@"host", host.Name)).Execute(token);
		await transaction.Command(sql: @"update delayed_event set given_to = null where tenant_id = @tenant and given_to = @host", (@"tenant", host.TenantKey), (@"host", host.Name)).Execute(token);
		await transaction.Command(sql: @"delete from failed_resume where tenant_id = @tenant and host = @host", (@"tenant", host.TenantKey), (@"host", host.Name)).Execute(token);

		await transaction.CommitAsync(token);
		LogStarted(logger, host.Name, host.TenantId, string.Join(separator: @" ", host.Addresses));
	}

	/// <summary>
	///     Registers the state machine at the host. For the root this claims the tree, also of a lost host.
	/// </summary>
	/// <returns>Whether the tree was known before the claim, when it is not refused.</returns>
	public async Task<(Refusal? Refusal, bool IsKnown)> Claim(MachineHost host,
															  string rootScxmlSessionId,
															  string scxmlSessionId,
															  Guid claimId,
															  CancellationToken token)
	{
		var now = timeProvider.GetUtcNow();

		await using var connection = await dataSource.OpenConnectionAsync(token);
		await using var transaction = await connection.BeginTransactionAsync(token);

		var tree = await TreeTable.Find(transaction, host.TenantKey, rootScxmlSessionId, TreeLock.Exclusive, token);

		if (tree is null && rootScxmlSessionId == scxmlSessionId)
		{
			await TreeTable.Add(transaction, host.TenantKey, new Tree(rootScxmlSessionId, claimId), token);
			tree = await TreeTable.Find(transaction, host.TenantKey, rootScxmlSessionId, TreeLock.Exclusive, token);
		}

		if (tree is not null && tree.Root != rootScxmlSessionId)
		{
			return (Refuse(host, scxmlSessionId, new Refusal(RefusalKinds.AnotherTree)), false);
		}

		if (rootScxmlSessionId != scxmlSessionId)
		{
			return Refusal.Of(tree, host) is { } refusal
				? (Refuse(host, scxmlSessionId, refusal), false)
				: (await AddMachine(transaction, host, tree!, scxmlSessionId, token), true);
		}

		// Another host may have added the root just now and given it up again.
		if (tree is null || !await TreeTable.IsFreeFor(transaction, host, tree, silence.LostBefore, token))
		{
			return (Refuse(host, scxmlSessionId, new Refusal(RefusalKinds.AnotherHost, tree?.Owner)), false);
		}

		var claimed = tree.ClaimedBy(host.Name, now);

		await TreeTable.Update(transaction, host.TenantKey, claimed, token);
		await TreeTable.TakeBackEvents(transaction, host.TenantKey, claimed, host.Name, token);
		await transaction.CommitAsync(token);

		if (claimed.LostOwner is { } lostOwner)
		{
			LogClaimedFromLostHost(logger, host.Name, rootScxmlSessionId, lostOwner);
		}
		else
		{
			LogClaimed(logger, host.Name, rootScxmlSessionId);
		}

		return (null, claimed.IsKnownBefore(claimId));
	}

	/// <summary>
	///     The root of the tree of the state machine, when the host may have the tree; <c>null</c>: it is not known.
	/// </summary>
	public async Task<(Refusal? Refusal, string? RootScxmlSessionId)> FindRoot(MachineHost host, string scxmlSessionId, CancellationToken token)
	{
		await using var connection = await dataSource.OpenConnectionAsync(token);
		await using var transaction = await connection.BeginTransactionAsync(token);

		if (await TreeTable.Find(transaction, host.TenantKey, scxmlSessionId, TreeLock.None, token) is not { } tree)
		{
			return default;
		}

		return await TreeTable.IsFreeFor(transaction, host, tree, silence.LostBefore, token)
			? (null, tree.Root)
			: (Refuse(host, scxmlSessionId, new Refusal(RefusalKinds.AnotherHost, tree.Owner)), null);
	}

	/// <summary>
	///     Whether the state machine is registered at the host. One that is suspended, or not known, is not.
	/// </summary>
	/// <returns><c>null</c>: it is.</returns>
	public async Task<Refusal?> Confirm(MachineHost host, string scxmlSessionId, CancellationToken token)
	{
		await using var connection = await dataSource.OpenConnectionAsync(token);
		await using var transaction = await connection.BeginTransactionAsync(token);

		var tree = await TreeTable.Find(transaction, host.TenantKey, scxmlSessionId, TreeLock.None, token);

		return Refusal.Of(tree, host) is { } refusal ? Refuse(host, scxmlSessionId, refusal) : null;
	}

	/// <summary>Where the host with this name takes events; <c>null</c> is none and has no address.</summary>
	/// <param name="host">The host that asks: it learns nothing of another tenant.</param>
	/// <param name="name">The name.</param>
	/// <param name="token">Cancels the question.</param>
	public async Task<IReadOnlyList<string>> AddressesOf(MachineHost host, string? name, CancellationToken token)
	{
		if (name is null)
		{
			return [];
		}

		await using var connection = await dataSource.OpenConnectionAsync(token);
		await using var transaction = await connection.BeginTransactionAsync(token);

		return await TreeTable.ReadAddresses(transaction, host.TenantKey, name, token);
	}

	/// <summary>
	///     The state machine ended: it is forgotten with its delayed events, a root with its whole tree.
	/// </summary>
	public Task MachineEnded(MachineHost host, string scxmlSessionId, CancellationToken token) =>
		Change(
			host, scxmlSessionId, async (transaction, tree) =>
								  {
									  var sql = tree.Root == scxmlSessionId
										  ? @"delete from tree where tenant_id = @tenant and root_id = @session"
										  : @"delete from machine where tenant_id = @tenant and session_id = @session";

									  await transaction.Command(sql, (@"tenant", host.TenantKey), (@"session", scxmlSessionId)).Execute(token);

									  return () => LogEnded(logger, host.Name, scxmlSessionId, tree.Root);
								  }, token);

	/// <summary>The tree left the memory of the host.</summary>
	/// <param name="host">The host.</param>
	/// <param name="rootScxmlSessionId">The session of the root.</param>
	/// <param name="idle">It has nothing to do. Otherwise, a host resumes it without an event.</param>
	/// <param name="token">Cancels the change.</param>
	public Task TreeSuspended(MachineHost host,
							  string rootScxmlSessionId,
							  bool idle,
							  CancellationToken token) =>
		Change(
			host, rootScxmlSessionId, async (transaction, tree) =>
									  {
										  var suspended = tree.Suspended(idle, timeProvider.GetUtcNow());

										  await TreeTable.Update(transaction, host.TenantKey, suspended, token);
										  await TreeTable.TakeBackEvents(transaction, host.TenantKey, suspended, host.Name, token);
										  await transaction.Command(sql: @"delete from failed_resume where tenant_id = @tenant and root_id = @root", (@"tenant", host.TenantKey), (@"root", tree.Root))
														   .Execute(token);

										  return suspended.ResumeAfter is { } resumeAfter
											  ? () => LogResumeDelayed(logger, tree.Root, host.Name, suspended.QuickEnds, resumeAfter)
											  : () => LogSuspended(logger, host.Name, tree.Root, idle);
									  }, token);

	/// <summary>
	///     The host claimed the tree and could not resume it. Another host may try. A tree of which nothing is kept, as
	///     the host says, cannot be resumed by any host: it is forgotten, unless a lost host may still have it in memory.
	/// </summary>
	public Task ResumeFailed(MachineHost host,
							 string rootScxmlSessionId,
							 bool nothingKept,
							 CancellationToken token) =>
		Change(
			host, rootScxmlSessionId, async (transaction, tree) =>
									  {
										  if (nothingKept && tree.LostOwner is null)
										  {
											  await transaction.Command(sql: @"delete from tree where tenant_id = @tenant and root_id = @root", (@"tenant", host.TenantKey), (@"root", tree.Root))
															   .Execute(token);

											  return () => LogForgotten(logger, tree.Root, host.Name);
										  }

										  var failed = tree.ResumeFailed();

										  await TreeTable.Update(transaction, host.TenantKey, failed, token);
										  await TreeTable.TakeBackEvents(transaction, host.TenantKey, failed, keptBy: null, token);
										  await transaction.Command(
															   sql: @"insert into failed_resume (tenant_id, root_id, host, failed_at) values (@tenant, @root, @host, @now)
										   on conflict (tenant_id, root_id, host) do update set failed_at = excluded.failed_at",
															   (@"tenant", host.TenantKey), (@"root", tree.Root), (@"host", host.Name), (@"now", timeProvider.GetUtcNow()))
														   .Execute(token);

										  return () => LogResumeFailed(logger, tree.Root, host.Name, nothingKept);
									  }, token);

	/// <summary>Changes the tree when it is registered at the host.</summary>
	/// <param name="host">The host that tells what happened.</param>
	/// <param name="scxmlSessionId">A state machine of the tree.</param>
	/// <param name="change">Changes the locked tree and returns what writes the log record after the commit.</param>
	/// <param name="token">Cancels the change.</param>
	private async Task Change(MachineHost host,
							  string scxmlSessionId,
							  Func<NpgsqlTransaction, Tree, Task<Action>> change,
							  CancellationToken token)
	{
		await using var connection = await dataSource.OpenConnectionAsync(token);
		await using var transaction = await connection.BeginTransactionAsync(token);

		var tree = await TreeTable.Find(transaction, host.TenantKey, scxmlSessionId, TreeLock.Exclusive, token);

		if (Refusal.Of(tree, host) is { } refusal)
		{
			LogIgnored(logger, host.Name, scxmlSessionId, refusal.Owner);

			return;
		}

		var log = await change(transaction, tree!);

		await transaction.CommitAsync(token);
		log();
	}

	private async Task<Refusal?> AddMachine(NpgsqlTransaction transaction,
											MachineHost host,
											Tree tree,
											string scxmlSessionId,
											CancellationToken token)
	{
		await transaction.Command(
							 sql: @"insert into machine (tenant_id, session_id, root_id) values (@tenant, @session, @root) on conflict do nothing",
							 (@"tenant", host.TenantKey), (@"session", scxmlSessionId), (@"root", tree.Root))
						 .Execute(token);

		var root = await transaction.Command(sql: @"select root_id from machine where tenant_id = @tenant and session_id = @session", (@"tenant", host.TenantKey), (@"session", scxmlSessionId))
									.Scalar(token);

		if (!tree.Root.Equals(root))
		{
			return Refuse(host, scxmlSessionId, new Refusal(RefusalKinds.AnotherTree));
		}

		await transaction.CommitAsync(token);

		return null;
	}

	private Refusal Refuse(MachineHost host, string scxmlSessionId, Refusal refusal)
	{
		LogRefused(logger, host.Name, scxmlSessionId, refusal.Kind, refusal.Owner);

		return refusal;
	}

	[LoggerMessage(EventId = 36101, Level = LogLevel.Information, Message = "The host {Host} of the tenant {Tenant} started; it takes events at {Addresses}.")]
	private static partial void LogStarted(ILogger logger,
										   string host,
										   string? tenant,
										   string addresses);

	[LoggerMessage(EventId = 36102, Level = LogLevel.Debug, Message = "The host {Host} claimed the tree {RootScxmlSessionId}.")]
	private static partial void LogClaimed(ILogger logger, string host, string rootScxmlSessionId);

	[LoggerMessage(EventId = 36103, Level = LogLevel.Warning, Message = "The host {Host} claimed the tree {RootScxmlSessionId} of the lost host {LostHost}.")]
	private static partial void LogClaimedFromLostHost(ILogger logger,
													   string host,
													   string rootScxmlSessionId,
													   string lostHost);

	[LoggerMessage(EventId = 36104, Level = LogLevel.Information, Message = "The host {Host} may not have the state machine {ScxmlSessionId}: {Refusal}, the owner is {Owner}.")]
	private static partial void LogRefused(ILogger logger,
										   string host,
										   string scxmlSessionId,
										   string refusal,
										   string? owner);

	[LoggerMessage(EventId = 36105, Level = LogLevel.Information, Message = "What the host {Host} tells about the state machine {ScxmlSessionId} is ignored: the owner is {Owner}.")]
	private static partial void LogIgnored(ILogger logger,
										   string host,
										   string scxmlSessionId,
										   string? owner);

	[LoggerMessage(EventId = 36106, Level = LogLevel.Debug, Message = "The state machine {ScxmlSessionId} of the tree {RootScxmlSessionId} ended in the host {Host}.")]
	private static partial void LogEnded(ILogger logger,
										 string host,
										 string scxmlSessionId,
										 string rootScxmlSessionId);

	[LoggerMessage(EventId = 36107, Level = LogLevel.Debug, Message = "The host {Host} suspended the tree {RootScxmlSessionId}; idle: {Idle}.")]
	private static partial void LogSuspended(ILogger logger,
											 string host,
											 string rootScxmlSessionId,
											 bool idle);

	[LoggerMessage(
		EventId = 36108, Level = LogLevel.Warning,
		Message = "The tree {RootScxmlSessionId} left the host {Host} unfinished soon after its claim, {QuickEnds} times in a row: it is not offered before {ResumeAfter:O}.")]
	private static partial void LogResumeDelayed(ILogger logger,
												 string rootScxmlSessionId,
												 string host,
												 int quickEnds,
												 DateTimeOffset resumeAfter);

	[LoggerMessage(EventId = 36109, Level = LogLevel.Warning, Message = "The tree {RootScxmlSessionId} is forgotten: the host {Host} could not resume it, and nothing of it is kept.")]
	private static partial void LogForgotten(ILogger logger, string rootScxmlSessionId, string host);

	[LoggerMessage(EventId = 36110, Level = LogLevel.Warning, Message = "The tree {RootScxmlSessionId} could not be resumed by the host {Host}; the host found nothing kept: {NothingKept}.")]
	private static partial void LogResumeFailed(ILogger logger,
												string rootScxmlSessionId,
												string host,
												bool nothingKept);

	[LoggerMessage(EventId = 36111, Level = LogLevel.Warning, Message = "The database does not take that the host {Host} was heard: no host counts as lost for {Seconds} seconds.")]
	private static partial void LogNotHeard(ILogger logger, string host, double seconds);
}
