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

using System.Text.Json.Serialization;

namespace Xtate.Repository.Server;

/// <summary>The answer of <c>POST /host/work</c>: what the host has to do.</summary>
/// <param name="LostTrees">Trees of the request that are not registered at the host any more: it suspends them.</param>
/// <param name="UnfinishedTrees">Trees it resumes.</param>
/// <param name="DueEvents">Delayed events it sends.</param>
/// <param name="CanceledEvents">Events of the request that are canceled or given to another host.</param>
internal sealed record WorkBody(
	IReadOnlyList<string> LostTrees,
	IReadOnlyList<string> UnfinishedTrees,
	IReadOnlyList<DueEventBody> DueEvents,
	IReadOnlyList<Guid> CanceledEvents)
{
	[JsonIgnore]
	public bool IsEmpty => LostTrees.Count + UnfinishedTrees.Count + DueEvents.Count + CanceledEvents.Count == 0;
}
