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
using System.Threading;
using System.Threading.Tasks;

namespace Xtate.Repository.Server.Test;

/// <summary>What the application says about access: there are the hosts <c>a</c>, <c>b</c> and <c>other</c>.</summary>
internal sealed class TestAccess
{
	private readonly TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);

	/// <summary>Answers whose token it is in place of this object.</summary>
	public Action<BearerContext>? BearerAnswer { get; set; }

	/// <summary>What happens in place of an answer; it gets the token of the question.</summary>
	public Func<CancellationToken, Task>? Failure { get; set; }

	/// <summary>Completes when the application is asked while <see cref="Failure" /> is set.</summary>
	public Task Asked => _asked.Task;

	public static string KeyOf(string host) => "key-of-" + host;

	public static Uri[] AddressesOf(string host) => [new($"http://{host}.test/"), new($"net.pipe://localhost/{host}")];

	public async Task OnBearer(BearerContext context)
	{
		if (Failure is not null)
		{
			_asked.TrySetResult();
			await Failure(context.CancellationToken);
		}
		else if (BearerAnswer is not null)
		{
			BearerAnswer(context);
		}
		else if (context.Bearer is "key-of-a" or "key-of-b" or "key-of-other")
		{
			var host = context.Bearer["key-of-".Length..];

			context.Accept(host, host == "other" ? "two" : "one", AddressesOf(host));
		}
	}
}
