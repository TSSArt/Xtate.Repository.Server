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

/// <summary>The body of <c>POST /machines/claim</c>.</summary>
/// <param name="RootScxmlSessionId">The session of the root of the tree.</param>
/// <param name="ScxmlSessionId">The session of the state machine; the same for the root itself.</param>
/// <param name="ClaimId">
///     Tells the claim from any other one; the host makes it, and repeats the claim with the same.
/// </param>
internal sealed record ClaimBody(string RootScxmlSessionId, string ScxmlSessionId, Guid ClaimId);
