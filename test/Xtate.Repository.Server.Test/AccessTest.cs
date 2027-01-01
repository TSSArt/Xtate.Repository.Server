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
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xtate.Repository.Server.Test;

/// <summary>
///     Who may use the repository: the host the application names, at every request. And what a request has to be.
/// </summary>
[TestClass]
public class AccessTest
{
	[TestMethod]
	[DataRow("")]
	[DataRow("Bearer ")]
	[DataRow("Basic key-of-a")]
	[DataRow("Bearer key of a")]
	[DataRow("Bearer key-of-nobody")]
	public async Task RequestWithoutAGoodToken_IsRefused_AndNothingIsWritten(string authorization)
	{
		await using var server = await TestServer.Start();
		using var stranger = server.CreateClient(key: null);
		Assert.IsTrue(stranger.DefaultRequestHeaders.TryAddWithoutValidation(name: "Authorization", authorization));

		using var claim = await stranger.PostAsJsonAsync(requestUri: "/machines/claim", new ClaimBody(RootScxmlSessionId: "root", ScxmlSessionId: "root", Guid.NewGuid()));
		using var start = await stranger.PostAsync(requestUri: "/host/start", content: null);
		using var host = await stranger.GetAsync("/host");

		Assert.AreEqual(HttpStatusCode.Unauthorized, claim.StatusCode);
		Assert.AreEqual(HttpStatusCode.Unauthorized, start.StatusCode);
		Assert.AreEqual(HttpStatusCode.Unauthorized, host.StatusCode);
		Assert.AreEqual(expected: 0, await server.Count("host"));
		Assert.DoesNotContain(substring: "key-of-nobody", server.Log.Text);
	}

	/// <summary>A stranger learns nothing of the contract, not even that its body is wrong.</summary>
	[TestMethod]
	public async Task StrangerSendsNonsense_ItIsNotRead()
	{
		await using var server = await TestServer.Start();
		using var stranger = server.CreateClient("key-of-nobody");

		using var response = await stranger.PostAsync(requestUri: "/machines/claim", new StringContent(content: "{", Encoding.UTF8, mediaType: "application/json"));

		Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
	}

	[TestMethod]
	public async Task ApplicationFails_TheRequestIsRefusedForNow_AndTheReasonIsOnlyInTheLog()
	{
		await using var server = await TestServer.Start();
		server.Access.BearerAnswer = static _ => throw new TimeoutException("Nobody answers.");
		using var client = server.CreateClient("key-of-a");

		using var response = await client.GetAsync("/host");

		Assert.AreEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode);
		Assert.AreEqual(expected: "", await response.Content.ReadAsStringAsync());
		Assert.Contains(substring: "Nobody answers.", server.Log.Text);

		server.Access.BearerAnswer = null;
		await server.A.Claim("root");
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public async Task RequestWithoutATokenAndATenant_TheApplicationDecides(bool isAccepted)
	{
		await using var server = await TestServer.Start();
		server.Access.BearerAnswer = context =>
									 {
										 if (isAccepted && context is { Bearer: null, TenantId: null })
										 {
											 context.Accept(host: "anonymous", tenantId: null);
										 }
									 };
		using var client = server.CreateClient(key: null);

		if (isAccepted)
		{
			using var anonymous = new TestHostClient(client);
			await anonymous.Claim("root");
			Assert.AreEqual(expected: "root", await anonymous.FindRoot("root"));
			Assert.AreEqual(new HostBody(Tenant: null, Name: "anonymous"), await anonymous.TellHost());
		}
		else
		{
			using var response = await client.GetAsync("/host");
			Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
		}
	}

	[TestMethod]
	[DataRow("one", HttpStatusCode.OK)]
	[DataRow("two", HttpStatusCode.Unauthorized)]
	[DataRow("o ne", HttpStatusCode.Unauthorized)]
	[DataRow("", HttpStatusCode.Unauthorized)]
	public async Task HostNamesATenant_ItHasToBeTheAcceptedOne(string tenant, HttpStatusCode expected)
	{
		await using var server = await TestServer.Start();
		using var client = server.CreateClient("key-of-a");
		Assert.IsTrue(client.DefaultRequestHeaders.TryAddWithoutValidation(name: "tenant-id", tenant));

		using var response = await client.GetAsync("/host");

		Assert.AreEqual(expected, response.StatusCode);
	}

