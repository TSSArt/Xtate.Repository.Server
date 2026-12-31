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

/// <summary>The body of <c>POST /host/work</c>: what the host has now, and how much more it takes.</summary>
/// <param name="Trees">The roots of the trees it claimed and did not give up.</param>
/// <param name="LeavingTrees">
///     Those of them it was told it lost, until their old copies left its memory. They are not in
///     <paramref name="Trees" />.
/// </param>
/// <param name="OfferedTrees">The roots it was told to resume and did not claim yet.</param>
/// <param name="Events">The due events it was given and did not complete.</param>
/// <param name="MaxTrees">How many trees more it resumes now.</param>
/// <param name="MaxEvents">How many due events more it takes now.</param>
/// <param name="WaitMs">
///     How many milliseconds the answer may wait for something to do, 0 to <see cref="MaxWaitMs" />.
/// </param>
internal sealed record WorkRequestBody(
	string[] Trees,
	string[] LeavingTrees,
	string[] OfferedTrees,
	Guid[] Events,
	int MaxTrees,
	int MaxEvents,
	int WaitMs)
{
	/// <summary>Well below the time after which a silent host is lost.</summary>
	public const int MaxWaitMs = 15_000;
}
