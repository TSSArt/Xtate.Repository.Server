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

using Microsoft.AspNetCore.Http;

namespace Xtate.Repository.Server;

/// <summary>The question whose bearer token a request has.</summary>
public sealed class BearerContext
{
	internal BearerContext(HttpContext httpContext,
						   string? bearer,
						   string? tenantId,
						   CancellationToken token)
	{
		HttpContext = httpContext;
		Bearer = bearer;
		TenantId = tenantId;
		CancellationToken = token;
	}

	/// <summary>The request; its <c>RequestServices</c> are the services of the application.</summary>
	public HttpContext HttpContext { get; }

	/// <summary>
	///     The token, as the host sent it: nothing of it is checked but its characters. <c>null</c>: the host sent none,
	///     and the handler decides whether it needs one. A secret.
	/// </summary>
	public string? Bearer { get; }

	/// <summary>
	///     The tenant the host says it works for. Nobody checked that. <c>null</c>: it names none, and the handler
	///     decides whether it has to.
	/// </summary>
	public string? TenantId { get; }

	/// <summary>
	///     Cancelled after 3 seconds, or when the host gave the request up. The handler passes it on to whom it asks.
	/// </summary>
	public CancellationToken CancellationToken { get; }

	internal MachineHost? Host { get; private set; }

	/// <summary>
	///     The host may call. When it names a tenant, it has to be the one that is accepted: otherwise the request is
	///     refused.
	/// </summary>
	/// <param name="host">
	///     The name of the host, always the same for the same host and no other's: two processes with one name are one
	///     host here and spoil what the other one has. At most 128 characters.
	/// </param>
	/// <param name="tenantId">
	///     The tenant whose state machines the host runs: it sees those of no other one. <c>null</c>: those of no tenant.
	///     At most 128 characters.
	/// </param>
	/// <param name="addresses">
	///     Where the host takes events, never as a request says it. The other hosts of the tenant learn them when a state
	///     machine is in this one. Absolute, without a user, at most 512 characters each.
	/// </param>
	public void Accept(string host, string? tenantId, params IEnumerable<Uri> addresses)
	{
		ArgumentNullException.ThrowIfNull(addresses);

		Host = new MachineHost(
			Identifier.Require(host, Identifier.MaxNameLength, nameof(host)),
			tenantId is null ? null : Identifier.Require(tenantId, Identifier.MaxNameLength, nameof(tenantId)),
			[.. addresses.Select(static address => AddressOf(address, nameof(addresses)))]);
	}

	private static string AddressOf(Uri address, string name) =>
		address is { IsAbsoluteUri: true, UserInfo.Length: 0, AbsoluteUri: { Length: <= Identifier.MaxAddressLength } uri }
			? uri
			: throw new ArgumentException(Res.Format(Resources.Exception_InvalidAddress, Identifier.MaxAddressLength), name);
}
