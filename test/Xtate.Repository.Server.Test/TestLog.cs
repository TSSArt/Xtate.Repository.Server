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
using System.Collections.Concurrent;
using System.Linq;
using Microsoft.Extensions.Logging;

namespace Xtate.Repository.Server.Test;

/// <summary>Keeps the log records of a server.</summary>
internal sealed class TestLog : ILoggerProvider, ILogger
{
	private readonly ConcurrentQueue<(int EventId, string Text)> _records = [];

	public int[] EventIds => [.. _records.Select(static record => record.EventId)];

	/// <summary>All records with their exceptions.</summary>
	public string Text => string.Join(Environment.NewLine, _records.Select(static record => record.Text));

#region Interface IDisposable

	public void Dispose() { }

#endregion

#region Interface ILogger

	public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

	public bool IsEnabled(LogLevel logLevel) => true;

	public void Log<TState>(LogLevel logLevel,
							EventId eventId,
							TState state,
							Exception? exception,
							Func<TState, Exception?, string> formatter) =>
		_records.Enqueue((eventId.Id, formatter(state, exception) + exception));

#endregion

#region Interface ILoggerProvider

	public ILogger CreateLogger(string categoryName) => this;

#endregion
}
