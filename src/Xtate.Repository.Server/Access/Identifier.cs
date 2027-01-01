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

/// <summary>What the database takes as an identifier.</summary>
internal static class Identifier
{
	/// <summary>The longest id of a session and the longest id of a sent event.</summary>
	public const int MaxIdLength = 512;

	/// <summary>The longest name of a host and the longest tenant.</summary>
	public const int MaxNameLength = 128;

	/// <summary>The longest address of a host.</summary>
	public const int MaxAddressLength = 512;

	public static bool IsValid(string id, int maxLength) => id.Length > 0 && id.Length <= maxLength && !id.Contains('\0');

	/// <exception cref="ArgumentException">It is no identifier.</exception>
	public static string Require(string id, int maxLength, string name)
	{
		ArgumentNullException.ThrowIfNull(id, name);

		return IsValid(id, maxLength) ? id : throw new ArgumentException(Res.Format(Resources.Exception_InvalidIdentifier, maxLength), name);
	}
}
