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

using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Xtate.Repository.Server;

/// <summary>
///     The HTTP interface of the repository for the hosts: checks a request, passes it on for the host that sent it,
///     and turns a refusal into 409. Every request of a host tells that it is there. The contract is in the README.
/// </summary>
internal sealed partial class RepositoryEndpoints(
	MachineDirectory directory,
	DelayedEvents events,
	HostWork work,
	IHostApplicationLifetime lifetime,
	ILogger<RepositoryEndpoints> logger)
{
	/// <summary>The largest body of a request with the delayed events of a state machine or with all a host has.</summary>
	private const long MaxContentSize = 64 * 1024 * 1024;

	/// <summary>The largest body of any other request.</summary>
	private const long MaxSmallContentSize = 1024 * 1024;

	/// <summary>
	///     The form of the bodies. It belongs to the contract: what the application sets for its own endpoints does not
	///     count.
	/// </summary>
	private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

	/// <summary>Maps the endpoints as one group. Who calls has to be found out before a request comes to them.</summary>
	public IEndpointConventionBuilder Map(IEndpointRouteBuilder routes)
	{
		var group = routes.MapGroup(string.Empty).WithMetadata(new ContentSize(MaxSmallContentSize));

		group.MapGet(pattern: @"/host", TellHost);
		group.MapPost(pattern: @"/host/start", Start);
		Post<WorkRequestBody>(group, path: @"/host/work", Work).WithMetadata(new ContentSize(MaxContentSize));
		Post<ClaimBody>(group, path: @"/machines/claim", Claim);
		Post<SessionBody>(group, path: @"/machines/root", FindRoot);
		Post<SessionBody>(group, path: @"/machines/confirm", Confirm);
		Post<SessionBody>(group, path: @"/machines/ended", MachineEnded);
		Post<SuspendedBody>(group, path: @"/trees/suspended", TreeSuspended);
		Post<ResumeFailedBody>(group, path: @"/trees/resume-failed", ResumeFailed);
		Post<TakeOverBody>(group, path: @"/events", TakeOver).WithMetadata(new ContentSize(MaxContentSize));
		Post<CancelBody>(group, path: @"/events/cancel", CancelEvents);
		Post<CompleteBody>(group, path: @"/events/complete", CompleteEvent);

		return group;
	}

	private IEndpointConventionBuilder Post<TBody>(RouteGroupBuilder group, string path, Func<MachineHost, TBody, CancellationToken, Task<IResult>> handle) =>
		group.MapPost(path, context => Handle(context, handle));

	/// <summary>
	///     A request that cannot be read, or that asks for nonsense, is the mistake of the host: 400, 413 or 415.
	/// </summary>
	private async Task Handle<TBody>(HttpContext context, Func<MachineHost, TBody, CancellationToken, Task<IResult>> handle)
	{
		var host = AccessQuestion.HostOf(context);
		IResult result;

		try
		{
			result = await handle(host, await Read<TBody>(context), context.RequestAborted);
		}
		catch (BadHttpRequestException ex)
		{
			LogNotAccepted(logger, host.Name, context.Request.Path.Value, ex.StatusCode, ex.Message);
			result = Results.StatusCode(ex.StatusCode);
		}

		await result.ExecuteAsync(context);
	}

	private static async Task<TBody> Read<TBody>(HttpContext context)
	{
		if (!context.Request.HasJsonContentType())
		{
			throw new BadHttpRequestException(Resources.ErrorMessage_ContentIsNotJson, StatusCodes.Status415UnsupportedMediaType);
		}

		try
		{
			return await context.Request.ReadFromJsonAsync<TBody>(Json, context.RequestAborted) ?? throw new BadHttpRequestException(Resources.ErrorMessage_BodyIsNotReadable);
		}
		catch (JsonException ex)
		{
			throw new BadHttpRequestException(Resources.ErrorMessage_BodyIsNotReadable, ex);
		}
	}

	/// <summary>Asked by a service the host sent its token to: it is no sign of life of the host.</summary>
	private static IResult TellHost(HttpContext context)
	{
		var host = AccessQuestion.HostOf(context);

		return Ok(new HostBody(host.TenantId, host.Name));
	}

	private async Task<IResult> Start(HttpContext context, CancellationToken token)
	{
		var host = AccessQuestion.HostOf(context);

		await directory.Hear(host, token);
		await directory.Start(host, token);

		return Results.NoContent();
	}

	private async Task<IResult> Work(MachineHost host, WorkRequestBody body, CancellationToken token)
	{
		RequireIds(body.Trees, nameof(body.Trees));
		RequireIds(body.LeavingTrees, nameof(body.LeavingTrees));
		RequireIds(body.OfferedTrees, nameof(body.OfferedTrees));
		Require(body.Events is not null, nameof(body.Events));
		Require(body.MaxTrees >= 0, nameof(body.MaxTrees));
		Require(body.MaxEvents >= 0, nameof(body.MaxEvents));
		Require(body.WaitMs is >= 0 and <= WorkRequestBody.MaxWaitMs, nameof(body.WaitMs));

		await directory.Hear(host, token);

		// A service that stops does not wait for the hosts that wait for work.
		using var stopping = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.ApplicationStopping);

		try
		{
			return Ok(await work.Wait(host, body, stopping.Token));
		}
		catch (OperationCanceledException) when (!token.IsCancellationRequested)
		{
			return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
		}
	}

	private async Task<IResult> Claim(MachineHost host, ClaimBody body, CancellationToken token)
	{
		RequireId(body.RootScxmlSessionId, nameof(body.RootScxmlSessionId));
		RequireId(body.ScxmlSessionId, nameof(body.ScxmlSessionId));
		Require(body.ClaimId != Guid.Empty, nameof(body.ClaimId));

		await directory.Hear(host, token);
		var (refusal, isKnown) = await directory.Claim(host, body.RootScxmlSessionId, body.ScxmlSessionId, body.ClaimId, token);

		return refusal is null ? Ok(new ClaimedBody(isKnown)) : await Refuse(host, refusal, token);
	}

	private async Task<IResult> FindRoot(MachineHost host, SessionBody body, CancellationToken token)
	{
		RequireId(body.ScxmlSessionId, nameof(body.ScxmlSessionId));

		await directory.Hear(host, token);
		var (refusal, rootScxmlSessionId) = await directory.FindRoot(host, body.ScxmlSessionId, token);

		return refusal is null ? Ok(new RootBody(rootScxmlSessionId)) : await Refuse(host, refusal, token);
	}

	/// <summary>Asked by the server that keeps what the host stores: it is no sign of life of the host.</summary>
	private async Task<IResult> Confirm(MachineHost host, SessionBody body, CancellationToken token)
	{
		RequireId(body.ScxmlSessionId, nameof(body.ScxmlSessionId));

		return await Answer(host, await directory.Confirm(host, body.ScxmlSessionId, token), token);
	}

	private async Task<IResult> MachineEnded(MachineHost host, SessionBody body, CancellationToken token)
	{
		RequireId(body.ScxmlSessionId, nameof(body.ScxmlSessionId));

		await directory.Hear(host, token);
		await directory.MachineEnded(host, body.ScxmlSessionId, token);

		return Results.NoContent();
	}

	private async Task<IResult> TreeSuspended(MachineHost host, SuspendedBody body, CancellationToken token)
	{
		RequireId(body.RootScxmlSessionId, nameof(body.RootScxmlSessionId));

		await directory.Hear(host, token);
		await directory.TreeSuspended(host, body.RootScxmlSessionId, body.Idle, token);

		return Results.NoContent();
	}

	private async Task<IResult> ResumeFailed(MachineHost host, ResumeFailedBody body, CancellationToken token)
	{
		RequireId(body.RootScxmlSessionId, nameof(body.RootScxmlSessionId));

		await directory.Hear(host, token);
		await directory.ResumeFailed(host, body.RootScxmlSessionId, body.NothingKept, token);

		return Results.NoContent();
	}

	private async Task<IResult> TakeOver(MachineHost host, TakeOverBody body, CancellationToken token)
	{
		RequireId(body.ScxmlSessionId, nameof(body.ScxmlSessionId));
		Require(body.Events is not null, nameof(body.Events));

		foreach (var delayedEvent in body.Events!)
		{
			Require(delayedEvent is { Data: not null } && delayedEvent.Id != Guid.Empty, nameof(body.Events));

			if (delayedEvent.SendId is { } sendId)
			{
				RequireId(sendId, nameof(delayedEvent.SendId));
			}
		}

		await directory.Hear(host, token);

		return await Answer(host, await events.TakeOver(host, body.ScxmlSessionId, body.Events, token), token);
	}

	private async Task<IResult> CancelEvents(MachineHost host, CancelBody body, CancellationToken token)
	{
		RequireId(body.ScxmlSessionId, nameof(body.ScxmlSessionId));

		if (body.SendId is { } sendId)
		{
			RequireId(sendId, nameof(body.SendId));
		}

		await directory.Hear(host, token);
		await events.Cancel(host, body.ScxmlSessionId, body.SendId, token);

		return Results.NoContent();
	}

	private async Task<IResult> CompleteEvent(MachineHost host, CompleteBody body, CancellationToken token)
	{
		await directory.Hear(host, token);
		await events.Complete(host, body.Id, token);

		return Results.NoContent();
	}

	private async Task<IResult> Answer(MachineHost host, Refusal? refusal, CancellationToken token) => refusal is null ? Results.NoContent() : await Refuse(host, refusal, token);

	private async Task<IResult> Refuse(MachineHost host, Refusal refusal, CancellationToken token) =>
		Results.Json(new RefusalBody(refusal.Kind, await directory.AddressesOf(host, refusal.Owner, token)), Json, statusCode: StatusCodes.Status409Conflict);

	private static IResult Ok<TBody>(TBody body) => Results.Json(body, Json);

	private static void RequireIds(string[]? ids, string name)
	{
		Require(ids is not null, name);

		foreach (var id in ids!)
		{
			RequireId(id, name);
		}
	}

	private static void RequireId(string? id, string name)
	{
		if (id is null || !Identifier.IsValid(id, Identifier.MaxIdLength))
		{
			throw new BadHttpRequestException(Res.Format(Resources.ErrorMessage_InvalidIdentifier, name, Identifier.MaxIdLength));
		}
	}

	private static void Require(bool condition, string name)
	{
		if (!condition)
		{
			throw new BadHttpRequestException(Res.Format(Resources.ErrorMessage_InvalidValue, name));
		}
	}

	[LoggerMessage(EventId = 36501, Level = LogLevel.Information, Message = "The request {Path} of the host {Host} was not accepted ({Status}): {Reason}")]
	private static partial void LogNotAccepted(ILogger logger,
											   string host,
											   string? path,
											   int status,
											   string reason);

	private sealed class ContentSize(long maxSize) : IRequestSizeLimitMetadata
	{
	#region Interface IRequestSizeLimitMetadata

		public long? MaxRequestBodySize => maxSize;

	#endregion
	}
}
