using System.IO.Pipes;
using System.Threading.Channels;
using Microsoft.VisualStudio.Shared.VSCodeDebugProtocol;
using Microsoft.VisualStudio.Shared.VSCodeDebugProtocol.Messages;
using Onec.DebugAdapter.DebugProtocol;
using Onec.DebugAdapter.DebugServer;
using Onec.DebugAdapter.Services;
using Onec.DebugAdapter.V8;
using RestSharp;
using Xunit;

namespace Onec.DebugAdapter.Tests
{
    /// <summary>
    /// Ответы на запросы настоящего DAP-клиента через канал ввода-вывода адаптера.
    /// </summary>
    public class DebugProtocolRequestTests : IDisposable
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

        private readonly AnonymousPipeServerStream _toAdapter = new(PipeDirection.Out);
        private readonly AnonymousPipeServerStream _fromAdapter = new(PipeDirection.In);
        private readonly AnonymousPipeClientStream _adapterInput;
        private readonly AnonymousPipeClientStream _adapterOutput;
        private readonly Task _adapterRun;
        private readonly DebugProtocolHost _host;
        private readonly FakeDebugServerListener _listener = new();
        private readonly MetadataProvider _metadata;
        private readonly StoppingManager _stopping;
        private readonly Channel<StoppedEvent> _stops = Channel.CreateUnbounded<StoppedEvent>();

        public DebugProtocolRequestTests()
        {
            _adapterInput = new(PipeDirection.In, _toAdapter.ClientSafePipeHandle);
            _adapterOutput = new(PipeDirection.Out, _fromAdapter.ClientSafePipeHandle);

            var configuration = new FakeDebugConfiguration(Path.Combine(AppContext.BaseDirectory, "fixtures", "designer"), []);
            _metadata = new MetadataProvider(configuration);
            var server = new FakeDebugServerClient
            {
                StepResponse = new() { Item = { new() { TargetId = new(), State = DbgTargetState.Worked } } }
            };
            var targets = new FakeDebugTargetsManager { Attached = true };
            var measure = new MeasureManager(configuration, server, _listener, _metadata);
            _stopping = new StoppingManager(configuration, _metadata, server, _listener, targets);
            var adapter = new V8DebugAdapter(
                configuration, _metadata, server, _listener, targets, _stopping,
                measure,
                new DebugAdapterExtender(targets, _listener, measure),
                new DebuggeeProcess(configuration),
                new DebugServerProcess(configuration));
            _adapterRun = adapter.Run(_adapterInput, _adapterOutput);
            _stopping.Run(adapter.Protocol, CancellationToken.None);

            _host = new DebugProtocolHost(_toAdapter, _fromAdapter);
            _host.EventReceived += (_, e) =>
            {
                if (e.Body is StoppedEvent stop)
                    _stops.Writer.TryWrite(stop);
            };
            _host.Run();
        }

        [Fact]
        public async Task ЗапросИсходникаКонсолиОтладкиНеОбрываетСессию()
        {
            var request = new SourceRequest(0) { Args = { Source = new Source { Path = "replinput" } } };

            await Assert.ThrowsAsync<ProtocolException>(() => Send(() => _host.SendRequestSync(request)));
            await AssertAlive();
        }

        [Fact]
        public async Task ПаузаНеОбрываетСессию()
        {
            await Assert.ThrowsAsync<ProtocolException>(() => Send(() => _host.SendRequestSync(new PauseRequest(1))));
            await AssertAlive();
        }

        [Theory]
        [InlineData("next")]
        [InlineData("stepIn")]
        [InlineData("stepOut")]
        public async Task ШагБезТочкиВозвращаетStepДажеПриStopByBP(string command)
        {
            await Send(() =>
            {
                switch (command)
                {
                    case "next": _host.SendRequestSync(new NextRequest(0)); break;
                    case "stepIn": _host.SendRequestSync(new StepInRequest(0)); break;
                    case "stepOut": _host.SendRequestSync(new StepOutRequest(0)); break;
                    default: throw new ArgumentOutOfRangeException(nameof(command));
                }
            });

            var info = StepStop();
            Assert.True(info.StopByBp);
            Assert.Equal(StoppedEvent.ReasonValue.Step, await StopReason(info));
            Assert.Equal(StoppedEvent.ReasonValue.Breakpoint, await StopReason(info));
        }

