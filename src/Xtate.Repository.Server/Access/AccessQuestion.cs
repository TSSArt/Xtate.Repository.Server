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

using System.Buffers;
using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging;

namespace Xtate.Repository.Server;

/// <summary>
///     Asks the application who calls. Without a clear answer the request is refused.
/// </summary>
internal sealed partial class AccessQuestion(
	Func<BearerContext, Task> onBearer,
	HostSilence silence,
	TimeProvider timeProvider,
	ILogger<AccessQuestion> logger)
{
	private const string BearerPrefix = @"Bearer ";

	/// <summary>The header with the tenant the host says it works for.</summary>
	private const string TenantIdHeader = @"tenant-id";

	/// <summary>
	///     How long the application has for its answer. Less than a host waits: otherwise the host gives the request up
	///     first, and that it was there is not known.
	/// </summary>
	private static readonly TimeSpan AnswerTime = TimeSpan.FromSeconds(3);

	// The b64token of RFC 6750, section 2.1.
	private static readonly SearchValues<char> TokenCharacters = SearchValues.Create(@"+-./0123456789=ABCDEFGHIJKLMNOPQRSTUVWXYZ_abcdefghijklmnopqrstuvwxyz~");

	/// <summary>The host whose request <see cref="Identify" /> let pass.</summary>
	public static MachineHost HostOf(HttpContext context) => context.Features.GetRequiredFeature<MachineHost>();

	/// <summary>
	///     Finds out who calls, and only then goes on: a stranger cannot make the server read what it sends.
	/// </summary>
	public async Task Identify(HttpContext context, RequestDelegate next)
	{
		if (!TryReadBearer(context.Request, out var bearer) || !TryReadTenantId(context.Request, out var tenantId))
		{
			LogMalformed(logger, context.Request.Path.Value, context.Connection.RemoteIpAddress);
			Refuse(context);

			return;
		}

		using var limit = new CancellationTokenSource(AnswerTime, timeProvider);
		using var limitOrAborted = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, context.RequestAborted);
		var question = new BearerContext(context, bearer, tenantId, limitOrAborted.Token);

		try
		{
			await onBearer(question);
		}
		catch (Exception ex) when (!context.RequestAborted.IsCancellationRequested)
		{
			// It may have been any host.
			silence.Interrupted();
			LogNoAnswerAboutBearer(logger, ex, context.Connection.RemoteIpAddress);
			context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;

			return;
		}

		if (question.Host is not { } host)
		{
			LogStranger(logger, context.Request.Path.Value, context.Connection.RemoteIpAddress);
			Refuse(context);

			return;
		}

		if (tenantId is not null && tenantId != host.TenantId)
		{
			LogAnotherTenant(logger, host.Name, context.Request.Path.Value);
			Refuse(context);

			return;
		}

		context.Features.Set(host);

		await next(context);
	}

	private static void Refuse(HttpContext context)
	{
		context.Response.StatusCode = StatusCodes.Status401Unauthorized;
		context.Response.Headers.WWWAuthenticate = @"Bearer";
	}

	/// <returns><c>false</c>: what is there is not exactly one bearer token.</returns>
	private static bool TryReadBearer(HttpRequest request, out string? bearer)
	{
		bearer = null;

		if (request.Headers.Authorization is not { Count: > 0 } headers)
		{
			return true;
		}

		if (headers is [{ } header] && header.Length > BearerPrefix.Length && header.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase) &&
			!header.AsSpan(BearerPrefix.Length).ContainsAnyExcept(TokenCharacters))
		{
			bearer = header[BearerPrefix.Length..];

			return true;
		}

		return false;
	}

	/// <returns><c>false</c>: what is there is not exactly one tenant of printable ASCII characters.</returns>
	private static bool TryReadTenantId(HttpRequest request, out string? tenantId)
	{
		tenantId = null;

		if (!request.Headers.TryGetValue(TenantIdHeader, out var headers))
		{
			return true;
		}

		if (headers is [{ } header] && Identifier.IsValid(header, Identifier.MaxNameLength) && !header.AsSpan().ContainsAnyExceptInRange(lowInclusive: '!', highInclusive: '~'))
		{
			tenantId = header;

			return true;
		}

		return false;
	}

	[LoggerMessage(EventId = 36001, Level = LogLevel.Warning, Message = "The request {Path} from {RemoteAddress} is refused: its bearer token or its tenant id is malformed, or it has several.")]
	private static partial void LogMalformed(ILogger logger, string? path, IPAddress? remoteAddress);

	[LoggerMessage(EventId = 36002, Level = LogLevel.Warning, Message = "The request {Path} from {RemoteAddress} is refused: the application does not accept its bearer token and its tenant id.")]
	private static partial void LogStranger(ILogger logger, string? path, IPAddress? remoteAddress);

	[LoggerMessage(EventId = 36003, Level = LogLevel.Warning, Message = "Who sends a request from {RemoteAddress} is not known, the application failed to say it: the request is refused for now.")]
	private static partial void LogNoAnswerAboutBearer(ILogger logger, Exception exception, IPAddress? remoteAddress);

	[LoggerMessage(EventId = 36004, Level = LogLevel.Warning, Message = "The request {Path} of the host {Host} is refused: it names another tenant than the one the application accepts.")]
	private static partial void LogAnotherTenant(ILogger logger, string host, string? path);
}
