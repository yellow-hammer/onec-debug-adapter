using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.VisualStudio.Shared.VSCodeDebugProtocol;
using Microsoft.VisualStudio.Shared.VSCodeDebugProtocol.Messages;
using Onec.DebugAdapter.DebugProtocol;
using Onec.DebugAdapter.DebugServer;
using Onec.DebugAdapter.Services;
using Onec.DebugAdapter.V8;
using Xunit;

namespace Onec.DebugAdapter.Tests
{
    public class DisconnectTests
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task СерверСамЗакрываетСеансTcpПослеDisconnect(bool persistent)
        {
            using var host = Program.BuildHost(["--debug", "true", "--persistent", persistent.ToString()]);
            var service = Assert.IsType<TcpDebugAdapterService>(Assert.Single(host.Services.GetServices<IHostedService>()));
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            using var stop = new CancellationTokenSource();
            var serving = service.AcceptSessions(listener, stop.Token);
            try
            {
                var endpoint = (IPEndPoint)listener.LocalEndpoint;
                await CheckSession(endpoint);
                if (persistent)
                {
                    // Сначала обычное переподключение, затем обрыв без disconnect.
                    await CheckSession(endpoint);
                    using (var dropped = new TcpClient())
                        await dropped.ConnectAsync(endpoint).WaitAsync(Timeout);
                    await CheckSession(endpoint);
                    Assert.False(serving.IsCompleted);

                    // При остановке хоста клиент держит соединение открытым и ничего не отправляет.
                    await CheckSession(endpoint, stop);
                }
                else
                {
                    await serving.WaitAsync(Timeout);
                }
            }
            finally
            {
                stop.Cancel();
                try { await serving.WaitAsync(Timeout); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            }
        }

        private static async Task CheckSession(IPEndPoint endpoint, CancellationTokenSource? stopHost = null)
        {
            using var client = new TcpClient();
            await client.ConnectAsync(endpoint).WaitAsync(Timeout);
            using var stream = client.GetStream();
            var protocol = new DebugProtocolHost(stream, stream);
            protocol.Run();
            try
            {
                await Task.Run(() => protocol.SendRequestSync(new InitializeRequest("1c-platform-tools"))).WaitAsync(Timeout);
                if (stopHost == null)
                    await Task.Run(() => protocol.SendRequestSync(new DisconnectRequest())).WaitAsync(Timeout);
                else
                    await stopHost.CancelAsync().WaitAsync(Timeout);

                Assert.True(await Task.Run(() => protocol.WaitForReader((int)Timeout.TotalMilliseconds)),
                    "Сервер не закрыл соединение");
            }
            finally
            {
                protocol.Stop();
            }
        }

        [Theory]
        [InlineData("success")]
        [InlineData("error")]
        [InlineData("timeout")]
        public async Task ПослеОтветаНаDisconnectВходнойКаналМожноОставитьОткрытым(string outcome)
        {
            using var toAdapter = new AnonymousPipeServerStream(PipeDirection.Out);
            using var fromAdapter = new AnonymousPipeServerStream(PipeDirection.In);
            using var input = new AnonymousPipeClientStream(PipeDirection.In, toAdapter.ClientSafePipeHandle);
            using var output = new AnonymousPipeClientStream(PipeDirection.Out, fromAdapter.ClientSafePipeHandle);
            var server = new DelayedServer();
            using var adapter = CreateAdapter(server);
            var run = adapter.Run(input, output);
            var host = new DebugProtocolHost(toAdapter, fromAdapter);
            host.Run();
            try
            {
                await Task.Run(() => host.SendRequestSync(new InitializeRequest("1c-platform-tools"))).WaitAsync(Timeout);
                var attach = new AttachRequest();
                attach.Args.ConfigurationProperties = new()
                {
                    ["request"] = "attach",
                    ["connectionString"] = "/Ftest",
                    ["debugServerHost"] = "localhost"
                };
                await Task.Run(() => host.SendRequestSync(attach)).WaitAsync(Timeout);

                var disconnect = Task.Run(() => host.SendRequestSync(new DisconnectRequest()));
                await server.Detaching.Task.WaitAsync(Timeout);
                Assert.False(disconnect.IsCompleted);
                if (outcome == "success")
                {
                    server.Result.SetResult(new RdbgDetachDebugUiResponse());
                    await disconnect.WaitAsync(Timeout);
                }
                else
                {
                    if (outcome == "error")
                        server.Result.SetException(new InvalidOperationException("Отказ сервера 1С"));
                    var error = await Assert.ThrowsAsync<ProtocolException>(() => disconnect.WaitAsync(Timeout));
                    if (outcome == "timeout")
                        Assert.Contains("не удалось дождаться", error.Message, StringComparison.OrdinalIgnoreCase);
                }

                // Клиент всё ещё держит stdin открытым и ждёт завершения адаптера.
                await run.WaitAsync(Timeout);
                Assert.Equal(1, server.DetachCount);
            }
            finally
            {
                server.Result.TrySetCanceled();
                host.Stop();
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ПриОтключенииДостаточноОтветаНаКомандуЗавершенияКлиента(bool terminateFirst)
        {
            using var toAdapter = new AnonymousPipeServerStream(PipeDirection.Out);
            using var fromAdapter = new AnonymousPipeServerStream(PipeDirection.In);
            using var input = new AnonymousPipeClientStream(PipeDirection.In, toAdapter.ClientSafePipeHandle);
            using var output = new AnonymousPipeClientStream(PipeDirection.Out, fromAdapter.ClientSafePipeHandle);
            var server = new DelayedServer();
            var configuration = new FakeDebugConfiguration(string.Empty, []) { OwnsDebugServer = false };
            using var client = new SlowClient(configuration);
            using var adapter = CreateAdapter(server, configuration, client);
            var run = adapter.Run(input, output);
            var host = new DebugProtocolHost(toAdapter, fromAdapter);
            host.Run();
            try
            {
                await Task.Run(() => host.SendRequestSync(new InitializeRequest("1c-platform-tools"))).WaitAsync(Timeout);
                await Task.Run(() => host.SendRequestSync(new LaunchRequest())).WaitAsync(Timeout);
                if (terminateFirst)
                    await Task.Run(() => host.SendRequestSync(new TerminateRequest())).WaitAsync(Timeout);

                var disconnect = Task.Run(() => host.SendRequestSync(new DisconnectRequest()));
                await server.Terminating.Task.WaitAsync(Timeout);
                Assert.False(server.Detaching.Task.IsCompleted);
                server.Accepted.SetResult();
                await server.Detaching.Task.WaitAsync(Timeout);

                // Сервер отвечает за 650 мс. Ожидание выхода клиента ещё на секунду исчерпало бы общий срок.
                await Task.Delay(650);
                server.Result.SetResult(new RdbgDetachDebugUiResponse());
                await disconnect.WaitAsync(Timeout);
                await run.WaitAsync(Timeout);
                Assert.Equal(1, server.TerminateCount);
                Assert.Equal(1, server.DetachCount);
            }
            finally
            {
                server.Accepted.TrySetCanceled();
                server.Result.TrySetCanceled();
                host.Stop();
            }
        }

        private sealed class SlowClient(IDebugConfiguration configuration) : DebuggeeProcess(configuration)
        {
            public override void Run() { }
            public override Task<bool> WaitForExit(TimeSpan timeout) => new TaskCompletionSource<bool>().Task;
        }

        private static V8DebugAdapter CreateAdapter(DelayedServer server, IDebugConfiguration? configuration = null,
            DebuggeeProcess? client = null)
        {
            configuration ??= new DebugConfiguration();
            var metadata = new UnusedMetadata();
            var listener = new FakeDebugServerListener();
            var targets = new FakeDebugTargetsManager { ClientTargets = [new DebugTargetId { Id = "client" }] };
            var measure = new MeasureManager(configuration, server, listener, metadata);
            return new V8DebugAdapter(configuration, metadata, server, listener, targets,
                new StoppingManager(configuration, metadata, server, listener, targets),
                measure, new DebugAdapterExtender(targets, listener, measure),
                client ?? new DebuggeeProcess(configuration), new DebugServerProcess(configuration));
        }

        private sealed class DelayedServer : FakeDebugServerClient
        {
            public TaskCompletionSource Terminating { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource Accepted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public int TerminateCount { get; private set; }

            public override Task Terminate(RdbgTerminateRequest request, CancellationToken cancellationToken = default)
            {
                TerminateCount++;
                Terminating.TrySetResult();
                return Accepted.Task.WaitAsync(cancellationToken);
            }

            public TaskCompletionSource Detaching { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource<RdbgDetachDebugUiResponse?> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public int DetachCount { get; private set; }

            public override Task Test(CancellationToken cancellationToken = default) => Task.CompletedTask;

            public override Task<RdbgAttachDebugUiResponse?> AttachDebugUI(
                RdbgAttachDebugUiRequest request, CancellationToken cancellationToken = default)
                => Task.FromResult<RdbgAttachDebugUiResponse?>(new() { Result = AttachDebugUiResult.Registered });

            public override Task<RdbgDetachDebugUiResponse?> DetachDebugUI(
                RdbgDetachDebugUiRequest request, CancellationToken cancellationToken = default)
            {
                DetachCount++;
                Detaching.TrySetResult();
                return Result.Task.WaitAsync(cancellationToken);
            }
        }
    }
}
