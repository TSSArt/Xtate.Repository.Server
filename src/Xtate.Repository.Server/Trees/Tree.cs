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

namespace Xtate.Repository.Server;

/// <summary>
///     A root state machine with all it invoked, and the rules of who has it. A tree is registered at the host that
///     claimed it last, until that host gives it up. A host that is silent for <see cref="HostTimeout" /> is
///     lost: it keeps its trees until another host claims them. Only the host the tree is registered at changes it.
/// </summary>
/// <param name="Root">The session of the root state machine.</param>
/// <param name="AddedBy">The claim that made the tree known.</param>
/// <param name="Owner">The name of the host that has the tree; <c>null</c>: it is suspended.</param>
/// <param name="LostOwner">
///     The lost host the tree was claimed from: it has it again when the claiming one cannot resume
///     it.
/// </param>
/// <param name="Unfinished">
///     The tree left the memory before it finished its work: a host resumes it without an event.
/// </param>
/// <param name="ClaimedAt">When the tree was claimed last.</param>
/// <param name="QuickEnds">How many times in a row the tree left its host unfinished soon after the claim.</param>
/// <param name="ResumeAfter">Until then the tree is not offered; <c>null</c>: it may be offered now.</param>
internal sealed record Tree(
	string Root,
	Guid AddedBy,
	string? Owner = null,
	string? LostOwner = null,
	bool Unfinished = false,
	DateTimeOffset? ClaimedAt = null,
	int QuickEnds = 0,
	DateTimeOffset? ResumeAfter = null)
{
	/// <summary>A host that is silent for so long is lost: any host may claim its trees.</summary>
	public static readonly TimeSpan HostTimeout = TimeSpan.FromSeconds(30);

	/// <summary>
	///     A host that could not resume a tree gets its due events again only after this time: another host may do
	///     better.
	/// </summary>
	public static readonly TimeSpan FailedHostDelay = TimeSpan.FromMinutes(1);

	/// <summary>
	///     A host that could not resume an unfinished tree is offered it again only after this time: until then the tree
	///     is left to the other hosts, and later whatever failed may work again.
	/// </summary>
	public static readonly TimeSpan OfferAgainDelay = TimeSpan.FromMinutes(5);

	/// <summary>
	///     A tree that worked in its host for so long left it for another reason than the one that made it leave before.
	/// </summary>
	private static readonly TimeSpan SteadyTime = TimeSpan.FromMinutes(1);

	private static readonly TimeSpan MaxResumeDelay = TimeSpan.FromMinutes(5);

	/// <summary>
	///     Whether the tree was known before the claim. The claim that added it gets the same answer when it is repeated:
	///     it did not hear the first one.
	/// </summary>
	public bool IsKnownBefore(Guid claimId) => AddedBy != claimId;

	/// <summary>Whether the tree is registered at <paramref name="host" />.</summary>
	public bool IsIn(string host) => Owner == host;

	/// <summary>
	///     Whether <paramref name="host" /> may claim the tree.
	/// </summary>
	/// <param name="host">The name of the host that asks.</param>
	/// <param name="ownerHeardAt">When the <see cref="Owner" /> was heard last; <c>null</c>: never.</param>
	/// <param name="lostBefore">A host that was not heard after this time is lost: <see cref="HostSilence" />.</param>
	public bool IsFreeFor(string host, DateTimeOffset? ownerHeardAt, DateTimeOffset lostBefore) =>
		Owner is null || IsIn(host) || ownerHeardAt is not { } heardAt || heardAt <= lostBefore;

	/// <summary>
	///     The tree is in <paramref name="host" /> from now on. A claim that is repeated, as when its answer was lost,
	///     does not forget from whom the tree was taken.
	/// </summary>
	public Tree ClaimedBy(string host, DateTimeOffset now) => this with { Owner = host, LostOwner = IsIn(host) ? LostOwner : Owner, ClaimedAt = now };

	/// <summary>
	///     The tree left the memory of its host. One that leaves unfinished again and again soon after its claim, as when
	///     its state cannot be written, is resumed after a growing delay.
	/// </summary>
	public Tree Suspended(bool idle, DateTimeOffset now)
	{
		var quickEnds = !idle && now - ClaimedAt < SteadyTime ? QuickEnds + 1 : 0;

		// The first time counts for nothing: a host that stops leaves the trees it has just resumed.
		TimeSpan? delay = quickEnds > 1 ? TimeSpan.FromSeconds(Math.Min(Math.Pow(x: 2, quickEnds - 2), MaxResumeDelay.TotalSeconds)) : null;

		return this with { Owner = null, LostOwner = null, Unfinished = !idle, QuickEnds = quickEnds, ResumeAfter = now + delay };
	}

	/// <summary>The host that has the tree could not resume it: it is where it was before the claim.</summary>
	public Tree ResumeFailed() => this with { Owner = LostOwner, LostOwner = null };
}
