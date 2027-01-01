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

/// <summary>A delayed event of <see cref="WorkBody" /> whose time has come.</summary>
/// <param name="Id">The id the host that handed it over made.</param>
/// <param name="ScxmlSessionId">The session of the state machine that sends it.</param>
/// <param name="FireOn">When it was due.</param>
/// <param name="Data">The event as it was handed over.</param>
internal sealed record DueEventBody(
	Guid Id,
	string ScxmlSessionId,
	DateTimeOffset FireOn,
	byte[] Data);
