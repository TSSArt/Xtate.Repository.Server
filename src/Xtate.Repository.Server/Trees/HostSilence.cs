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
///     Tells which hosts are lost. The silence of a host counts only while the repository could hear it: after the
///     repository started, or its database or the application that knows the hosts did not answer, each host has the
///     whole <see cref="Tree.HostTimeout" /> to be heard again. Otherwise the first host that is back would take the
///     running trees of all the others.
/// </summary>
internal sealed class HostSilence(TimeProvider timeProvider)
{
	private long _listeningSince = timeProvider.GetUtcNow().UtcTicks;

	/// <summary>A host that was not heard after this time is lost.</summary>
	public DateTimeOffset LostBefore
	{
		get
		{
			var lostBefore = timeProvider.GetUtcNow() - Tree.HostTimeout;

			return lostBefore.UtcTicks < Volatile.Read(ref _listeningSince) ? DateTimeOffset.UnixEpoch : lostBefore;
		}
	}

	/// <summary>The repository could not hear a host.</summary>
	public void Interrupted() => Volatile.Write(ref _listeningSince, timeProvider.GetUtcNow().UtcTicks);
}
