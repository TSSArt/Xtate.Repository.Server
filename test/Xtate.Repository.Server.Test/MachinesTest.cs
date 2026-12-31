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

using System;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xtate.Repository.Server.Test;

/// <summary>Where the state machines are: the rules of the agreement between the hosts and the server.</summary>
[TestClass]
public class MachinesTest
{
	[TestMethod]
	public async Task ClaimedTree_AnotherHostLearnsItsAddresses()
	{
		await using var server = await TestServer.Start();
		await server.A.Claim("root");
		await server.A.Claim(root: "root", session: "child");

		foreach (var refusal in new[] { await server.B.TryClaim("root"), await server.B.TryClaim(root: "root", session: "x"), await server.B.TryFindRoot("child") })
		{
			Assert.IsNotNull(refusal);
			Assert.AreEqual(RefusalKinds.AnotherHost, refusal.Kind);
			CollectionAssert.AreEqual(new[] { "http://a.test/", "net.pipe://localhost/a" }, (System.Collections.ICollection)refusal.Addresses);
		}

		Assert.AreEqual(expected: "root", await server.A.FindRoot("child"));
		Assert.IsNull(await server.A.FindRoot("unknown"));
	}

	/// <summary>
	///     A repeated claim did not hear its answer. Any other one finds what the first may have left, also one of the
	///     same host.
	/// </summary>
	[TestMethod]
	public async Task Claim_TellsWhetherTheTreeWasKnown_AndARepeatedOneIsToldTheSame()
	{
		await using var server = await TestServer.Start();
		var (first, second) = (Guid.NewGuid(), Guid.NewGuid());

		Assert.IsFalse(await server.A.ClaimKnown("root", first));
		Assert.IsFalse(await server.A.ClaimKnown("root", first));
		Assert.IsTrue(await server.A.ClaimKnown("root", second));
		Assert.IsTrue(await server.A.ClaimKnown("root", second));
		Assert.IsTrue(await server.A.ClaimKnown("root", Guid.NewGuid(), session: "child"));

		await server.A.Suspend("root", idle: true);
		Assert.IsTrue(await server.B.ClaimKnown("root", Guid.NewGuid()));

		await server.B.End("root");
		Assert.IsFalse(await server.A.ClaimKnown("root", Guid.NewGuid()));
	}

	[TestMethod]
	public async Task TwoHostsClaimAtOnce_OneGetsTheTree()
	{
		await using var server = await TestServer.Start();

		for (var i = 0; i < 20; i++)
		{
			var refusals = await Task.WhenAll(server.A.TryClaim("root" + i), server.B.TryClaim("root" + i));

			Assert.IsTrue(refusals[0] is null ^ refusals[1] is null, "Exactly one host has the tree.");
		}
	}

	[TestMethod]
	public async Task SessionOfAnotherTree_IsNotClaimed()
	{
		await using var server = await TestServer.Start();
		await server.A.Claim("root");
		await server.A.Claim("root2");
		await server.A.Claim(root: "root", session: "child");

		Assert.AreEqual(RefusalKinds.AnotherTree, (await server.A.TryClaim(root: "root2", session: "child"))?.Kind);
		Assert.AreEqual(RefusalKinds.AnotherTree, (await server.A.TryClaim("child"))?.Kind);
	}

	[TestMethod]
	public async Task IdleTree_AnyHostClaimsIt_NobodyIsToldToResumeIt()
	{
		await using var server = await TestServer.Start();
		await server.A.Claim("root");
		await server.A.Suspend(root: "root", idle: true);

		Assert.IsEmpty((await server.B.Work()).UnfinishedTrees);
		Assert.AreEqual(expected: "root", await server.B.FindRoot("root"));
		await server.B.Claim("root");
	}

	[TestMethod]
	public async Task UnfinishedTree_IsOfferedToOneHost_AndAgainWhenItDoesNotNameIt()
	{
		await using var server = await TestServer.Start();
		await server.A.Claim("root");
		await server.A.Suspend(root: "root", idle: false);

		CollectionAssert.AreEqual(new[] { "root" }, (System.Collections.ICollection)(await server.B.Work()).UnfinishedTrees);
		Assert.IsEmpty((await server.A.Work()).UnfinishedTrees);
		Assert.IsEmpty((await server.B.Work(offered: ["root"])).UnfinishedTrees);

		// The host does not name the tree: the answer did not arrive.
		await server.B.Work(maxTrees: 0);
		CollectionAssert.AreEqual(new[] { "root" }, (System.Collections.ICollection)(await server.A.Work()).UnfinishedTrees);
	}

