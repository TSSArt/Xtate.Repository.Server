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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Xtate.Repository.Server.Test;

/// <summary>How the tables come into the database, and what the server says about them.</summary>
[TestClass]
public class RepositoryDatabaseTest
{
	[TestMethod]
	public async Task MigrateAgain_ChangesNothing()
	{
		await using var database = await TestDatabase.Create();

		await database.Migrate();

		Assert.AreEqual(expected: 1, await database.Count("repository_version"));
	}

	[TestMethod]
	public async Task TwoMigrateAtOnce_BothSucceed()
	{
		await using var database = await TestDatabase.Create(isMigrated: false);
		await database.Execute($"create schema {database.Schema}");

		await Task.WhenAll(database.Migrate(), database.Migrate());

		Assert.AreEqual(expected: 1, await database.Count("repository_version"));
	}

	[TestMethod]
	public async Task SchemaDoesNotExist_NothingIsMadeElsewhere()
	{
		await using var database = await TestDatabase.Create(isMigrated: false);

		await Assert.ThrowsExactlyAsync<InvalidOperationException>(database.Migrate);
	}

	[TestMethod]
	[DataRow("update repository_version set checksum = '\\x00'")]
	[DataRow("insert into repository_version (script, checksum) values ('9999_newer.sql', '\\x00')")]
	public async Task TablesOfAnotherVersion_AreRefused(string sql)
	{
		await using var database = await TestDatabase.Create();
		await database.Execute(sql);

		await Assert.ThrowsExactlyAsync<InvalidOperationException>(database.Migrate);
	}

	[TestMethod]
	public async Task SearchPathWithAnotherSchema_IsRefused()
	{
		await using var database = await TestDatabase.Create(isMigrated: false);
		await database.Execute($"create schema {database.Schema}");
		await using var migrator = database.MigratorWith($"xe_missing,{database.Schema}");

		await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => TestDatabase.Migrate(migrator, database.RuntimeRole));

		await Assert.ThrowsExactlyAsync<PostgresException>(() => database.Count("tree"));
	}

	[TestMethod]
	[DataRow("public")]
	[DataRow("xe_nobody")]
	public async Task RuntimeRoleThatDoesNotExist_IsRefused_AndNoTableIsLeft(string role)
	{
		await using var database = await TestDatabase.Create(isMigrated: false);
		await database.Execute($"create schema {database.Schema}");

		await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => TestDatabase.Migrate(database.Migrator, role));

		await Assert.ThrowsExactlyAsync<PostgresException>(() => database.Count("tree"));
	}

	[TestMethod]
	public async Task RuntimeRole_CannotChangeWhatWasApplied()
	{
		await using var database = await TestDatabase.Create();
		await using var command = database.Runtime.CreateCommand("delete from repository_version");

		var exception = await Assert.ThrowsExactlyAsync<PostgresException>(() => command.ExecuteNonQueryAsync());

		Assert.AreEqual(PostgresErrorCodes.InsufficientPrivilege, exception.SqlState);
	}

	[TestMethod]
	public async Task Readiness_IsThatOfTheTables()
	{
		await using var database = await TestDatabase.Create();
		await using var services = Services(database);

		Assert.AreEqual(HealthStatus.Healthy, await Status(services));

		await database.Execute("update repository_version set checksum = '\\x00'");
		Assert.AreEqual(HealthStatus.Unhealthy, await Status(services));

		await database.Execute("drop table repository_version");
		Assert.AreEqual(HealthStatus.Unhealthy, await Status(services));
	}

	private static ServiceProvider Services(TestDatabase database) =>
		new ServiceCollection().AddLogging()
							   .AddSingleton(database.Runtime)
							   .AddRepositoryServer(static events => events.OnBearer = static _ => Task.CompletedTask)
							   .BuildServiceProvider();

	private static async Task<HealthStatus> Status(IServiceProvider services) =>
		(await services.GetRequiredService<HealthCheckService>().CheckHealthAsync(static check => check.Tags.Contains("ready"), CancellationToken.None)).Status;
}
