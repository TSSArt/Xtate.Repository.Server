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

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Xtate.Repository.Server;

/// <summary>Makes an application of ASP.NET Core a central repository of state machines.</summary>
public static class RepositoryServerExtensions
{
	/// <summary>
	///     Registers the server. The application registers the <see cref="Npgsql.NpgsqlDataSource" /> of the database
	///     with <see cref="RepositoryDatabase">its tables</see> and says in the event who calls. Adds a health check with
	///     the tag <c>ready</c>.
	/// </summary>
	/// <exception cref="InvalidOperationException">The event has no handler.</exception>
	public static IServiceCollection AddRepositoryServer(this IServiceCollection services, Action<RepositoryServerEvents> configure)
	{
		ArgumentNullException.ThrowIfNull(services);
		ArgumentNullException.ThrowIfNull(configure);

		var events = new RepositoryServerEvents();
		configure(events);

		if (events.OnBearer is not { } onBearer)
		{
			throw new InvalidOperationException(Resources.Exception_EventHasNoHandler);
		}

		services.TryAddSingleton(TimeProvider.System);
		services.AddSingleton(provider => new AccessQuestion(
								  onBearer, provider.GetRequiredService<HostSilence>(), provider.GetRequiredService<TimeProvider>(), provider.GetRequiredService<ILogger<AccessQuestion>>()));
		services.AddSingleton<RepositoryDatabase>();
		services.AddSingleton<HostSilence>();
		services.AddSingleton<MachineDirectory>();
		services.AddSingleton<DelayedEvents>();
		services.AddSingleton<HostWork>();
		services.AddSingleton<RepositoryEndpoints>();
		services.AddHealthChecks().AddCheck<DatabaseReadinessCheck>(name: @"repository", tags: [@"ready"]);

		return services;
	}

	/// <summary>
	///     Maps the endpoints, in a group with a prefix when <paramref name="endpoints" /> is one. They check every
	///     request themselves, by the event. An application that authorizes its endpoints says on the result what else it
	///     wants; one that denies what says nothing has to allow it here.
	/// </summary>
	public static IEndpointConventionBuilder MapRepositoryServer(this IEndpointRouteBuilder endpoints)
	{
		ArgumentNullException.ThrowIfNull(endpoints);

		// What the application forgot to register shows here, and not at the first request.
		var service = endpoints.ServiceProvider.GetRequiredService<RepositoryEndpoints>().Map(endpoints);
		var question = endpoints.ServiceProvider.GetRequiredService<AccessQuestion>();

		service.Add(endpoint =>
					{
						var request = endpoint.RequestDelegate!;
						endpoint.RequestDelegate = context => question.Identify(context, request);
					});

		return service;
	}
}
