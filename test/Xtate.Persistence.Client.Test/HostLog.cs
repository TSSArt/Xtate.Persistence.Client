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
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xtate.DataModel;
using Xtate.DataTypes;
using Xtate.Logging;
using Xtate.Logging.Provider;

namespace Xtate.Persistence.Client.Test;

/// <summary>What the state machines of a host log (the labels), and what the host itself does (the records).</summary>
internal sealed class HostLog : ILogController, ILogProvider
{
	private readonly List<string> _labels = [];

	private readonly List<(Level Level, int EventId, string Text)> _records = [];

	private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

	public string Labels
	{
		get
		{
			lock (_labels)
			{
				return string.Join(separator: ", ", _labels);
			}
		}
	}

	/// <summary>All records with their parameters, as a sink would write them.</summary>
	public (Level Level, int EventId, string Text)[] Records
	{
		get
		{
			lock (_labels)
			{
				return [.. _records];
			}
		}
	}

#region Interface ILogController

	public ValueTask Log(Level level, string? message, DataModelValue arguments)
	{
		Change(() => _labels.Add(message ?? string.Empty));

		return default;
	}

	public bool IsEnabled(Level level) => true;

#endregion

#region Interface ILogProvider

	public bool IsEnabled(Type source, Level level) => true;

	public ValueTask Write(Type source,
						   Level level,
						   int eventId,
						   string? message,
						   IEnumerable<LoggingParameter>? parameters = null)
	{
		var text = message + string.Concat((parameters ?? []).Select(parameter => $" {parameter.Name}={parameter.Value}"));

		Change(() => _records.Add((level, eventId, text)));

		return default;
	}

#endregion

	public Task WaitForLabel(string label, int count = 1) => WaitFor(() => _labels.Count(item => item == label) >= count);

	/// <summary>Completes when the last interpreter that changed its state waits: it has written everything before.</summary>
	public Task WaitForWaiting() => WaitFor(() => _records.FindLast(static record => record.EventId == 11004).Text?.Contains("'Waiting'") == true);

	public Task WaitForRecord(int eventId) => WaitFor(() => _records.Exists(record => record.EventId == eventId));

	private void Change(Action change)
	{
		lock (_labels)
		{
			change();
			_changed.SetResult();
			_changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		}
	}

	private async Task WaitFor(Func<bool> condition)
	{
		while (true)
		{
			Task changed;

			lock (_labels)
			{
				if (condition())
				{
					return;
				}

				changed = _changed.Task;
			}

			await changed;
		}
	}
}
