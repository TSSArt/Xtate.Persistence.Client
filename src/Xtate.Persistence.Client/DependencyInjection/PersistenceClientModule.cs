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

using Xtate.IoC;
using Xtate.Persistence.Client.Internal;
using Xtate.Persistence.Client.Services;
using Xtate.Persistence.Protocol;

namespace Xtate.Persistence.Client.DependencyInjection;

/// <summary>
///     Lets the host keep what its state machines store on a persistence server. The host registers
///     <see cref="PersistenceClientOptions" /> and adds this module before the persistence module, whose own
///     implementation then gives way.
/// </summary>
[InstantiatedByIoC]
public class PersistenceClientModule : Module
{
	protected override void AddServices()
	{
		Services.AddSharedType<PersistenceConnection>(SharedWithin.Container);
		Services.AddSharedType<PendingRemovals>(SharedWithin.Container);

		Services.AddSharedImplementation<RemoteStorageProvider>(SharedWithin.Container).For<IStorageProvider>();
		Services.AddType<RemoteStorage, StorageId>();
	}
}
