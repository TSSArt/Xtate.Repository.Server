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
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Xtate.Repository.Server.Test;

/// <summary>
///     The smallest application with the server, on a free port of this machine, with a clock the test moves and
///     three hosts: <c>a</c> and <c>b</c> of one tenant and <c>other</c> of another one.
/// </summary>
internal sealed class TestServer : IAsyncDisposable
{
	private readonly TestDatabase _database;

	private TestServer(TestDatabase database, WebApplication app, TestAccess access, FakeTimeProvider clock, TestLog log)
	{
		_database = database;
		App = app;
		Access = access;
		Clock = clock;
		Log = log;
		A = new TestHostClient(CreateClient(TestAccess.KeyOf("a")));
		B = new TestHostClient(CreateClient(TestAccess.KeyOf("b")));
		Other = new TestHostClient(CreateClient(TestAccess.KeyOf("other")));
	}

	public WebApplication App { get; }

	public TestAccess Access { get; }

	public FakeTimeProvider Clock { get; }

	public TestLog Log { get; }

	public TestHostClient A { get; }

	public TestHostClient B { get; }

	public TestHostClient Other { get; }

#region Interface IAsyncDisposable

	public async ValueTask DisposeAsync()
	{
		A.Dispose();
		B.Dispose();
		Other.Dispose();

		await App.StopAsync();
		await App.DisposeAsync();
		await _database.DisposeAsync();
	}

#endregion

	/// <param name="prefix">Where the application has the endpoints.</param>
	/// <param name="configureJson">What the application sets for the JSON of its own endpoints.</param>
	public static async Task<TestServer> Start(string prefix = "", Action<JsonOptions>? configureJson = null)
	{
		var database = await TestDatabase.Create();
		var access = new TestAccess();
		var clock = new FakeTimeProvider(new DateTimeOffset(year: 2026, month: 12, day: 29, hour: 12, minute: 0, second: 0, TimeSpan.Zero));
		var log = new TestLog();

		var builder = WebApplication.CreateBuilder();
		builder.WebHost.ConfigureKestrel(static options => options.Listen(IPAddress.Loopback, port: 0));
		builder.Logging.ClearProviders().AddProvider(log);
		builder.Services.AddSingleton<TimeProvider>(clock);
		builder.Services.AddSingleton(database.Runtime);
		builder.Services.AddRepositoryServer(events => events.OnBearer = access.OnBearer);

		if (configureJson is not null)
		{
			builder.Services.ConfigureHttpJsonOptions(configureJson);
		}

		var app = builder.Build();
		app.MapGroup(prefix).MapRepositoryServer();
		await app.StartAsync();

		return new TestServer(database, app, access, clock, log);
	}

	/// <param name="key">What it sends as its bearer token; <c>null</c>: nothing.</param>
	public HttpClient CreateClient(string? key)
	{
		var client = new HttpClient { BaseAddress = new Uri(App.Urls.Single()) };

		if (key is not null)
		{
			client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(scheme: "Bearer", key);
		}

		return client;
	}

	/// <summary>The number of rows of the table.</summary>
	public Task<long> Count(string table) => _database.Count(table);

	/// <summary>Locks the tree as a claim does, until the result is disposed.</summary>
	public Task<IAsyncDisposable> LockTree(string root) => _database.Lock($"select from tree where root_id = '{root}' for update");

	/// <summary>The hosts do not reach the repository for so long that they are lost.</summary>
	public void LoseHosts() => Clock.Advance(TimeSpan.FromSeconds(30));

	/// <summary>The database did not answer the repository.</summary>
	public void InterruptDatabase() => App.Services.GetRequiredService<HostSilence>().Interrupted();
}
