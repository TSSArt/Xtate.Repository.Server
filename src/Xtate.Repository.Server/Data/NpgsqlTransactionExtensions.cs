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

using Npgsql;

namespace Xtate.Repository.Server;

/// <summary>One command in a transaction.</summary>
internal static class NpgsqlTransactionExtensions
{
	public static NpgsqlCommand Command(this NpgsqlTransaction transaction, string sql, params ReadOnlySpan<(string Name, object? Value)> parameters)
	{
		var command = new NpgsqlCommand(sql, transaction.Connection, transaction);

		foreach (var (name, value) in parameters)
		{
			command.Parameters.AddWithValue(name, value ?? DBNull.Value);
		}

		return command;
	}

	/// <returns>The number of rows changed.</returns>
	public static async Task<int> Execute(this NpgsqlCommand command, CancellationToken token)
	{
		await using (command)
		{
			return await command.ExecuteNonQueryAsync(token);
		}
	}

	/// <returns>The first value; <c>null</c> without a row or for a null.</returns>
	public static async Task<object?> Scalar(this NpgsqlCommand command, CancellationToken token)
	{
		await using (command)
		{
			return await command.ExecuteScalarAsync(token) is { } value and not DBNull ? value : null;
		}
	}

	public static async Task<List<T>> Read<T>(this NpgsqlCommand command, Func<NpgsqlDataReader, T> read, CancellationToken token)
	{
		var rows = new List<T>();

		await using (command)
		{
			var reader = await command.ExecuteReaderAsync(token);

			await using (reader)
			{
				while (await reader.ReadAsync(token))
				{
					rows.Add(read(reader));
				}
			}
		}

		return rows;
	}
}
