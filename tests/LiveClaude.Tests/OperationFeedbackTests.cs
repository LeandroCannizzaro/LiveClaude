using System.IO.Pipes;
using LiveClaude.Abstractions;
using LiveClaude.App.ViewModels;
using LiveClaude.Core.Config;
using LiveClaude.Core.Ipc;
using LiveClaude.Core.Model;
using LiveClaude.Core.Products;
using LiveClaude.Core.Supervision;
using Xunit;

namespace LiveClaude.Tests;

public sealed class OperationFeedbackTests
{
    [Fact]
    public void OperationStateIgnoresStaleGenerationsAndReleasesOnFailure()
    {
        var state = new OperationState();
        var gen1 = state.Begin("start", "a", "Start requested…");
        Assert.True(state.IsBusy);
        Assert.Equal(OperationStatus.Requested, state.Status);

        var gen2 = state.Begin("stop", "a", "Stopping…");
        Assert.NotEqual(gen1, gen2);

        // Stale generation must not mutate the newer command.
        state.Advance(gen1, OperationStatus.Running, "Starting…");
        state.Complete(gen1, "Done");
        state.Fail(gen1, "Old error");
        Assert.Equal("stop", state.OperationKind);
        Assert.Equal("Stopping…", state.Message);
        Assert.True(state.IsBusy);

        state.Fail(gen2, "Stop failed");
        Assert.False(state.IsBusy);
        Assert.True(state.HasError);
        Assert.Equal("Stop failed", state.Message);
    }

    [Fact]
    public void InstanceViewModelTracksStartStopRestartAndConnectionLoss()
    {
        var snapshot = new InstanceSnapshot
        {
            Id = "inst-1",
            Name = "alpha",
            ProductId = ProductIds.Claude,
            ProductDisplayName = "Claude Code",
            State = InstanceState.Stopped
        };
        var vm = new InstanceViewModel(snapshot, new SessionConfig { Id = "inst-1", Name = "alpha" });

        Assert.True(vm.CanStart);
        Assert.False(vm.CanStop);

        // Start requested -> Starting -> Running
        var startGen = vm.Operation.Begin("start", vm.Id, "Start requested…");
        Assert.False(vm.CanStart);
        Assert.False(vm.CanStop);
        Assert.False(vm.CanRestart);
        Assert.Equal("Start requested…", vm.StateText);

        vm.Operation.Advance(startGen, OperationStatus.Running, "Starting…");
        Assert.Equal("Starting…", vm.StateText);

        vm.Update(new InstanceSnapshot
        {
            Id = "inst-1",
            Name = "alpha",
            ProductId = ProductIds.Claude,
            State = InstanceState.Running
        }, vm.Config);

        Assert.False(vm.IsOperationInProgress);
        Assert.Equal("Running", vm.StateText);
        Assert.True(vm.CanStop);

        // Connection loss during an in-flight stop releases controls and surfaces error
        vm.Operation.Begin("stop", vm.Id, "Stopping…");
        Assert.False(vm.CanStop);
        vm.OnConnectionLost();
        Assert.False(vm.IsOperationInProgress);
        Assert.True(vm.Operation.HasError);
        Assert.True(vm.CanStop);
        Assert.True(vm.ShowLogsAction);
    }

    [Fact]
    public void InstanceViewModelFollowsCliProgressDeterminateAndIndeterminate()
    {
        var vm = new InstanceViewModel(
            new InstanceSnapshot
            {
                Id = "inst-1",
                Name = "alpha",
                ProductId = ProductIds.Claude,
                State = InstanceState.Starting
            },
            new SessionConfig { Id = "inst-1", Name = "alpha" });

        // Unknown total -> indeterminate
        vm.ApplyCliProgress(new CliInstallProgress(
            ProductIds.Claude,
            "Claude Code",
            "2.1.0",
            CliInstallPhase.Downloading,
            "Downloading Claude Code CLI 2.1.0 (1.5 MB)…",
            BytesReceived: 1500_000,
            TotalBytes: null));

        Assert.True(vm.IsProgressIndeterminate);
        Assert.Null(vm.OperationProgressPercent);
        Assert.Contains("1.5 MB", vm.StateText);

        // Known total -> percentage
        vm.ApplyCliProgress(new CliInstallProgress(
            ProductIds.Claude,
            "Claude Code",
            "2.1.0",
            CliInstallPhase.Downloading,
            "Downloading Claude Code CLI 2.1.0 (5.0 MB / 10.0 MB)…",
            BytesReceived: 5_000_000,
            TotalBytes: 10_000_000));

        Assert.False(vm.IsProgressIndeterminate);
        Assert.Equal(50.0, vm.OperationProgressPercent);

        // Different provider is ignored
        vm.ApplyCliProgress(new CliInstallProgress(
            ProductIds.Codex,
            "Codex",
            "1.0.0",
            CliInstallPhase.Downloading,
            "Downloading Codex…",
            BytesReceived: 100,
            TotalBytes: 1000));

        Assert.Equal(50.0, vm.OperationProgressPercent);
    }

