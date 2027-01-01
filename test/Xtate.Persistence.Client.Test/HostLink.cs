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
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Xtate.Persistence.Client.Test;

/// <summary>The network between a host and its servers, which the test breaks and watches.</summary>
internal sealed class HostLink(HttpMessageHandler servers) : DelegatingHandler(servers)
{
	private readonly HashSet<string> _answersToLose = [];

	private readonly List<string> _done = [];

	private bool _breakAfterLoss;

	private CancellationTokenSource _broken = new();

	private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

	private (string Request, TaskCompletionSource Reached, TaskCompletionSource Released)? _held;

	private bool _isBroken;

	/// <summary>The authorization header of the requests.</summary>
	public string? Authorization { get; private set; }

	/// <summary>From now on no request reaches a server, and no answer the host.</summary>
	public void Break()
	{
		lock (_done)
		{
			_isBroken = true;
		}

		_broken.Cancel();
	}

	public void Restore()
	{
		lock (_done)
		{
			_isBroken = false;
			_broken = new CancellationTokenSource();
		}
	}

	/// <summary>The next request like this is carried out, and its answer does not arrive.</summary>
	/// <param name="request">The method and the path.</param>
	/// <param name="thenBreak">Nothing else arrives after that either, as after <see cref="Break" />.</param>
	public void LoseAnswer(string request, bool thenBreak = false)
	{
		lock (_done)
		{
			_answersToLose.Add(request);
			_breakAfterLoss = thenBreak;
		}
	}

	/// <summary>The next request like this waits before it goes to the server.</summary>
	/// <param name="request">The method and the path.</param>
	/// <returns>Completes when the request waits; and what lets it go on.</returns>
	public (Task Reached, Action Release) Hold(string request)
	{
		var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

		lock (_done)
		{
			_held = (request, reached, released);
		}

		return (reached.Task, released.SetResult);
	}

	/// <summary>Completes when so many requests like this were answered.</summary>
	/// <param name="request">The method and the path.</param>
	/// <param name="count">How many.</param>
	public async Task WaitFor(string request, int count = 1)
	{
		while (true)
		{
			Task changed;

			lock (_done)
			{
				if (_done.Count(done => done == request) >= count)
				{
					return;
				}

				changed = _changed.Task;
			}

			await changed;
		}
	}

	protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
	{
		CancellationToken broken;
		TaskCompletionSource? held = null;
		var name = $"{request.Method} {request.RequestUri!.AbsolutePath}";
		Authorization = request.Headers.Authorization?.ToString();

		lock (_done)
		{
			if (_held is { } next && next.Request == name)
			{
				_held = null;
				held = next.Released;
				next.Reached.SetResult();
			}

			if (_isBroken)
			{
				throw new HttpRequestException("The link is broken.");
			}

			broken = _broken.Token;
		}

		using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token, broken);

		if (held is not null)
		{
			await held.Task.WaitAsync(token);
		}

		HttpResponseMessage response;

		try
		{
			response = await base.SendAsync(request, cancellation.Token);
		}
		catch (OperationCanceledException) when (broken.IsCancellationRequested)
		{
			throw new HttpRequestException("The link is broken.");
		}

		bool isLost;

		lock (_done)
		{
			_done.Add(name);
			isLost = _answersToLose.Remove(name);
			_isBroken |= isLost && _breakAfterLoss;
			_changed.SetResult();
			_changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		}

		if (isLost)
		{
			response.Dispose();

			throw new HttpRequestException("The answer is lost.");
		}

		return response;
	}
}
