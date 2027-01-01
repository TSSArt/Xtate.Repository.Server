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
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Time.Testing;

namespace Xtate.Repository.Server.Test;

/// <summary>A clock the test moves. It tells when the server begins to wait for it.</summary>
internal sealed class TestClock(DateTimeOffset start) : FakeTimeProvider(start)
{
	private readonly Lock _lock = new();

	private (TimeSpan DueTime, TaskCompletionSource Started)? _next;

	/// <summary>Completes when the next timer with this time has started. Call it before the server can start the timer.</summary>
	public Task NextTimer(TimeSpan dueTime)
	{
		var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

		lock (_lock)
		{
			_next = (dueTime, started);
		}

		return started.Task;
	}

	public override ITimer CreateTimer(TimerCallback callback,
									   object? state,
									   TimeSpan dueTime,
									   TimeSpan period)
	{
		var timer = base.CreateTimer(callback, state, dueTime, period);

		lock (_lock)
		{
			if (_next is { } next && next.DueTime == dueTime)
			{
				_next = null;
				next.Started.SetResult();
			}
		}

		return timer;
	}
}
