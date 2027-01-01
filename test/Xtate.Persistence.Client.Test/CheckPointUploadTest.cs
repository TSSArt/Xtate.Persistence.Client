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
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Xtate.IoC;
using Xtate.Logging.DependencyInjection;
using Xtate.Persistence.Client.DependencyInjection;
using Xtate.Persistence.Client.Internal;
using Xtate.Persistence.Protocol;

namespace Xtate.Persistence.Client.Test;

[TestClass]
public class CheckPointUploadTest
{
	/// <summary>
	///     A server that refuses a check point does not read the rest of it: what is still sent is cancelled, and only the
	///     response has the reason.
	/// </summary>
	[TestMethod]
	[Timeout(30000)]
	public async Task ServerRefusesWhileTheCheckPointIsSent_TheRefusalIsTheResult()
	{
		using var server = new RefusingServer(new CutOffStream());
		await using var container = CreateContainer(server);
		var connection = await container.GetRequiredService<PersistenceConnection>();
		using var attempt = new PersistenceAttempt(TimeProvider.System, CancellationToken.None);
		using var upload = new CheckPointUpload(connection, new StorageId { Partition = "sm-root", Key = "ctx" });

		var writing = upload.Commit(ByteString.CopyFrom(new byte[16]), [], attempt);

		while (!upload.HasFailed)
		{
			await Task.Yield();
		}

		server.Refuse();

		var refusal = await Assert.ThrowsExactlyAsync<RpcException>(() => writing);
		Assert.AreEqual(StatusCode.Unauthenticated, refusal.StatusCode);
	}

	/// <summary>
	///     About one of 200 refused uploads over the real HTTP/2 client: the response is there, but the write that was under
	///     way never ends.
	/// </summary>
	[TestMethod]
	[Timeout(30000)]
	public async Task ServerRefusesAndTheWriteNeverEnds_TheRefusalIsTheResult()
	{
		using var server = new RefusingServer(new StuckStream());
		await using var container = CreateContainer(server);
		var connection = await container.GetRequiredService<PersistenceConnection>();
		using var attempt = new PersistenceAttempt(TimeProvider.System, CancellationToken.None);
		using var upload = new CheckPointUpload(connection, new StorageId { Partition = "sm-root", Key = "ctx" });

		server.Refuse();

		var refusal = await Assert.ThrowsExactlyAsync<RpcException>(() => upload.Commit(ByteString.CopyFrom(new byte[16]), [], attempt));
		Assert.AreEqual(StatusCode.Unauthenticated, refusal.StatusCode);
	}

	[TestMethod]
	[Timeout(30000)]
	public async Task ServerDoesNotAnswerAndTheWriteNeverEnds_TheTimeOfTheAttemptEndsTheCommit()
	{
		using var server = new RefusingServer(new StuckStream());
		await using var container = CreateContainer(server);
		var connection = await container.GetRequiredService<PersistenceConnection>();
		var clock = new ShiftedClock();
		using var attempt = new PersistenceAttempt(clock, CancellationToken.None);
		using var upload = new CheckPointUpload(connection, new StorageId { Partition = "sm-root", Key = "ctx" });

		var writing = upload.Commit(ByteString.CopyFrom(new byte[16]), [], attempt);
		clock.Advance(TimeSpan.FromMinutes(1));

		var timeout = await Assert.ThrowsExactlyAsync<RpcException>(() => writing);
		Assert.AreEqual(StatusCode.Cancelled, timeout.StatusCode);
		Assert.IsTrue(attempt.IsTimeOver);
	}

	private static Container CreateContainer(HttpMessageHandler server) =>
		Container.Create<LoggingModule>(services =>
										{
											services.AddConstant(new PersistenceClientOptions { Url = new Uri("http://127.0.0.1/") });
											services.AddConstant(server);
											services.AddConstant(TimeProvider.System);
											services.AddModule<PersistenceClientModule>();
										});

	/// <summary>Takes what is sent as <paramref name="upload" /> does, and gives its reason when the test says so.</summary>
	private sealed class RefusingServer(Stream upload) : HttpMessageHandler
	{
		private readonly TaskCompletionSource _refused = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public void Refuse() => _refused.SetResult();

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
		{
			_ = request.Content!.CopyToAsync(upload, token);
			await _refused.Task.WaitAsync(token);

			return new HttpResponseMessage(HttpStatusCode.OK)
				   {
					   Version = HttpVersion.Version20,
					   RequestMessage = request,
					   Content = new ByteArrayContent([]) { Headers = { ContentType = new MediaTypeHeaderValue("application/grpc") } },
					   Headers = { { "grpc-status", "16" } }
				   };
		}
	}

	private sealed class CutOffStream : MemoryStream
	{
		public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default) => ValueTask.FromException(new TaskCanceledException());
	}

	private sealed class StuckStream : MemoryStream
	{
		public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default) => new(new TaskCompletionSource().Task);
	}
}
