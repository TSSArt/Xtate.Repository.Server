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

/// <summary>The question about access that the server leaves to the application. The handler is required.</summary>
public sealed class RepositoryServerEvents
{
	/// <summary>
	///     Who calls: the handler checks the bearer token and the tenant, or that one is missing, and calls
	///     <see cref="BearerContext.Accept" />. Asked at the start of every request, before anything of its body is read;
	///     the server remembers no answer. Without an answer the request ends with 401.
	/// </summary>
	/// <remarks>
	///     An exception means that it cannot be found out now: the request ends with 503, and no host counts as lost for
	///     a while. So a token that is wrong is no reason for one.
	/// </remarks>
	public Func<BearerContext, Task>? OnBearer { get; set; }
}
