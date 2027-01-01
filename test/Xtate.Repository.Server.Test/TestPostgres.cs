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
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Xtate.Repository.Server.Test;

/// <summary>
///     A PostgreSQL server of this test process, which needs nothing but an installed PostgreSQL: no service, database,
///     role, password or variable. The first test that asks for it starts it in a new directory of the temporary files,
///     on a free port of this machine and with passwords of its own; the end of the run stops it and deletes the
///     directory. What a killed run left behind is removed by the next one. Without an installed PostgreSQL the test is
///     inconclusive.
/// </summary>
[TestClass]
#pragma warning disable MSTEST0063 // MSTest creates no instance: the class has no test, only the end of the run.
public sealed class TestPostgres
#pragma warning restore MSTEST0063
{
	private const string Database = "test";

	private const string SuperUser = "postgres";

	private const int StartAttempts = 5;

	private static readonly string Root = Path.Combine(Path.GetTempPath(), path2: "xtate-test-postgres");

	private static readonly Lazy<Task<TestPostgres>> Server = new(static () => Task.Run(Start));

	private readonly string _binaries;

	private readonly string _directory;

	/// <summary>Held until the directory is deleted: a directory whose lock is free belongs to a run that is over.</summary>
	private readonly FileStream _lock;

	private readonly string _password = RandomNumberGenerator.GetHexString(32);

	private int _port;

	private TestPostgres(string binaries, string directory, FileStream @lock)
	{
		_binaries = binaries;
		_directory = directory;
		_lock = @lock;
	}

	/// <summary>The connection string of a user that may create a schema.</summary>
	public string Migrator => ConnectionString(user: "migrator", Database);

	/// <summary>The connection string of a restricted user.</summary>
	public string Runtime => ConnectionString(RuntimeRole, Database);

	/// <summary>The name of the restricted user.</summary>
	public string RuntimeRole => "runtime";

	/// <summary>The name of a second restricted user.</summary>
	public string OtherRuntimeRole => "other_runtime";

	private string DataDirectory => Path.Combine(_directory, path2: "data");

	private string LogFile => Path.Combine(_directory, path2: "log.txt");

	/// <summary>The running server, the same one for all tests of the process.</summary>
	public static Task<TestPostgres> Get() => Server.Value;

	[AssemblyCleanup]
	public static async Task Stop()
	{
		// A server that did not start has removed its files itself.
		if (Server.IsValueCreated && await Task.WhenAny(Server.Value) is { IsCompletedSuccessfully: true } started)
		{
			await started.Result.Remove();
		}
	}

	private static async Task<TestPostgres> Start()
	{
		if (FindBinaries() is not { } binaries)
		{
			Assert.Inconclusive("PostgreSQL is not installed: no initdb in PATH or in the usual directories. Its programs are enough, no service is needed.");

			return null;
		}

		Directory.CreateDirectory(Root);

		foreach (var abandoned in Directory.GetDirectories(Root))
		{
			if (TryLock(abandoned) is { } abandonedLock)
			{
				await new TestPostgres(binaries, abandoned, abandonedLock).Remove();
			}
		}

		var directory = Path.Combine(Root, Guid.NewGuid().ToString("N"));
		var server = new TestPostgres(binaries, directory, TryLock(directory) ?? throw new IOException($"The lock of the new directory {directory} is taken."));

		try
		{
			await server.Initialize();
			await server.Listen();
			await server.CreateDatabase();

			return server;
		}
		catch
		{
			await server.Remove();

			throw;
		}
	}

	/// <summary>The lock is beside the directory and is made before it, so no directory in use is ever without one.</summary>
	private static FileStream? TryLock(string directory)
	{
		try
		{
			return new FileStream(directory + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, bufferSize: 1, FileOptions.DeleteOnClose);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	private static string? FindBinaries()
	{
		var path = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

		return path.Concat(InstalledVersions()).FirstOrDefault(static directory => File.Exists(ProgramFile(directory, program: "initdb")) && File.Exists(ProgramFile(directory, program: "pg_ctl")));
	}

	/// <summary>The directories the installers use, the newest version first.</summary>
	private static IEnumerable<string> InstalledVersions()
	{
		var root = OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), path2: "PostgreSQL") : "/usr/lib/postgresql";

		return Directory.Exists(root)
			? Directory.GetDirectories(root).OrderByDescending(static version => int.TryParse(Path.GetFileName(version), out var number) ? number : 0).Select(static version => Path.Combine(version, path2: "bin"))
			: [];
	}

	private static string ProgramFile(string directory, string program) => Path.Combine(directory, OperatingSystem.IsWindows() ? program + ".exe" : program);

	private static int FreePort()
	{
		using var listener = new TcpListener(IPAddress.Loopback, port: 0);
		listener.Start();

		return ((IPEndPoint)listener.LocalEndpoint).Port;
	}

	private async Task Initialize()
	{
		CreatePrivateDirectory();
		var passwordFile = Path.Combine(_directory, path2: "password.txt");
		await File.WriteAllTextAsync(passwordFile, _password);

		await Run(
			program: "initdb", "--pgdata", DataDirectory, "--username", SuperUser, "--pwfile", passwordFile, "--auth", "scram-sha-256", "--encoding", "UTF8", "--no-locale", "--no-sync",
			"--no-instructions");

		File.Delete(passwordFile);

		// The data need not outlive the process, so nothing waits for the disk.
		await File.AppendAllLinesAsync(
			Path.Combine(DataDirectory, path2: "postgresql.conf"),
			["listen_addresses = '127.0.0.1'", "unix_socket_directories = ''", "max_connections = 300", "fsync = off", "synchronous_commit = off", "full_page_writes = off"]);
	}

	/// <summary>Only this user may open the directory: who reads the password or changes the settings runs programs as this user.</summary>
	private void CreatePrivateDirectory()
	{
		if (OperatingSystem.IsWindows())
		{
			var security = new DirectorySecurity();
			security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
			security.AddAccessRule(
				new FileSystemAccessRule(
					WindowsIdentity.GetCurrent().User!, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None,
					AccessControlType.Allow));
			security.CreateDirectory(_directory);
		}
		else
		{
			Directory.CreateDirectory(_directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}
	}

	/// <summary>Starts the server; another program may take the free port first, and then the next one is tried.</summary>
	private async Task Listen()
	{
		for (var attempt = 0; attempt < StartAttempts; attempt++)
		{
			_port = FreePort();

			if (await TryListen())
			{
				return;
			}
		}

		throw new InvalidOperationException($"PostgreSQL does not start: {await ReadLog()}");
	}

	/// <remarks>
	///     The shell starts the program, so the server inherits no handle of this process. Otherwise a server that
	///     outlives a killed run would keep the log file of that run open, and the next run could not write it.
	/// </remarks>
	private async Task<bool> TryListen()
	{
		string[] arguments = ["start", "--wait", "--silent", "--pgdata", DataDirectory, "--log", LogFile, "--options", $"-p {_port}"];
		using var process = Process.Start(new ProcessStartInfo(ProgramFile(_binaries, program: "pg_ctl"), arguments) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden })!;
		await process.WaitForExitAsync();

		return process.ExitCode == 0;
	}

	private async Task<string> ReadLog()
	{
		try
		{
			return await File.ReadAllTextAsync(LogFile);
		}
		catch (IOException exception)
		{
			return exception.Message;
		}
	}

	private async Task CreateDatabase()
	{
		await using var dataSource = NpgsqlDataSource.Create(ConnectionString(SuperUser, database: "postgres"));

		// Each is a command of its own: a database cannot be created in a transaction.
		string[] commands =
		[
			$"create role migrator login password '{_password}'",
			$"create role {RuntimeRole} login password '{_password}'",
			$"create role {OtherRuntimeRole} login password '{_password}'",
			$"create database {Database}",
			$"revoke all on database {Database} from public",
			$"grant connect, create on database {Database} to migrator",
			$"grant connect on database {Database} to {RuntimeRole}, {OtherRuntimeRole}"
		];

		foreach (var sql in commands)
		{
			await using var command = dataSource.CreateCommand(sql);
			await command.ExecuteNonQueryAsync();
		}
	}

	/// <summary>Stops the server if it runs and deletes its files; what cannot be deleted yet is left to the next run.</summary>
	private async Task Remove()
	{
		await using (_lock)
		{
			try
			{
				if (File.Exists(Path.Combine(DataDirectory, path2: "postmaster.pid")))
				{
					await Run(program: "pg_ctl", "stop", "--wait", "--silent", "--mode", "fast", "--pgdata", DataDirectory);
				}
			}
			catch (InvalidOperationException)
			{
				// The server of a killed run may be gone already. If it does run, its files are in use and stay.
			}

			try
			{
				if (Directory.Exists(_directory))
				{
					Directory.Delete(_directory, recursive: true);
				}
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
		}
	}

	private async Task Run(string program, params string[] arguments)
	{
		using var process = Process.Start(
			new ProcessStartInfo(ProgramFile(_binaries, program), arguments) { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;

		var output = process.StandardOutput.ReadToEndAsync();
		var error = process.StandardError.ReadToEndAsync();
		await process.WaitForExitAsync();

		if (process.ExitCode != 0)
		{
			throw new InvalidOperationException($"{program} ended with the code {process.ExitCode}: {await output}{await error}");
		}
	}

	private string ConnectionString(string user, string database) =>
		new NpgsqlConnectionStringBuilder { Host = "127.0.0.1", Port = _port, Database = database, Username = user, Password = _password }.ConnectionString;
}
