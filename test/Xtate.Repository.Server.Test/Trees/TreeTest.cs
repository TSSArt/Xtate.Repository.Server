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
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xtate.Repository.Server.Test.Trees;

[TestClass]
public class TreeTest
{
	private static readonly DateTimeOffset Now = new(year: 2026, month: 12, day: 29, hour: 0, minute: 0, second: 0, TimeSpan.Zero);

	[TestMethod]
	public void OwnerThatWasNotHeard_IsLost()
	{
		var tree = new Tree(Root: "root", Guid.Empty).ClaimedBy(host: "a", Now);

		Assert.IsFalse(tree.IsFreeFor(host: "b", Now, Now - TimeSpan.FromTicks(1)));
		Assert.IsTrue(tree.IsFreeFor(host: "b", Now, Now));
		Assert.IsTrue(tree.IsFreeFor(host: "a", Now, Now));
	}

	[TestMethod]
	public void RepeatedClaim_KeepsTheLostOwner()
	{
		var tree = new Tree(Root: "root", Guid.Empty).ClaimedBy(host: "a", Now).ClaimedBy(host: "b", Now).ClaimedBy(host: "b", Now);

		Assert.AreEqual(expected: "a", tree.ResumeFailed().Owner);
	}

	[TestMethod]
	public void QuickEnds_DelayTheResumeMoreEachTime_UpToFiveMinutes()
	{
		var tree = new Tree(Root: "root", Guid.Empty);
		double?[] expected = [null, 1, 2, 4, 8, 16, 32, 64, 128, 256, 300, 300];

		foreach (var seconds in expected)
		{
			tree = tree.ClaimedBy(host: "a", Now).Suspended(idle: false, Now);

			Assert.AreEqual(seconds, (tree.ResumeAfter - Now)?.TotalSeconds);
		}

		Assert.IsNull(tree.ClaimedBy(host: "a", Now).Suspended(idle: true, Now).ResumeAfter);
		Assert.AreEqual(expected: 0, tree.ClaimedBy(host: "a", Now).Suspended(idle: false, Now + TimeSpan.FromMinutes(1)).QuickEnds);
	}
}
