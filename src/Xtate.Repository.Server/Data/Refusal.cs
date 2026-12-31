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

/// <summary>Why the repository did not do what a host asked.</summary>
/// <param name="Kind">One of <see cref="RefusalKinds" />.</param>
/// <param name="Owner">
///     The name of the host the state machine is registered at; <c>null</c> when it is registered at none.
/// </param>
internal sealed record Refusal(string Kind, string? Owner = null)
{
	/// <summary>
	///     The rule of the repository: only the host the tree is registered at changes it.
	/// </summary>
	/// <returns><c>null</c> when the tree is registered at <paramref name="host" />.</returns>
	public static Refusal? Of(Tree? tree, MachineHost host) => tree is not null && tree.IsIn(host.Name) ? null : new Refusal(RefusalKinds.AnotherHost, tree?.Owner);
}
