using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using LiveClaude.Abstractions;
using LiveClaude.Core.Model;
using LiveClaude.Core.Products;
using Microsoft.Extensions.Logging;

[assembly: LiveClaudeProduct(typeof(LiveClaude.Product.Codex.CodexAgentProduct))]

namespace LiveClaude.Product.Codex;

public sealed class CodexAgentProduct : IAgentProduct, IAgentAuth, IProductReadiness, ISessionProvisioning, IInteractiveAgentProduct
{
    private static readonly string[] RequiredFlags = ["--listen", "--ws-auth", "--ws-token-file"];

    public string Id => ProductIds.Codex;
    public string DisplayName => "OpenAI Codex";
    public bool SupportsEnvironments => false;
    public bool SupportsWorktrees => true;
    public bool SupportsInteractiveLogin => true;

    public string? ResolveExecutable(AppConfig appConfig) =>
        ManagedCli.Resolve(Id, appConfig.Products.Codex,
            path => CodexLocator.Find(path).Select(i => i.Path).FirstOrDefault());

    public IReadOnlyList<DiscoveredCli> ListInstalls(AppConfig appConfig) =>
        ManagedCli.List(Id, CodexLocator.Find(appConfig.Products.Codex.Path)
            .Select(i => new DiscoveredCli(i.Path, ReadProbe(i.Path, ["--version"])?.StandardOutput.Trim(), i.Source)));

    public string? Validate(SessionConfig session, AppConfig appConfig)
    {
        var options = session.Codex;
        if (!options.UseNativeRemoteControl && (options.Port is < 1024 or > 65535))
            return "Codex requires a port between 1024 and 65535.";
        if (!string.IsNullOrWhiteSpace(session.ExtraArgs))
            return "Use the Codex settings instead of extra server arguments.";
        if (session.Environment.Keys.Any(IsCredentialVariable))
            return "Configure Codex credentials in the supervisor account or its environment, outside the session file.";
        if (!IsOption(options.Effort, ["minimal", "low", "medium", "high", "xhigh", "max"]) ||
            !IsOption(options.SandboxMode, ["read-only", "workspace-write"]) ||
            !IsOption(options.WindowsSandbox, ["elevated", "unelevated"]) ||
            !IsOption(options.ApprovalPolicy, ["untrusted", "on-request", "never"]))
            return "Check the Codex effort, sandbox and approval policy.";
        if (options.ExtraDirectories.Any(dir => !Path.IsPathFullyQualified(dir) || !Directory.Exists(dir)))
            return "Codex additional directories must be existing absolute directories.";
        if (options.ExtraDirectories.Count > 0 && options.SandboxMode != "workspace-write")
            return "Select the workspace-write sandbox to configure additional writable directories.";
        if (!options.UseNativeRemoteControl && options.ThreadId.Length > 0 && !Guid.TryParse(options.ThreadId, out _))
            return "The Codex conversation ID must be a UUID.";
        return null;
    }

    public void PrepareSession(SessionConfig session, SessionConfig? previous, string configDirectory)
    {
        if (session.Codex.UseNativeRemoteControl)
            return;

        var savedToken = previous is { ProductId: ProductIds.Codex } ? previous.Codex.TokenFile : "";
        session.Codex.TokenFile = Path.IsPathFullyQualified(savedToken) && File.Exists(savedToken)
            ? savedToken
            : CodexTransportToken.GetOrCreate(configDirectory, session.Id);
    }

