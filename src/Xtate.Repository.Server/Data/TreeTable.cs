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

using Npgsql;

namespace Xtate.Repository.Server;

/// <summary>
///     The tables <c>host</c> and <c>tree</c>. Every transaction locks the tree first and what belongs to it
///     afterwards, so two of them never block each other for good.
/// </summary>
internal static class TreeTable
{
	/// <summary>
	///     The host was heard. Written at most once a second, unless its addresses are others now: the update comes first
	///     and alone, because an insert that finds the row locks and flushes it even when it changes nothing.
	/// </summary>
	public static async Task Hear(NpgsqlTransaction transaction,
								  MachineHost host,
								  DateTimeOffset now,
								  CancellationToken token)
	{
		(string, object?)[] parameters = [(@"tenant", host.TenantKey), (@"host", host.Name), (@"addresses", host.Addresses.ToArray()), (@"now", now)];

		var count = await transaction.Command(
										 sql: @"update host set heard_at = @now, addresses = @addresses
			  where tenant_id = @tenant and name = @host and (heard_at < @now - interval '1 second' or addresses <> @addresses)", parameters)
									 .Execute(token);

		if (count == 0)
		{
			await transaction.Command(sql: @"insert into host (tenant_id, name, addresses, heard_at) values (@tenant, @host, @addresses, @now) on conflict do nothing", parameters).Execute(token);
		}
	}

	/// <summary>The tree of the state machine; <c>null</c> when none is known.</summary>
	public static async Task<Tree?> Find(NpgsqlTransaction transaction,
										 string tenant,
										 string scxmlSessionId,
										 TreeLock treeLock,
										 CancellationToken token)
	{
		var lockClause = treeLock switch
						 {
							 TreeLock.None      => string.Empty,
							 TreeLock.Shared    => @" for share",
							 TreeLock.Exclusive => @" for update",
							 _                  => throw new ArgumentOutOfRangeException(nameof(treeLock), treeLock, message: null)
						 };

		var trees = await transaction.Command(
										 @"select root_id, added_by, owner, lost_owner, unfinished, claimed_at, quick_ends, resume_after from tree
			  where tenant_id = @tenant and root_id = (select root_id from machine where tenant_id = @tenant and session_id = @session)" + lockClause,
										 (@"tenant", tenant), (@"session", scxmlSessionId))
									 .Read(
										 static reader => new Tree(
											 reader.GetString(0), reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3),
											 reader.GetBoolean(4), reader.GetFieldValue<DateTimeOffset?>(5), reader.GetInt32(6), reader.GetFieldValue<DateTimeOffset?>(7)), token);

		return trees.SingleOrDefault();
	}

	/// <summary>
	///     Whether <paramref name="host" /> may have the tree. Asked after the tree is locked: only then its owner is
	///     the last one.
	/// </summary>
	public static async Task<bool> IsFreeFor(NpgsqlTransaction transaction,
											 MachineHost host,
											 Tree tree,
											 DateTimeOffset lostBefore,
											 CancellationToken token)
	{
		var heardAt = await transaction.Command(sql: @"select heard_at from host where tenant_id = @tenant and name = @owner", (@"tenant", host.TenantKey), (@"owner", tree.Owner))
									   .Read(static reader => reader.GetFieldValue<DateTimeOffset>(0), token);

		return tree.IsFreeFor(host.Name, heardAt.Count > 0 ? heardAt[0] : null, lostBefore);
	}

	/// <summary>The addresses of the host as it was heard last; none for one that was never heard.</summary>
	public static async Task<IReadOnlyList<string>> ReadAddresses(NpgsqlTransaction transaction,
																  string tenant,
																  string host,
																  CancellationToken token)
	{
		var addresses = await transaction.Command(sql: @"select addresses from host where tenant_id = @tenant and name = @host", (@"tenant", tenant), (@"host", host))
										 .Read(static reader => reader.GetFieldValue<string[]>(0), token);

		return addresses.SingleOrDefault() ?? [];
	}

	/// <summary>Adds a tree of its root alone, unless the root, or a tree of it, is known.</summary>
	public static async Task Add(NpgsqlTransaction transaction,
								 string tenant,
								 Tree tree,
								 CancellationToken token)
	{
		await transaction.Command(
							 sql: @"insert into tree (tenant_id, root_id, added_by, unfinished, quick_ends) values (@tenant, @root, @added, false, 0) on conflict do nothing", (@"tenant", tenant),
							 (@"root", tree.Root), (@"added", tree.AddedBy))
						 .Execute(token);

		await transaction.Command(sql: @"insert into machine (tenant_id, session_id, root_id) values (@tenant, @root, @root) on conflict do nothing", (@"tenant", tenant), (@"root", tree.Root))
						 .Execute(token);
	}

	/// <summary>Writes who has the tree. Whoever was told to resume it was told so before the change.</summary>
	public static Task Update(NpgsqlTransaction transaction,
							  string tenant,
							  Tree tree,
							  CancellationToken token) =>
		transaction.Command(
					   sql: @"update tree set owner = @owner, lost_owner = @lost, unfinished = @unfinished, claimed_at = @claimed, quick_ends = @ends, resume_after = @after, offered_to = null
			  where tenant_id = @tenant and root_id = @root",
					   (@"tenant", tenant), (@"root", tree.Root), (@"owner", tree.Owner), (@"lost", tree.LostOwner), (@"unfinished", tree.Unfinished), (@"claimed", tree.ClaimedAt),
					   (@"ends", tree.QuickEnds), (@"after", tree.ResumeAfter))
				   .Execute(token);

	/// <summary>
	///     The delayed events of the tree that <paramref name="keptBy" /> does not have are given again; without a host
	///     all of them are.
	/// </summary>
	public static Task TakeBackEvents(NpgsqlTransaction transaction,
									  string tenant,
									  Tree tree,
									  string? keptBy,
									  CancellationToken token) =>
		transaction.Command(
					   sql: @"update delayed_event e set given_to = null from machine m
			  where e.tenant_id = @tenant and e.given_to is not null and e.given_to is distinct from @kept
				and m.tenant_id = e.tenant_id and m.session_id = e.session_id and m.root_id = @root",
					   (@"tenant", tenant), (@"root", tree.Root), (@"kept", (object?)keptBy ?? string.Empty))
				   .Execute(token);
}