        [Fact]
        public async Task ШагДругогоПотокаИПродолжениеНеПодменяютПричинуОстанова()
        {
            await Send(() => _host.SendRequestSync(new NextRequest(1)));
            Assert.Equal(StoppedEvent.ReasonValue.Breakpoint, await StopReason(StepStop()));

            await Send(() => _host.SendRequestSync(new ContinueRequest(0)));
            Assert.Equal(StoppedEvent.ReasonValue.Breakpoint, await StopReason(StepStop()));
        }

        [Fact]
        public async Task ПриостановкаДругимПредметомНеСчитаетсяШагом()
        {
            var info = StepStop();
            info.SuspendedByOther = true;
            await Send(() => _host.SendRequestSync(new NextRequest(0)));
            Assert.Equal(StoppedEvent.ReasonValue.Breakpoint, await StopReason(info));
        }

        [Fact]
        public async Task ШагНаУстановленнуюТочкуОтличаетсяОтШагаПослеЕёСнятия()
        {
            await _metadata.FillMetadataCache(CancellationToken.None);
            var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "designer", "CommonModules",
                "ПростойОбщийМодуль", "Ext", "Module.bsl");
            var args = new SetBreakpointsArguments
            {
                Source = new Source { Path = path },
                Breakpoints = [new SourceBreakpoint { Line = 3 }]
            };
            var bp = Assert.Single((await _stopping.SetBreakpoints(args)).Breakpoints);
            Assert.True(bp.Verified);
            var info = StepStop();
            var frame = Assert.Single(info.CallStack);
            var (_, objectId, propertyId) = _metadata.ModuleInfoByPath(path);
            frame.ModuleId = new() { ObjectId = objectId, PropertyId = propertyId };
            Assert.Equal(4, bp.Line);
            frame.LineNo = 4;
            await Send(() => _host.SendRequestSync(new NextRequest(0)));
            Assert.Equal(StoppedEvent.ReasonValue.Breakpoint, await StopReason(info));

            var correction = new DbguiExtCmdInfoCorrectedBp();
            correction.BpWorkspace.Add(new ModuleBpInfoInternal
            {
                Id = frame.ModuleId,
                BpInfo = { new() { Line = 8, IsActive = true, ContinueExecution = false } }
            });
            _listener.RaiseCorrectedBreakpoints(new CorrectedBreakpointsArgs(correction));
            await Send(() => _host.SendRequestSync(new NextRequest(0)));
            Assert.Equal(StoppedEvent.ReasonValue.Step, await StopReason(info));
            frame.LineNo = 8;
            await Send(() => _host.SendRequestSync(new NextRequest(0)));
            Assert.Equal(StoppedEvent.ReasonValue.Breakpoint, await StopReason(info));

            args.Breakpoints = [];
            await _stopping.SetBreakpoints(args);
            await Send(() => _host.SendRequestSync(new NextRequest(0)));
            Assert.Equal(StoppedEvent.ReasonValue.Step, await StopReason(info));
        }

        private static DbguiExtCmdInfoCallStackFormed StepStop()
        {
            var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "platform", "8.5.4.2072", "step-over.xml");
            var response = new RestResponse(new RestRequest()) { RawBytes = File.ReadAllBytes(path) };
            var ping = new RequestSerializer().Deserialize<RdbgPingDebugUiResponse>(response);
            return Assert.IsType<DbguiExtCmdInfoCallStackFormed>(Assert.Single(ping!.Result));
        }

        private async Task<StoppedEvent.ReasonValue> StopReason(DbguiExtCmdInfoCallStackFormed info)
        {
            _listener.RaiseCallStackFormed(new CallStackFormedEventArgs(info));
            var stop = await _stops.Reader.ReadAsync().AsTask().WaitAsync(Timeout);
            return stop.Reason;
        }

        private async Task AssertAlive()
        {
            var response = await Send(() => _host.SendRequestSync(new InitializeRequest("1c-platform-tools")));

            Assert.True(response.SupportsTerminateRequest);
            Assert.False(_adapterRun.IsCompleted, "адаптер завершился");
        }

        /// <summary>Остановленный адаптер не отвечает: без предела ожидания тест бы завис.</summary>
        private static Task Send(Action send) => Task.Run(send).WaitAsync(Timeout);

        private static Task<T> Send<T>(Func<T> send) => Task.Run(send).WaitAsync(Timeout);

        public void Dispose()
        {
            _host.Stop();
            _toAdapter.Dispose();
            _adapterRun.Wait(Timeout);
            _fromAdapter.Dispose();
            _adapterInput.Dispose();
            _adapterOutput.Dispose();
        }
    }
}