    public async Task EnsureReadyAsync(SessionConfig session, AppConfig appConfig, ILogger logger, CancellationToken cancellationToken = default)
    {
        var executable = ResolveExecutable(appConfig)
            ?? throw new ProductStartException("Install the Codex CLI or set the executable path in Products.");
        if (session.Codex.UseNativeRemoteControl)
        {
            var remoteHelp = await ProbeAsync(executable, ["remote-control", "--help"], cancellationToken).ConfigureAwait(false);
            if (!remoteHelp.Success || !remoteHelp.StandardOutput.Contains("--no-daemon", StringComparison.Ordinal))
                throw new CliCompatibilityException("Update the Codex CLI to a version that supports foreground remote control.");

            var login = await ProbeAsync(executable, ["login", "status"], cancellationToken, session).ConfigureAwait(false);
            if (GetStatus(login) == AgentAuthStatus.SignedOut ||
                login.Combined.Contains("using an API key", StringComparison.OrdinalIgnoreCase))
                throw new ProductStartException("Sign in to the Codex CLI with ChatGPT as the supervisor account.", OutputSignal.LoginRequired);
            return;
        }

        var help = await ProbeAsync(executable, ["app-server", "--help"], cancellationToken).ConfigureAwait(false);
        if (!help.Success || RequiredFlags.Any(flag => !help.Combined.Contains(flag, StringComparison.Ordinal)))
            throw new CliCompatibilityException("This Codex CLI does not support authenticated app-server connections. Update the CLI.");

        if (!Path.IsPathFullyQualified(session.Codex.TokenFile) || !File.Exists(session.Codex.TokenFile))
            throw new ProductStartException("Save this Codex session to generate its transport token file.");
        await ReadTokenAsync(session.Codex.TokenFile, cancellationToken).ConfigureAwait(false);

        var auth = await ProbeAsync(executable, ["login", "status"], cancellationToken, session).ConfigureAwait(false);
        if (GetStatus(auth) == AgentAuthStatus.SignedOut)
            throw new ProductStartException("Sign in to Codex as the account running the supervisor, then start this session again.", OutputSignal.LoginRequired);

        // Test an exclusive bind before launch so readiness cannot attach to an existing listener.
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        socket.ExclusiveAddressUse = true;
        try
        {
            socket.Bind(new IPEndPoint(IPAddress.Loopback, session.Codex.Port));
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse)
        {
            throw new ProductStartException($"Codex port {session.Codex.Port} is in use. Choose a different port for this session.");
        }
    }

    public LaunchPlan BuildLaunch(SessionConfig session, AppConfig appConfig, LaunchContext context)
    {
        var options = session.Codex;
        var args = new List<string>();
        AddSessionDefaults(args, options);
        if (options.UseNativeRemoteControl)
        {
            if (!string.IsNullOrWhiteSpace(session.Directory))
                args.AddRange(["--cd", ProjectDirectory(session)]);
            args.AddRange(["remote-control", "--no-daemon"]);
        }
        else
            args.AddRange(["app-server", "--listen", options.Endpoint, "--ws-auth", "capability-token",
                "--ws-token-file", options.TokenFile]);

        // Both server commands inherit the process cwd. A remote thread can supply its own cwd.
        return new LaunchPlan(ResolveExecutable(appConfig) ?? "codex", args, ProjectDirectory(session), session.Environment);
    }

    public LaunchPlan BuildInteractiveLaunch(SessionConfig session, AppConfig appConfig)
    {
        var directory = ProjectDirectory(session);
        var args = new List<string> { "--cd", directory };
        AddSessionDefaults(args, session.Codex);
        if (session.Codex.UseLocalWorktree)
            args.Add("--worktree");

        return new LaunchPlan(ResolveExecutable(appConfig) ?? "codex", args, directory, session.Environment);
    }

    private static string ProjectDirectory(SessionConfig session) =>
        string.IsNullOrWhiteSpace(session.Directory) ? "" : Path.GetFullPath(session.Directory);

    private static void AddSessionDefaults(List<string> args, CodexSessionOptions options)
    {
        AddConfig(args, "model", options.Model);
        AddConfig(args, "model_reasoning_effort", options.Effort);
        AddConfig(args, "sandbox_mode", options.SandboxMode);
        if (OperatingSystem.IsWindows())
            AddConfig(args, "windows.sandbox", options.WindowsSandbox);
        AddConfig(args, "approval_policy", options.ApprovalPolicy);
        if (options.ExtraDirectories.Count > 0)
        {
            var roots = string.Join(", ", options.ExtraDirectories.Select(QuoteTomlString));
            args.AddRange(["-c", $"sandbox_workspace_write.writable_roots=[{roots}]"]);
        }
    }

    public bool UsesReadinessProbe(SessionConfig session) => !session.Codex.UseNativeRemoteControl;

