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

namespace Xtate.Repository.Server;

/// <summary>A delayed event of <see cref="TakeOverBody" />.</summary>
/// <param name="Id">The id the host made for the event: an event that is sent twice is taken once.</param>
/// <param name="SendId">The id by which the state machine cancels it, if any.</param>
/// <param name="FireOn">When it is due.</param>
/// <param name="Data">The event, in a form only the hosts read.</param>
internal sealed record DelayedEventBody(
	Guid Id,
	string? SendId,
	DateTimeOffset FireOn,
	byte[] Data);
