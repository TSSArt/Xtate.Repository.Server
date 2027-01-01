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

using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xtate.Repository.Server.Test;

/// <summary>Calls the repository as a host does.</summary>
internal sealed class TestHostClient(HttpClient client) : IDisposable
{
#region Interface IDisposable

	public void Dispose() => client.Dispose();

#endregion

	public Task Start() => Done(path: "/host/start", new { });

	/// <summary>Claims the tree, or a machine of it, and fails the test when that is refused.</summary>
	public async Task Claim(string root, string? session = null) => Assert.IsNull(await TryClaim(root, session));

	public Task<RefusalBody?> TryClaim(string root, string? session = null) => Post(path: "/machines/claim", new ClaimBody(root, session ?? root, Guid.NewGuid()));

	/// <summary>Claims the tree, or a machine of it, and returns whether the tree was known before.</summary>
	public async Task<bool> ClaimKnown(string root, Guid claimId, string? session = null)
	{
		using var response = await client.PostAsJsonAsync(requestUri: "/machines/claim", new ClaimBody(root, session ?? root, claimId));

		Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());

		return (await response.Content.ReadFromJsonAsync<ClaimedBody>())!.Known;
	}

	public async Task<string?> FindRoot(string session)
	{
		using var response = await client.PostAsJsonAsync(requestUri: "/machines/root", new SessionBody(session));

		Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());

		return (await response.Content.ReadFromJsonAsync<RootBody>())!.RootScxmlSessionId;
	}

	public Task<RefusalBody?> TryFindRoot(string session) => Post(path: "/machines/root", new SessionBody(session));

	public Task End(string session) => Done(path: "/machines/ended", new SessionBody(session));

	public Task Suspend(string root, bool idle) => Done(path: "/trees/suspended", new SuspendedBody(root, idle));

	public Task FailResume(string root, bool nothingKept = false) => Done(path: "/trees/resume-failed", new ResumeFailedBody(root, nothingKept));

	public Task<RefusalBody?> TakeOver(string session, params DelayedEventBody[] events) => Post(path: "/events", new TakeOverBody(session, events));

	public Task Cancel(string session, string? sendId) => Done(path: "/events/cancel", new CancelBody(session, sendId));

	public Task Complete(Guid id) => Done(path: "/events/complete", new CompleteBody(id));

	/// <summary>Asks as the persistence server does with the key of the host.</summary>
	public Task<RefusalBody?> TryConfirm(string session) => Post(path: "/machines/confirm", new SessionBody(session));

	public async Task<HostBody> TellHost() => (await client.GetFromJsonAsync<HostBody>("/host"))!;

	public async Task<WorkBody> Work(string[]? trees = null,
									 string[]? leaving = null,
									 string[]? offered = null,
									 Guid[]? events = null,
									 int maxTrees = 10,
									 int maxEvents = 10,
									 int waitMs = 0)
	{
		using var response = await client.PostAsJsonAsync(requestUri: "/host/work", new WorkRequestBody(trees ?? [], leaving ?? [], offered ?? [], events ?? [], maxTrees, maxEvents, waitMs));

		Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());

		return (await response.Content.ReadFromJsonAsync<WorkBody>())!;
	}

	public async Task<HttpStatusCode> StatusOf(string path, object body)
	{
		using var response = await client.PostAsJsonAsync(path, body);

		return response.StatusCode;
	}

	private async Task Done(string path, object body) => Assert.IsNull(await Post(path, body));

	private Task<RefusalBody?> Post(string path, object body) => Send(HttpMethod.Post, path, JsonContent.Create(body));

	/// <returns>The refusal; <c>null</c> when the request was carried out.</returns>
	private async Task<RefusalBody?> Send(HttpMethod method, string path, HttpContent? content)
	{
		using var request = new HttpRequestMessage(method, path) { Content = content };
		using var response = await client.SendAsync(request);

		if (response.StatusCode == HttpStatusCode.Conflict)
		{
			return await response.Content.ReadFromJsonAsync<RefusalBody>();
		}

		Assert.IsTrue(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");

		return null;
	}
}
