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

/// <summary>A host of state machines, as the application named it.</summary>
/// <param name="Name">Its name: it tells the host from the others of its tenant.</param>
/// <param name="TenantId">The tenant whose state machines it runs; <c>null</c>: none.</param>
/// <param name="Addresses">
///     Where it takes events; the other hosts learn them when a state machine is in this one. Empty: they learn none.
/// </param>
internal sealed record MachineHost(string Name, string? TenantId, IReadOnlyList<string> Addresses)
{
	/// <summary>The tenant as the database has it: empty without one.</summary>
	public string TenantKey => TenantId ?? string.Empty;
}