    public async Task WaitUntilReadyAsync(SessionConfig session, CancellationToken cancellationToken)
    {
        var options = session.Codex;
        var token = await ReadTokenAsync(options.TokenFile, cancellationToken).ConfigureAwait(false);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            while (true)
            {
                using var socket = new ClientWebSocket();
                socket.Options.Proxy = null;
                socket.Options.SetRequestHeader("Authorization", $"Bearer {token}");
                try
                {
                    await socket.ConnectAsync(new Uri(options.Endpoint), budget.Token).ConfigureAwait(false);
                }
                catch (WebSocketException)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(300), budget.Token).ConfigureAwait(false);
                    continue;
                }

                // The upgrade already confirmed readiness. Send a closing frame so Codex
                // does not record an abrupt client disconnect on every launch.
                using var close = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                close.CancelAfter(TimeSpan.FromMilliseconds(500));
                try
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", close.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is WebSocketException ||
                                           ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
                {
                    // Closing is best effort after a successful authenticated upgrade.
                }

                return;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Codex did not accept an authenticated connection. Check the port, token file and CLI compatibility.");
        }
    }

    public AgentAuthState GetAuthState(AppConfig appConfig)
    {
        var executable = ResolveExecutable(appConfig);
        var status = executable is null ? AgentAuthStatus.Unknown : GetStatus(ReadProbe(executable, ["login", "status"]));
        return new AgentAuthState(status, status == AgentAuthStatus.SignedOut ? "Sign in to the Codex CLI." : null);
    }

    public LaunchPlan? BuildLoginLaunch(AppConfig appConfig, string workingDirectory)
    {
        var executable = ResolveExecutable(appConfig);
        if (executable is null)
            return null;

        return new LaunchPlan(executable, appConfig.Products.Codex.DeviceLogin ? ["login", "--device-auth"] : ["login"],
            Directory.Exists(workingDirectory) ? workingDirectory : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            new Dictionary<string, string>());
    }

    public IOutputInterpreter CreateOutputInterpreter() => new CodexOutputInterpreter();

    private static bool IsOption(string value, string[] allowed) => value.Length == 0 || allowed.Contains(value);

    private static bool IsCredentialVariable(string name) =>
        name.Contains("TOKEN", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("API_KEY", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("SECRET", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("PASSWORD", StringComparison.OrdinalIgnoreCase);

    private static void AddConfig(List<string> args, string name, string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            args.AddRange(["-c", $"{name}={QuoteTomlString(value)}"]);
    }

    private static string QuoteTomlString(string value)
    {
        var result = new StringBuilder(value.Length + 2).Append('"');
        foreach (var character in value)
        {
            if (character is '"' or '\\')
                result.Append('\\').Append(character);
            else if (character is < ' ' or '\u007f')
                result.Append("\\u").Append(((int)character).ToString("X4", CultureInfo.InvariantCulture));
            else
                result.Append(character);
        }

        return result.Append('"').ToString();
    }

    private static async Task<string> ReadTokenAsync(string path, CancellationToken cancellationToken)
    {
        string token;
        try
        {
            using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: false);
            var buffer = new char[1025];
            var count = await reader.ReadBlockAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            token = new string(buffer, 0, count).Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ProductStartException("The Codex transport token file is unreadable by the supervisor account.");
        }

        if (token.Length is < 32 or > 1024 || token.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_'))
            throw new ProductStartException("Use a randomly generated Codex transport token of at least 32 URL-safe characters.");
        return token;
    }

    private static AgentAuthStatus GetStatus(ProcessResult? result) =>
        result is { Success: true } ? AgentAuthStatus.SignedIn :
        result?.Combined.Contains("not logged in", StringComparison.OrdinalIgnoreCase) == true
            ? AgentAuthStatus.SignedOut
            : AgentAuthStatus.Unknown;

    private static ProcessResult? ReadProbe(string executable, string[] args)
    {
        try
        {
            return ProbeAsync(executable, args, CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException)
        {
            return null;
        }
    }

    private static async Task<ProcessResult> ProbeAsync(string executable, string[] args, CancellationToken cancellationToken,
        SessionConfig? session = null)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            return await ProcessRunner.RunAsync(executable, args, session?.Directory, budget.Token, session?.Environment).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Codex did not respond to a CLI capability or login check.");
        }
    }
}
