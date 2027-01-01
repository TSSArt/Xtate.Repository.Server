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
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Xtate.Repository.Server.Test;

/// <summary>
///     A schema of its own, <c>xe_&lt;random&gt;</c>, in a provisioned database. The connection strings of a user
///     that may create a schema and of a restricted one are read from <c>XTXDB_REPOSITORY_MIGRATOR</c> and
///     <c>XTXDB_REPOSITORY_RUNTIME</c> or from <c>XTXDB_IDENTITY_MIGRATOR</c> and <c>XTXDB_IDENTITY_RUNTIME</c>; from
///     the user or the process environment. Without a pair the test is inconclusive: the SQL needs a real server. The
///     schema is dropped on disposal, so tests run in parallel and leave nothing behind.
/// </summary>
internal sealed class TestDatabase : IAsyncDisposable
{
	private readonly string _migrator;

	private TestDatabase(string migrator, string runtime)
	{
		_migrator = migrator;
		Migrator = DataSource(migrator);
		Runtime = DataSource(runtime);
		RuntimeRole = new NpgsqlConnectionStringBuilder(runtime).Username!;
	}

	public string Schema { get; } = "xe_" + Guid.NewGuid().ToString("N")[..12];

	public NpgsqlDataSource Migrator { get; }

	public NpgsqlDataSource Runtime { get; }

	/// <summary>The user of <see cref="Runtime" />.</summary>
	public string RuntimeRole { get; }

#region Interface IAsyncDisposable

	public async ValueTask DisposeAsync()
	{
		await Execute($"drop schema if exists {Schema} cascade");
		await Runtime.DisposeAsync();
		await Migrator.DisposeAsync();
	}

#endregion

	/// <param name="isMigrated">Whether the schema has the tables; otherwise it does not exist.</param>
	public static async Task<TestDatabase> Create(bool isMigrated = true)
	{
		var migrator = Variable("MIGRATOR");
		var runtime = Variable("RUNTIME");

		if (string.IsNullOrEmpty(migrator) || string.IsNullOrEmpty(runtime))
		{
			Assert.Inconclusive("Needs a provisioned database: set XTXDB_REPOSITORY_MIGRATOR and XTXDB_REPOSITORY_RUNTIME to the connection strings of its migrator and runtime roles.");
		}

		var database = new TestDatabase(migrator, runtime);

		if (isMigrated)
		{
			try
			{
				await database.Execute($"create schema {database.Schema}");
				await database.Migrate();
			}
			catch
			{
				await database.DisposeAsync();

				throw;
			}
		}

		return database;
	}

	public Task Migrate() => Migrate(Migrator, RuntimeRole);

	public static Task Migrate(NpgsqlDataSource migrator, string runtimeRole) => new RepositoryDatabase(NullLogger<RepositoryDatabase>.Instance).Migrate(migrator, runtimeRole, CancellationToken.None);

	/// <summary>The number of rows of the table.</summary>
	public async Task<long> Count(string table)
	{
		await using var command = Migrator.CreateCommand($"select count(*) from {Schema}.{table}");

		return (long)(await command.ExecuteScalarAsync())!;
	}

	/// <summary>Runs <paramref name="sql" /> as the owner of the schema.</summary>
	public async Task Execute(string sql)
	{
		await using var command = Migrator.CreateCommand(sql);
		await command.ExecuteNonQueryAsync();
	}

	/// <summary>Runs <paramref name="sql" /> in a transaction that holds its locks until the result is disposed.</summary>
	public async Task<IAsyncDisposable> Lock(string sql)
	{
		var connection = await Migrator.OpenConnectionAsync();
		await connection.BeginTransactionAsync();
		await using var command = new NpgsqlCommand(sql, connection);
		await command.ExecuteNonQueryAsync();

		return connection;
	}

	/// <summary>The database as the migrator sees it, with another search path.</summary>
	public NpgsqlDataSource MigratorWith(string searchPath) => NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(_migrator) { SearchPath = searchPath });

	private NpgsqlDataSource DataSource(string connectionString) => NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = Schema });

	private static string? Variable(string role) => Read("XTXDB_REPOSITORY_" + role) ?? Read("XTXDB_IDENTITY_" + role);

	/// <remarks>
	///     The user environment comes first: a process has the variables of the time when the program that runs the tests,
	///     such as Visual Studio, was started.
	/// </remarks>
	private static string? Read(string name) => Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User) ?? Environment.GetEnvironmentVariable(name);
}
