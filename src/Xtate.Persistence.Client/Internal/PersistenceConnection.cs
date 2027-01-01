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
using System.Net.Http;
using Grpc.Core;
using Grpc.Net.Client;
using Xtate.IoC;
using Xtate.Logging;
using PersistenceClient = Xtate.Persistence.Protocol.Persistence.PersistenceClient;

namespace Xtate.Persistence.Client.Internal;

/// <summary>
///     The connection of this host to the persistence server. What the engine asks for is repeated for a few seconds and
///     fails then.
///     <para>The key of the host is in the header of each call and nowhere else.</para>
/// </summary>
[InstantiatedByIoC]
internal sealed class PersistenceConnection : IAsyncInitialization, IDisposable
{
	private const int AskRepeatedEventId = 35001;

	/// <summary>The longest tenant, and the longest partition a host names for itself.</summary>
	public const int MaxNameLength = 128;

	/// <summary>The header with the tenant of this host.</summary>
	private const string TenantIdHeader = @"tenant-id";

	/// <summary>The trailer with the address of the host that has the state machine.</summary>
	private const string OwnerAddressTrailer = @"owner-address";

	/// <summary>How long a request is repeated.</summary>
	private static readonly TimeSpan AskTime = TimeSpan.FromSeconds(10);

	private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

	/// <summary>Cancelled when the application is gone: nothing is sent any more.</summary>
	private readonly CancellationTokenSource _disposed = new();

	private readonly Metadata _headers = [];

	private readonly AsyncInit<PersistenceConnection> _init = new(static connection => connection.Open());

	private GrpcChannel? _channel;

	public required PersistenceClientOptions Options { private get; [SetByIoC] init; }

	/// <summary>
	///     What the calls go through; <see langword="null" />: the network. It gets the key: a handler that is registered
	///     must send it nowhere else.
	/// </summary>
	public required HttpMessageHandler? Handler { private get; [SetByIoC] init; }

	public required TimeProvider TimeProvider { private get; [SetByIoC] init; }

	public required ILogger<PersistenceConnection> Logger { private get; [SetByIoC] init; }

	public PersistenceClient Client { get; private set; } = null!;

	/// <summary>Cancelled when the application is gone.</summary>
	public CancellationToken DisposedToken => _disposed.Token;

#region Interface IAsyncInitialization

	/// <remarks>The container calls it each time somebody gets the connection.</remarks>
	public ValueTask InitializeAsync() => AsyncInit.For(this).Run(_init);

#endregion

#region Interface IDisposable

	public void Dispose()
	{
		// Cancelled, not disposed: a call that is under way still reads the token and ends as cancelled.
		_disposed.Cancel();
		_channel?.Dispose();
	}

#endregion

	public CallOptions Call(CancellationToken token) => new(_headers, cancellationToken: token);

	/// <summary>Has the server do something and returns the result.</summary>
	/// <param name="operation">What it is, for the log and the exceptions.</param>
	/// <param name="partition">The partition it is about, for the log and the exceptions.</param>
	/// <param name="send">One attempt.</param>
	/// <exception cref="StorageLockedException">This host may not use what the state machine keeps, or somebody else wrote.</exception>
	/// <exception cref="PersistenceException">The server did not do it.</exception>
	public async ValueTask<T> Ask<T>(string operation, string partition, Func<PersistenceAttempt, Task<T>> send)
	{
		var started = TimeProvider.GetTimestamp();

		while (true)
		{
			using (var attempt = new PersistenceAttempt(TimeProvider, _disposed.Token))
			{
				try
				{
					return await send(attempt).ConfigureAwait(false);
				}
				catch (RpcException ex) when (ex.StatusCode == StatusCode.FailedPrecondition)
				{
					var address = ex.Trailers.GetValue(OwnerAddressTrailer);

					throw new StorageLockedException(Res.Format(Resources.Exception_PartitionIsNotForThisHost, partition), address is not null ? new Uri(address) : null, ex);
				}
				catch (RpcException ex) when (ex.StatusCode == StatusCode.Aborted)
				{
					throw new StorageLockedException(Resources.Exception_CheckPointIsNotTheLastKnown, ex);
				}
				catch (Exception ex) when (ex is RpcException or OperationCanceledException || attempt.IsTimeOver)
				{
					// A call that lost its connection may end as cancelled too.
					_disposed.Token.ThrowIfCancellationRequested();

					if (!(attempt.IsTimeOver || MayPass(ex)) || TimeProvider.GetElapsedTime(started) + RetryDelay >= AskTime)
					{
						throw new PersistenceException(Res.Format(Resources.Exception_PersistenceDidNotAnswer, operation), ex);
					}

					await Logger.Write(
									Level.Debug, AskRepeatedEventId,
									$@"Persistence server did not carry out a request: it is repeated. Operation: [{operation:@operation}], Partition: [{partition:@partition}].",
									ex)
								.ConfigureAwait(false);
				}
			}

			await Task.Delay(RetryDelay, TimeProvider, _disposed.Token).ConfigureAwait(false);
		}
	}