	[TestMethod]
	public async Task LostHost_AnotherOneTakesItsTree_AndTheOldCopyIsToldAndChangesNothing()
	{
		await using var server = await TestServer.Start();
		await server.A.Claim("root");
		Assert.IsNull(await server.A.TryConfirm("root"));
		Assert.IsNotNull(await server.B.TryClaim("root"));

		server.LoseHosts();

		CollectionAssert.AreEqual(new[] { "root" }, (System.Collections.ICollection)(await server.B.Work()).UnfinishedTrees);
		await server.B.Claim("root");

		// The old copy is refused everything, and what it tells changes nothing.
		Assert.AreEqual(RefusalKinds.AnotherHost, (await server.A.TryConfirm("root"))?.Kind);
		await server.A.End("root");
		await server.A.Suspend(root: "root", idle: true);
		await server.A.FailResume("root", nothingKept: true);

		CollectionAssert.AreEqual(new[] { "root" }, (System.Collections.ICollection)(await server.A.Work(trees: ["root"])).LostTrees);
		Assert.IsEmpty((await server.A.Work(leaving: ["root"])).LostTrees);
		Assert.IsNull(await server.B.TryConfirm("root"));

		// The tree is not offered to a host that still has its old copy.
		await server.B.Suspend(root: "root", idle: false);
		Assert.IsEmpty((await server.A.Work(leaving: ["root"])).UnfinishedTrees);
		CollectionAssert.AreEqual(new[] { "root" }, (System.Collections.ICollection)(await server.A.Work()).UnfinishedTrees);
	}

	[TestMethod]
	public async Task LostHostIsBackAndNobodyTookTheTree_ItGoesOn()
	{
		await using var server = await TestServer.Start();
		await server.A.Claim("root");

		server.LoseHosts();

		var work = await server.A.Work(trees: ["root"]);
		Assert.IsEmpty(work.LostTrees);
		Assert.IsEmpty(work.UnfinishedTrees);
		Assert.IsNull(await server.A.TryConfirm("root"));
		Assert.IsNotNull(await server.B.TryClaim("root"));
	}

	[TestMethod]
	public async Task RepositoryWasAway_TheFirstHostThatIsBackTakesNothing()
	{
		await using var server = await TestServer.Start();
		await server.A.Claim("root");
		await server.A.TakeOver(session: "root", EventsTest.EventAt(server.Clock.GetUtcNow()));

		server.LoseHosts();
		server.InterruptDatabase();

		var work = await server.B.Work();
		Assert.IsEmpty(work.UnfinishedTrees);
		Assert.IsEmpty(work.DueEvents);
		Assert.IsNotNull(await server.B.TryClaim("root"));

		// The host does not come back.
		server.LoseHosts();
		await server.B.Claim("root");
	}

