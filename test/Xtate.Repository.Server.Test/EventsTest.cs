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
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xtate.Repository.Server.Test;

[TestClass]
public class EventsTest
{
	private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

	internal static DelayedEventBody EventAt(DateTimeOffset fireOn, string? sendId = null) => new(Guid.NewGuid(), sendId, fireOn, [1, 2, 3]);

	[TestMethod]
	public async Task DueEvent_OfASuspendedTree_IsGivenToOneHostUntilItIsCompleted()
	{
		await using var server = await TestServer.Start();
		var delayedEvent = EventAt(server.Clock.GetUtcNow() + TimeSpan.FromSeconds(5));
		await server.A.Claim("root");
		Assert.IsNull(await server.A.TakeOver(session: "root", delayedEvent));
		Assert.IsNull(await server.A.TakeOver(session: "root", delayedEvent));
		await server.A.Suspend(root: "root", idle: true);

		Assert.IsEmpty((await server.B.Work()).DueEvents);
		server.Clock.Advance(TimeSpan.FromSeconds(5));

		var due = Assert.ContainsSingle((await server.B.Work()).DueEvents);
		Assert.AreEqual(delayedEvent.Id, due.Id);
		Assert.AreEqual(expected: "root", due.ScxmlSessionId);
		Assert.AreEqual(delayedEvent.FireOn, due.FireOn);
		CollectionAssert.AreEqual(delayedEvent.Data, due.Data);

		Assert.IsEmpty((await server.A.Work()).DueEvents);
		Assert.IsEmpty((await server.B.Work(events: [due.Id])).DueEvents);

		// The answer did not arrive: the host does not name the event.
		Assert.ContainsSingle((await server.B.Work()).DueEvents);

		await server.A.Complete(due.Id);
		Assert.AreEqual(expected: 1, await server.Count("delayed_event"));
		await server.B.Complete(due.Id);
		Assert.AreEqual(expected: 0, await server.Count("delayed_event"));
	}

	[TestMethod]
	public async Task DueEvent_OfATreeInAHost_IsGivenToThatHost()
	{
		await using var server = await TestServer.Start();
		await server.A.Claim("root");
		await server.A.TakeOver(session: "root", EventAt(server.Clock.GetUtcNow()));

		Assert.IsEmpty((await server.B.Work()).DueEvents);
		Assert.ContainsSingle((await server.A.Work(trees: ["root"])).DueEvents);
	}

	[TestMethod]
	public async Task AnotherHostClaimsTheTree_TheEventIsTakenFromTheFirstOne()
	{
		await using var server = await TestServer.Start();
		await server.A.Claim("root");
		await server.A.TakeOver(session: "root", EventAt(server.Clock.GetUtcNow()));
		await server.A.Suspend(root: "root", idle: true);
		var due = Assert.ContainsSingle((await server.A.Work()).DueEvents);

		await server.B.Claim("root");

		Assert.AreEqual(due.Id, Assert.ContainsSingle((await server.A.Work(events: [due.Id])).CanceledEvents));
		Assert.AreEqual(due.Id, Assert.ContainsSingle((await server.B.Work(trees: ["root"])).DueEvents).Id);
	}

	[TestMethod]
	public async Task AnotherHostIsClaimingTheTree_TheEventIsNotGiven()
	{
		await using var server = await TestServer.Start();
		await server.A.Claim("root");
		await server.A.TakeOver(session: "root", EventAt(server.Clock.GetUtcNow()));
		await server.A.Suspend(root: "root", idle: true);

		// The claim has the tree locked and did not commit yet.
		await using (await server.LockTree("root"))
		{
			Assert.IsEmpty((await server.A.Work().WaitAsync(Patience)).DueEvents);
		}

		Assert.ContainsSingle((await server.A.Work()).DueEvents);
	}

	[TestMethod]
	public async Task HostWithTheEventIsLost_AnotherOneGetsIt()
	{
		await using var server = await TestServer.Start();
		await server.A.Claim("root");
		await server.A.TakeOver(session: "root", EventAt(server.Clock.GetUtcNow()));
		await server.A.Suspend(root: "root", idle: true);
		Assert.ContainsSingle((await server.A.Work()).DueEvents);

		server.LoseHosts();

		Assert.ContainsSingle((await server.B.Work()).DueEvents);
	}

