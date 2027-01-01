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
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xtate.Repository.Server.Test;

/// <summary>An application that is not complete does not start.</summary>
[TestClass]
public class RepositoryServerExtensionsTest
{
	[TestMethod]
	public void EventWithoutAHandler_IsRefused() => Assert.ThrowsExactly<InvalidOperationException>(() => new ServiceCollection().AddRepositoryServer(static _ => { }));

	[TestMethod]
	public async Task NoDatabase_IsRefusedWhenTheServerIsMapped()
	{
		var builder = WebApplication.CreateBuilder();
		builder.Services.AddRepositoryServer(static events => events.OnBearer = static _ => Task.CompletedTask);
		await using var app = builder.Build();

		Assert.ThrowsExactly<InvalidOperationException>(() => app.MapRepositoryServer());
	}
}