	/// <summary>Nobody was heard while the application could not say who calls: that is no silence of the hosts.</summary>
	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(30000)]
	public async Task ApplicationCouldNotSayWhoCalls_TheFirstHostThatIsBackTakesNothing(bool isSlow)
	{
		await using var server = await TestServer.Start();
		await server.A.Claim("root");

		server.LoseHosts();
		server.Access.Failure = isSlow ? token => Task.Delay(Timeout.InfiniteTimeSpan, token) : static _ => throw new TimeoutException("Nobody answers.");
		var asked = server.Access.Asked;
		var start = server.A.StatusOf(path: "/host/start", new { });
		await asked;
		server.Clock.Advance(TimeSpan.FromSeconds(3));
		Assert.AreEqual(HttpStatusCode.ServiceUnavailable, await start);

		server.Access.Failure = null;
		Assert.IsEmpty((await server.B.Work()).UnfinishedTrees);
		Assert.IsNotNull(await server.B.TryClaim("root"));

		// The host does not come back.
		server.LoseHosts();
		await server.B.Claim("root");
	}

	[TestMethod]
	public async Task HostStartsAgain_GetsItsOwnTreesAtOnce()
	{
		await using var server = await TestServer.Start();
		await server.A.Claim("root");
		await server.A.Start();

		Assert.IsEmpty((await server.B.Work()).UnfinishedTrees);
		CollectionAssert.AreEqual(new[] { "root" }, (System.Collections.ICollection)(await server.A.Work()).UnfinishedTrees);
		Assert.IsEmpty((await server.A.Work(offered: ["root"])).UnfinishedTrees);
		await server.A.Claim("root");
	}

	[TestMethod]
	public async Task ResumeFailed_AnotherHostTries_TheSameOneAfterItsStart()
	{
		await using var server = await TestServer.Start();
		await server.A.Claim("root");
		await server.A.Suspend(root: "root", idle: false);
		await server.A.Claim("root");
		await server.A.FailResume("root");

		Assert.IsEmpty((await server.A.Work()).UnfinishedTrees);
		await server.A.Start();
		CollectionAssert.AreEqual(new[] { "root" }, (System.Collections.ICollection)(await server.A.Work()).UnfinishedTrees);
		await server.A.Work(maxTrees: 0);
		CollectionAssert.AreEqual(new[] { "root" }, (System.Collections.ICollection)(await server.B.Work()).UnfinishedTrees);
	}

	[TestMethod]
	public async Task ResumeFailedInTheOnlyHost_TheTreeIsOfferedToItAgainAfterFiveMinutes()
	{
		await using var server = await TestServer.Start();
		await server.A.Claim("root");
		await server.A.Suspend(root: "root", idle: false);
		await server.A.Claim("root");
		await server.A.FailResume("root");

		server.Clock.Advance(System.TimeSpan.FromSeconds(299));
		Assert.IsEmpty((await server.A.Work()).UnfinishedTrees);

		server.Clock.Advance(System.TimeSpan.FromSeconds(1));
		CollectionAssert.AreEqual(new[] { "root" }, (System.Collections.ICollection)(await server.A.Work()).UnfinishedTrees);
	}

	[TestMethod]
	public async Task ResumeOfTheTreeOfALostHostFailed_TheLostHostHasItAgain()
	{
		await using var server = await TestServer.Start();
		await server.A.Claim("root");
		server.LoseHosts();
		await server.B.Claim("root");

		// The answer did not arrive: the host claims the tree again.
		await server.B.Claim("root");
		await server.B.FailResume("root", nothingKept: true);

		Assert.IsEmpty((await server.A.Work(trees: ["root"])).LostTrees);
		Assert.IsNull(await server.A.TryConfirm("root"));
	}

	[TestMethod]
	public async Task NothingIsKeptOfTheTree_ItIsForgotten()
	{
		await using var server = await TestServer.Start();
		await server.A.Claim("root");
		await server.A.Claim(root: "root", session: "child");
		await server.A.FailResume("root", nothingKept: true);

		Assert.IsNull(await server.B.FindRoot("child"));
		Assert.AreEqual(expected: 0, await server.Count("machine"));
	}

	[TestMethod]
	public async Task TreeThatKeepsFailing_IsOfferedAfterADelay()
	{
		await using var server = await TestServer.Start();

		for (var i = 0; i < 2; i++)
		{
			await server.A.Claim("root");
			await server.A.Suspend(root: "root", idle: false);
		}

		Assert.IsEmpty((await server.B.Work()).UnfinishedTrees);
		server.Clock.Advance(System.TimeSpan.FromSeconds(1));
		CollectionAssert.AreEqual(new[] { "root" }, (System.Collections.ICollection)(await server.B.Work()).UnfinishedTrees);
	}

	[TestMethod]
	public async Task RootEnded_ItsTreeIsForgottenWithAllItKept()
	{
		await using var server = await TestServer.Start();
		await server.A.Claim("root");
		await server.A.Claim(root: "root", session: "child");
		await server.A.TakeOver(session: "child", EventsTest.EventAt(server.Clock.GetUtcNow()));

		await server.A.End("child");
		Assert.IsNull(await server.A.FindRoot("child"));
		Assert.AreEqual(expected: "root", await server.A.FindRoot("root"));
		Assert.AreEqual(expected: 0, await server.Count("delayed_event"));

		await server.A.End("root");
		Assert.AreEqual(expected: 0, await server.Count("tree"));
		await server.B.Claim("root");
	}

	[TestMethod]
	public async Task HostsOfAnotherTenant_SeeNothing()
	{
		await using var server = await TestServer.Start();
		await server.A.Claim("root");
		await server.A.Suspend(root: "root", idle: false);

		Assert.IsNull(await server.Other.FindRoot("root"));
		Assert.IsNotNull(await server.Other.TryConfirm("root"));
		Assert.IsEmpty((await server.Other.Work()).UnfinishedTrees);
		await server.Other.Claim("root");
		await server.A.Claim("root");
	}

	[TestMethod]
	public async Task InvalidIds_AreBadRequests()
	{
		await using var server = await TestServer.Start();

		Assert.AreEqual(HttpStatusCode.BadRequest, await server.A.StatusOf(path: "/machines/claim", new { rootScxmlSessionId = "root", claimId = Guid.NewGuid() }));
		Assert.AreEqual(HttpStatusCode.BadRequest, await server.A.StatusOf(path: "/machines/claim", new { rootScxmlSessionId = "root", scxmlSessionId = "root" }));
		Assert.AreEqual(HttpStatusCode.BadRequest, await server.A.StatusOf(path: "/machines/root", new { scxmlSessionId = "a\0b" }));
		Assert.AreEqual(HttpStatusCode.BadRequest, await server.A.StatusOf(path: "/machines/root", new { scxmlSessionId = new string(c: 'x', count: 513) }));
		Assert.AreEqual(HttpStatusCode.BadRequest, await server.A.StatusOf(path: "/host/work", new { }));
	}

	[TestMethod]
	public async Task Confirm_IsForTheHostOfTheTreeOnly_AndIsNoSignOfLife()
	{
		await using var server = await TestServer.Start();
		await server.A.Claim("root");
		await server.A.Claim(root: "root", session: "child");

		Assert.IsNull(await server.A.TryConfirm("child"));
		Assert.IsNull(await server.A.TryConfirm("root"));

		var refusal = await server.B.TryConfirm("root");
		CollectionAssert.Contains(refusal!.Addresses.ToArray(), "http://a.test/");
		Assert.IsNotNull(await server.Other.TryConfirm("root"));
		Assert.IsNotNull(await server.A.TryConfirm("unknown"));

		server.LoseHosts();
		Assert.AreEqual(new HostBody(Tenant: "one", Name: "a"), await server.A.TellHost());
		Assert.IsNull(await server.A.TryConfirm("root"));
		await server.B.Claim("root");

		await server.B.Suspend(root: "root", idle: true);
		Assert.IsNotNull(await server.B.TryConfirm("root"));
	}
}
