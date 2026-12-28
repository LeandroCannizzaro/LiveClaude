using LiveClaude.Core.Config;
using LiveClaude.Core.Ipc;
using LiveClaude.Core.Supervision;

namespace LiveClaude.Cli.Cli;

/// <summary>
/// Connects to a running LiveClaude supervisor over IPC, or hosts one in-process when requested or
/// when running the interactive TUI without a background service.
/// </summary>
public sealed class SupervisorConnection : IAsyncDisposable
{
    private Supervisor? _localSupervisor;

    private SupervisorConnection(ISupervisorApi api, Supervisor? localSupervisor, bool isRemote)
    {
        Api = api;
        _localSupervisor = localSupervisor;
        IsRemote = isRemote;
    }

    public ISupervisorApi Api { get; }
    public bool IsRemote { get; }

    public static async Task<SupervisorConnection> ConnectAsync(bool allowInProcess, bool forceInProcess = false, CancellationToken ct = default)
    {
        if (!forceInProcess)
        {
            var ipc = new IpcSupervisorClient();
            if (await ipc.TryConnectAsync(TimeSpan.FromMilliseconds(800), ct).ConfigureAwait(false))
                return new SupervisorConnection(ipc, null, isRemote: true);

            await ipc.DisposeAsync().ConfigureAwait(false);
        }

        if (!allowInProcess)
        {
            throw new InvalidOperationException(
                "No running LiveClaude supervisor was found. Start the service/task ('LiveClaude.Cli host start') or pass --in-process.");
        }

        var store = new ConfigStore();
        var supervisor = new Supervisor(store, host: "cli");
        await supervisor.StartAsync(ct).ConfigureAwait(false);
        return new SupervisorConnection(new LocalSupervisorApi(supervisor), supervisor, isRemote: false);
    }

    public async ValueTask DisposeAsync()
    {
        await Api.DisposeAsync().ConfigureAwait(false);
        if (_localSupervisor is not null)
        {
            await _localSupervisor.DisposeAsync().ConfigureAwait(false);
            _localSupervisor = null;
        }
    }
}
