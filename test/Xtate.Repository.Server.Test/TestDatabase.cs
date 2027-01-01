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
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Xtate.Repository.Server.Test;

/// <summary>
///     A schema of its own, <c>xe_&lt;random&gt;</c>, in the database of <see cref="TestPostgres" />.
/// </summary>
internal sealed class TestDatabase : IAsyncDisposable
{
	private readonly string _migrator;

	private TestDatabase(TestPostgres server)
	{
		_migrator = server.Migrator;
		Migrator = DataSource(server.Migrator);
		Runtime = DataSource(server.Runtime);
		RuntimeRole = server.RuntimeRole;
	}

	public string Schema { get; } = "xe_" + Guid.NewGuid().ToString("N")[..12];

	public NpgsqlDataSource Migrator { get; }

	public NpgsqlDataSource Runtime { get; }

	/// <summary>The user of <see cref="Runtime" />.</summary>
	public string RuntimeRole { get; }

#region Interface IAsyncDisposable

	public async ValueTask DisposeAsync()
	{
		await Runtime.DisposeAsync();
		await Migrator.DisposeAsync();
	}

#endregion

	/// <param name="isMigrated">Whether the schema has the tables; otherwise it does not exist.</param>
	public static async Task<TestDatabase> Create(bool isMigrated = true)
	{
		var database = new TestDatabase(await TestPostgres.Get());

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
}