	/// <summary>The name tells a host from the others, so another address does not cost it its trees.</summary>
	[TestMethod]
	public async Task HostHasAnotherAddress_ItKeepsItsTrees_AndTheOthersLearnTheNewOneAtOnce()
	{
		await using var server = await TestServer.Start();
		await server.A.Claim("root");

		server.Access.BearerAnswer = static context => context.Accept(context.Bearer!["key-of-".Length..], tenantId: "one", new Uri("http://moved.test/"));
		Assert.IsNull(await server.A.TryFindRoot("root"));

		var refusal = await server.B.TryClaim("root");
		CollectionAssert.AreEqual(new[] { "http://moved.test/" }, refusal!.Addresses.ToArray());
	}

	[TestMethod]
	[DataRow("host.test/")]
	[DataRow("http://user:password@host.test/")]
	public async Task AddressThatIsNoAddress_IsRefused_AsAFailureOfTheApplication(string address)
	{
		await using var server = await TestServer.Start();
		server.Access.BearerAnswer = context => context.Accept(host: "a", tenantId: "one", new Uri(address, UriKind.RelativeOrAbsolute));
		using var client = server.CreateClient("key-of-a");

		using var response = await client.PostAsync(requestUri: "/host/start", content: null);

		Assert.AreEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode);
		Assert.AreEqual(expected: 0, await server.Count("host"));
	}

	[TestMethod]
	[DataRow("{", "application/json", HttpStatusCode.BadRequest)]
	[DataRow("null", "application/json", HttpStatusCode.BadRequest)]
	[DataRow("{\"scxmlSessionId\":\"root\"}", "text/plain", HttpStatusCode.UnsupportedMediaType)]
	public async Task BodyThatIsNotTheJsonOfTheRequest_IsTheMistakeOfTheHost(string body, string mediaType, HttpStatusCode expected)
	{
		await using var server = await TestServer.Start();
		using var client = server.CreateClient("key-of-a");

		using var response = await client.PostAsync(requestUri: "/machines/root", new StringContent(body, Encoding.UTF8, mediaType));

		Assert.AreEqual(expected, response.StatusCode);
		Assert.Contains(expected: 36501, server.Log.EventIds);
	}

	/// <summary>Only the requests that bring delayed events, or all that a host has, may be large.</summary>
	[TestMethod]
	public async Task LargeBody_IsTakenOnlyWhereItBelongs()
	{
		await using var server = await TestServer.Start();
		await server.A.Claim("root");
		var now = server.Clock.GetUtcNow();

		Assert.IsNull(await server.A.TakeOver(session: "root", new DelayedEventBody(Guid.NewGuid(), SendId: null, now, new byte[2 * 1024 * 1024])));

		// The answer comes before the body is read, so the client asks first and does not send it into a closed connection.
		using var handler = new SocketsHttpHandler { Expect100ContinueTimeout = TimeSpan.FromSeconds(30) };
		using var client = new HttpClient(handler) { BaseAddress = new Uri(server.App.Urls.Single()) };
		using var request = new HttpRequestMessage(HttpMethod.Post, requestUri: "/machines/root");
		request.Headers.Authorization = new AuthenticationHeaderValue(scheme: "Bearer", TestAccess.KeyOf("a"));
		request.Headers.ExpectContinue = true;
		request.Content = new StringContent(new string(c: ' ', 2 * 1024 * 1024), Encoding.UTF8, mediaType: "application/json");
		using var response = await client.SendAsync(request);

		Assert.AreEqual(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
	}

	/// <summary>The contract does not depend on where the application has it and on the JSON of its own endpoints.</summary>
	[TestMethod]
	public async Task ApplicationWithAPrefixAndJsonOfItsOwn_TheContractIsTheSame()
	{
		await using var server = await TestServer.Start(prefix: "/repository", static options => options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
		using var client = server.CreateClient("key-of-a");

		using var response = await client.PostAsync(
			requestUri: "/repository/machines/claim",
			new StringContent(
				content: "{\"rootScxmlSessionId\":\"root\",\"scxmlSessionId\":\"root\",\"claimId\":\"0b9f2f0e-6d0c-4a53-9a55-0d5c2f6f1c11\"}", Encoding.UTF8, mediaType: "application/json"));
		using var root = await client.PostAsync(requestUri: "/repository/machines/root", new StringContent(content: "{\"scxmlSessionId\":\"root\"}", Encoding.UTF8, mediaType: "application/json"));

		Assert.AreEqual(expected: "{\"known\":false}", await response.Content.ReadAsStringAsync());
		Assert.AreEqual(expected: "{\"rootScxmlSessionId\":\"root\"}", await root.Content.ReadAsStringAsync());
	}
}