    [Fact]
    public async Task ConcurrentRelayCommandDoesNotBlockOtherRows()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new List<string>();
        var cmd = new RelayCommand(async p =>
        {
            started.Add((string)p!);
            await gate.Task;
        }, allowConcurrent: true);

        Assert.True(cmd.CanExecute("a"));
        cmd.Execute("a");
        Assert.True(cmd.CanExecute("b"));
        cmd.Execute("b");

        Assert.Equal(["a", "b"], started);
        gate.SetResult();
        await Task.CompletedTask;
    }

    [Fact]
    public async Task LocalSupervisorApiForwardsCliProgress()
    {
        var root = Directory.CreateTempSubdirectory("liveclaude-cli-progress-");
        try
        {
            var store = new ConfigStore(Path.Combine(root.FullName, "config.json"));
            await using var supervisor = new Supervisor(store);
            await using var api = new LocalSupervisorApi(supervisor);

            CliInstallProgress? received = null;
            api.CliInstallProgress += p => received = p;

            // Trigger a real EnsureAvailableAsync failure/resolve on an unsupported or external path
            // or verify the event wiring directly through Supervisor.
            var progress = new CliInstallProgress(
                ProductIds.Claude,
                "Claude Code",
                "2.1.0",
                CliInstallPhase.VerifyingChecksum,
                "Verifying checksum…");

            var method = typeof(Supervisor).GetMethod(
                "OnManagedCliProgress",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.NotNull(method);
            method!.Invoke(supervisor, [progress]);

            Assert.Equal(progress, received);
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public async Task IpcServerAndClientDeliverCliInstallProgress()
    {
        var root = Directory.CreateTempSubdirectory("liveclaude-ipc-progress-");
        var endpoint = new TestLoopbackIpcEndpointFactory();
        try
        {
            var store = new ConfigStore(Path.Combine(root.FullName, "config.json"));
            await using var supervisor = new Supervisor(store);
            await using var server = new IpcServer(supervisor, endpoint: endpoint);
            server.Start();

            await using var client = new IpcSupervisorClient(endpoint);
            Assert.True(await client.TryConnectAsync(TimeSpan.FromSeconds(5)));
            await client.GetStatusAsync();

            var tcs = new TaskCompletionSource<CliInstallProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
            client.CliInstallProgress += p => tcs.TrySetResult(p);

            var expected = new CliInstallProgress(
                ProductIds.Claude,
                "Claude Code",
                "2.1.0",
                CliInstallPhase.Downloading,
                "Downloading Claude Code CLI 2.1.0 (2.0 MB / 4.0 MB)…",
                BytesReceived: 2_000_000,
                TotalBytes: 4_000_000,
                IsResumed: true);

            var method = typeof(Supervisor).GetMethod(
                "OnManagedCliProgress",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            method!.Invoke(supervisor, [expected]);

            var actual = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(expected, actual);
        }
        finally
        {
            root.Delete(true);
        }
    }

    private sealed class TestLoopbackIpcEndpointFactory : IIpcEndpointFactory
    {
        private readonly string _pipeName = "lc-" + Guid.NewGuid().ToString("N")[..8];

        public string EndpointDescription => _pipeName;

        public Task<bool> IsServedAsync(TimeSpan timeout, CancellationToken ct) => Task.FromResult(false);

        public IIpcListener Listen() => new PipeListener(_pipeName);

        public async Task<Stream> ConnectAsync(TimeSpan timeout, CancellationToken ct)
        {
            var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(timeout);
            await client.ConnectAsync(linked.Token).ConfigureAwait(false);
            return client;
        }

        private sealed class PipeListener(string pipeName) : IIpcListener
        {
            private readonly List<NamedPipeServerStream> _streams = new();

            public async Task<IIpcConnection> AcceptAsync(CancellationToken ct)
            {
                var server = new NamedPipeServerStream(
                    pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);
                _streams.Add(server);
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                return new PipeConnection(server);
            }

            public void Dispose()
            {
                foreach (var s in _streams)
                    s.Dispose();
            }
        }

        private sealed class PipeConnection(NamedPipeServerStream stream) : IIpcConnection
        {
            public Stream Stream => stream;
            public bool IsConnected => stream.IsConnected;
            public void Dispose() => stream.Dispose();
        }
    }
}
