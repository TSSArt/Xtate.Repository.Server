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

using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Xtate.Repository.Server;

/// <summary>
///     Knows the tables of the server. They are in the schema that the search path of the connection names; the
///     schema itself is made by the application.
/// </summary>
public sealed partial class RepositoryDatabase(ILogger<RepositoryDatabase> logger)
{
	private const string ScriptPrefix = @"sql/";

	private static readonly Script[] Scripts = [.. LoadScripts()];

	/// <summary>
	///     Creates the tables, or brings them to this version, and grants the runtime role what the server needs. All of
	///     it is done or nothing. It may run again and at several places at once: the later one waits and finds nothing
	///     to do.
	/// </summary>
	/// <param name="migrator">
	///     The database, with a user that may create in the schema. The search path names this schema and no other.
	/// </param>
	/// <param name="runtimeRole">The role the server itself connects with. It has to exist.</param>
	/// <param name="token">Cancels the work.</param>
	/// <exception cref="InvalidOperationException">
	///     The search path does not name exactly one schema that exists, the role does not exist, or the tables were made
	///     by scripts this version does not have.
	/// </exception>
	public async Task Migrate(NpgsqlDataSource migrator, string runtimeRole, CancellationToken token)
	{
		ArgumentNullException.ThrowIfNull(migrator);
		ArgumentException.ThrowIfNullOrEmpty(runtimeRole);

		await using var connection = await migrator.OpenConnectionAsync(token);
		await using var transaction = await connection.BeginTransactionAsync(token);

		// With several names the tables could come into another schema than the first: one that does not exist is passed over.
		if (await transaction.Command(@"select current_schema() where position(',' in current_setting('search_path')) = 0").Scalar(token) is not string schema)
		{
			throw new InvalidOperationException(Resources.Exception_SearchPathNamesNoSchema);
		}

		await Unlimited(transaction.Command(sql: @"select pg_advisory_xact_lock(hashtextextended(@key, 0))", (@"key", @"xtate-repository:" + schema))).Execute(token);
		await transaction.Command(@"create table if not exists repository_version (script text primary key, checksum bytea not null, applied_at timestamptz not null default now())").Execute(token);

		var applied = await ReadApplied(transaction, token);

		if (applied.Keys.Except(Scripts.Select(static script => script.Name)).FirstOrDefault() is { } unknown)
		{
			throw new InvalidOperationException(Res.Format(Resources.Exception_UnknownScriptIsApplied, unknown, schema));
		}

		foreach (var script in Scripts)
		{
			if (!applied.TryGetValue(script.Name, out var checksum))
			{
				await Unlimited(transaction.Command(script.Sql)).Execute(token);
				await transaction.Command(sql: @"insert into repository_version (script, checksum) values (@script, @checksum)", (@"script", script.Name), (@"checksum", script.Checksum))
								 .Execute(token);
			}
			else if (!checksum.AsSpan().SequenceEqual(script.Checksum))
			{
				throw new InvalidOperationException(Res.Format(Resources.Exception_ScriptDiffersFromAppliedOne, script.Name, schema));
			}
		}

		// A role cannot be a parameter of a grant: the server quotes it. It is one of the catalog, so never "public", which is everybody.
		var grant = await transaction.Command(
										 sql: @"select format('grant usage on schema %1$I to %2$I;
			                 grant select on repository_version to %2$I;
			                 grant select, insert, update, delete on host, tree, machine, failed_resume, delayed_event to %2$I', current_schema(), rolname) from pg_roles where rolname = @role",
										 (@"role", runtimeRole))
									 .Scalar(token);

		if (grant is not string sql)
		{
			throw new InvalidOperationException(Res.Format(Resources.Exception_RoleDoesNotExist, runtimeRole));
		}

		await transaction.Command(sql).Execute(token);
		await transaction.CommitAsync(token);

		LogMigrated(logger, schema, applied.Count, Scripts.Length - applied.Count, runtimeRole);
	}

	/// <summary>
	///     Whether the tables are those of this version. More scripts than it has do not count: a newer version applied
	///     them.
	/// </summary>
	internal static async Task<bool> IsCurrent(NpgsqlDataSource runtime, CancellationToken token)
	{
		await using var connection = await runtime.OpenConnectionAsync(token);
		await using var transaction = await connection.BeginTransactionAsync(token);

		var applied = await ReadApplied(transaction, token);

		return Scripts.All(script => applied.TryGetValue(script.Name, out var checksum) && checksum.AsSpan().SequenceEqual(script.Checksum));
	}

	/// <summary>The lock of another migration and a script take as long as they take.</summary>
	private static NpgsqlCommand Unlimited(NpgsqlCommand command)
	{
		command.CommandTimeout = 0;

		return command;
	}

	private static async Task<Dictionary<string, byte[]>> ReadApplied(NpgsqlTransaction transaction, CancellationToken token) =>
		(await transaction.Command(@"select script, checksum from repository_version").Read(static reader => (Name: reader.GetString(0), Checksum: reader.GetFieldValue<byte[]>(1)), token))
		.ToDictionary(static row => row.Name, static row => row.Checksum, StringComparer.Ordinal);

	private static IEnumerable<Script> LoadScripts()
	{
		var assembly = Assembly.GetExecutingAssembly();

		foreach (var name in assembly.GetManifestResourceNames().Where(static name => name.StartsWith(ScriptPrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
		{
			using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);

			// The checksum must not depend on how the repository was checked out.
			var sql = reader.ReadToEnd().ReplaceLineEndings("\n");

			yield return new Script(name[ScriptPrefix.Length..], sql, SHA256.HashData(Encoding.UTF8.GetBytes(sql)));
		}
	}

	[LoggerMessage(
		EventId = 36401, Level = LogLevel.Information, Message = "The tables of the schema {Schema} are current: {Known} scripts were applied before, {Applied} now. The role {Role} may use them.")]
	private static partial void LogMigrated(ILogger logger,
											string schema,
											int known,
											int applied,
											string role);

	private sealed record Script(string Name, string Sql, byte[] Checksum);
}