	/// <summary>Reads the key once. A wrong address, key file or tenant fails the start of the host.</summary>
	private async ValueTask Open()
	{
		if (Options.Url is not { IsAbsoluteUri: true, UserInfo: "", Query: "", Fragment: "" } url || !(url.Scheme == Uri.UriSchemeHttps || (url.Scheme == Uri.UriSchemeHttp && url.IsLoopback)))
		{
			throw new InvalidOperationException(Resources.Exception_PersistenceUrlIsNotAllowed);
		}

#if NETFRAMEWORK
		if (Handler is null && url.Scheme != Uri.UriSchemeHttps)
		{
			throw new InvalidOperationException(Resources.Exception_PersistenceUrlNeedsHttps);
		}
#endif

		if (Options.KeyFile is { } keyFile)
		{
			// The settings may name an empty file name.
			var key = keyFile.Length > 0 ? await ReadKey(keyFile).ConfigureAwait(false) : string.Empty;

			// Checked here: the header would name a wrong value in its exception.
			if (!IsToken(key))
			{
				throw new InvalidOperationException(Res.Format(Resources.Exception_PersistenceKeyIsNotValid, keyFile));
			}

			_headers.Add(key: @"authorization", @"Bearer " + key);
		}

		if (Options.TenantId is { } tenantId)
		{
			if (!IsName(tenantId))
			{
				throw new InvalidOperationException(Res.Format(Resources.Exception_PersistenceTenantIsNotValid, MaxNameLength));
			}

			_headers.Add(TenantIdHeader, tenantId);
		}

		_channel = GrpcChannel.ForAddress(
			url, new GrpcChannelOptions
				 {
					 HttpHandler = Handler ?? CreateHandler(),
					 DisposeHttpClient = Handler is null,
					 MaxReceiveMessageSize = null
				 });

		Client = new PersistenceClient(_channel);
	}

	/// <summary>
	///     Whether changes may be sent before their check point. They hold a stream until then: when a connection has no more,
	///     another one is needed, and .NET Standard cannot ask for that.
	/// </summary>
#if NET || NETFRAMEWORK
	public static bool CanSendAhead => true;
#else
	public static bool CanSendAhead => false;
#endif

	/// <summary>Neither a redirect nor a proxy gets the key.</summary>
#if NET
	internal static SocketsHttpHandler CreateHandler() =>
		new() { AllowAutoRedirect = false, UseProxy = false, UseCookies = false, EnableMultipleHttp2Connections = true, PooledConnectionLifetime = TimeSpan.FromMinutes(5) };
#elif NETFRAMEWORK
	/// <remarks>The timeouts of its own would end a check point that is sent ahead; an attempt limits the time.</remarks>
	internal static WinHttpHandler CreateHandler() =>
		new()
		{
			AutomaticRedirection = false,
			WindowsProxyUsePolicy = WindowsProxyUsePolicy.DoNotUseProxy,
			CookieUsePolicy = CookieUsePolicy.IgnoreCookies,
			EnableMultipleHttp2Connections = true,
			SendTimeout = Timeout.InfiniteTimeSpan,
			ReceiveHeadersTimeout = Timeout.InfiniteTimeSpan,
			ReceiveDataTimeout = Timeout.InfiniteTimeSpan
		};
#else
	internal static HttpClientHandler CreateHandler() => new() { AllowAutoRedirect = false, UseProxy = false, UseCookies = false };
#endif

	private static async ValueTask<string> ReadKey(string keyFile)
	{
		using var reader = new StreamReader(keyFile);

		return (await reader.ReadToEndAsync().ConfigureAwait(false)).Trim();
	}

	public static bool IsName(string value) => IsToken(value) && value.Length <= MaxNameLength;

	private static bool IsToken(string value) => value.Length > 0 && value.All(static ch => ch is > ' ' and <= '~');

	/// <summary>The same may work when it is tried again.</summary>
	public static bool MayPass(Exception? exception) =>
		exception is OperationCanceledException or RpcException
												   {
													   StatusCode: StatusCode.Unavailable or StatusCode.DeadlineExceeded or StatusCode.Cancelled or StatusCode.ResourceExhausted or StatusCode.Internal
													   or StatusCode.Unknown
												   };
}