	[TestMethod]
	public async Task OwnerIsBackBeforeAnotherHostClaimsTheTree_TheEventReturnsToTheOwner()
	{
		await using var server = await TestServer.Start();
		await server.A.Claim("root");
		await server.A.TakeOver(session: "root", EventAt(server.Clock.GetUtcNow()));
		server.LoseHosts();
		var due = Assert.ContainsSingle((await server.B.Work()).DueEvents);

		Assert.IsEmpty((await server.A.Work(trees: ["root"])).DueEvents);
		Assert.IsNotNull(await server.B.TryClaim("root"));

		Assert.AreEqual(due.Id, Assert.ContainsSingle((await server.B.Work(events: [due.Id])).CanceledEvents));
		Assert.AreEqual(due.Id, Assert.ContainsSingle((await server.A.Work(trees: ["root"])).DueEvents).Id);
	}

	[TestMethod]
	public async Task HostThatCouldNotResumeTheTree_GetsItsEventAfterAMinute()
	{
		await using var server = await TestServer.Start();
		await server.A.Claim("root");
		await server.A.TakeOver(session: "root", EventAt(server.Clock.GetUtcNow()));
		await server.A.Suspend(root: "root", idle: true);
		await server.A.Claim("root");
		await server.A.FailResume("root");

		Assert.IsEmpty((await server.A.Work()).DueEvents);
		server.Clock.Advance(TimeSpan.FromMinutes(1));
		Assert.ContainsSingle((await server.A.Work()).DueEvents);
	}

	[TestMethod]
	public async Task CanceledEvents_AreNotGiven()
	{
		await using var server = await TestServer.Start();
		var now = server.Clock.GetUtcNow();
		var canceled = EventAt(now, sendId: "s1");
		await server.A.Claim("root");
		await server.A.TakeOver(session: "root", canceled, EventAt(now, sendId: "s2"), EventAt(now));

		await server.B.Cancel(session: "root", sendId: null);
		Assert.AreEqual(expected: 3, await server.Count("delayed_event"));

		Assert.HasCount(expected: 3, (await server.A.Work(trees: ["root"])).DueEvents);
		await server.A.Cancel(session: "root", sendId: "s1");
		Assert.AreEqual(canceled.Id, Assert.ContainsSingle((await server.A.Work(trees: ["root"], events: [canceled.Id])).CanceledEvents));

		await server.A.Cancel(session: "root", sendId: null);
		Assert.AreEqual(expected: 0, await server.Count("delayed_event"));
	}

	[TestMethod]
	public async Task EventsOfATreeInAnotherHost_AreNotTaken()
	{
		await using var server = await TestServer.Start();
		await server.A.Claim("root");

		Assert.AreEqual(RefusalKinds.AnotherHost, (await server.B.TakeOver(session: "root", EventAt(server.Clock.GetUtcNow())))?.Kind);
		Assert.AreEqual(expected: 0, await server.Count("delayed_event"));
	}

	[TestMethod]
	public async Task WaitingHost_IsAnsweredWhenTheEventIsDue()
	{
		await using var server = await TestServer.Start();
		await server.A.Claim("root");
		await server.A.TakeOver(session: "root", EventAt(server.Clock.GetUtcNow() + TimeSpan.FromSeconds(3)));

		var waits = server.Clock.NextTimer(HostWork.ReadInterval);
		var work = server.A.Work(trees: ["root"], waitMs: 10_000);

		// The server looks once a second and finds nothing until the third one has passed.
		for (var second = 1; second <= 3; second++)
		{
			await waits.WaitAsync(Patience);
			waits = server.Clock.NextTimer(HostWork.ReadInterval);
			server.Clock.Advance(TimeSpan.FromSeconds(1));
		}

		Assert.ContainsSingle((await work.WaitAsync(Patience)).DueEvents);
	}

	[TestMethod]
	public async Task ServiceStops_TheWaitingHostDoesNotHoldIt()
	{
		await using var server = await TestServer.Start();
		var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		server.Access.BearerAnswer = context =>
									 {
										 context.Accept(host: "a", tenantId: "one");
										 arrived.TrySetResult();
									 };

		var work = server.A.StatusOf(path: "/host/work", new WorkRequestBody([], [], [], [], MaxTrees: 1, MaxEvents: 1, WorkRequestBody.MaxWaitMs));
		await Task.WhenAny(arrived.Task, work).WaitAsync(Patience);
		await server.App.StopAsync().WaitAsync(Patience);

		Assert.AreEqual(System.Net.HttpStatusCode.ServiceUnavailable, await work.WaitAsync(Patience));
	}
}
