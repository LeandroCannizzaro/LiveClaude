using LiveClaude.Abstractions;
using LiveClaude.Core.Model;
using LiveClaude.Core.Products;

namespace LiveClaude.App.ViewModels;

/// <summary>Editable form over a <see cref="SessionConfig"/>, with product-specific panels.</summary>
public sealed class SessionEditorViewModel : ObservableObject
{
    private readonly Func<AppConfig>? _appConfig;
    private string _id = "";
    private string _productId = ProductIds.Claude;
    private string _name = "";
    private string _directory = "";
    private bool _enabled = true;
    private bool _autoStart = true;
    private SpawnMode _spawn = SpawnMode.SameDir;
    private PermissionMode _permissionMode = PermissionMode.Default;
    private int _capacity = 32;
    private bool _createSessionInDir = true;
    private bool _sandbox;
    private bool _verbose;
    private string _model = "";
    private string _sessionNamePrefix = "";
    private bool _continuePrevious = true;
    private string _sessionId = "";
    private string _extraArgs = "";
    private string _extraWorkerDirs = "";
    private bool _cursorVerbose;
    private bool _cursorDebug;
    private string _cursorApiKeyPath = "";
    private string _cursorAuthTokenFile = "";
    private bool _runLoginInTerminal;
    private string _antigravityMode = "";
    private string _antigravityModel = "";
    private string _antigravityEffort = "";
    private string _antigravityAgent = "";
    private string _antigravityProject = "";
    private string _antigravityExtraDirs = "";
    private bool _antigravitySandbox;
    private bool _antigravityDangerouslySkipPermissions;
    private bool _antigravityContinuePrevious = true;
    private string _antigravityConversationId = "";
    private bool _isNew = true;
    private bool _isDraft;
    private bool _suppressDraftTracking;

    public SessionEditorViewModel(Func<AppConfig>? appConfig = null)
    {
        _appConfig = appConfig;
        PropertyChanged += (_, args) =>
        {
            if (_suppressDraftTracking)
                return;

            if (args.PropertyName is nameof(IsDraft) or nameof(IsNew) or nameof(CommandPreview))
                return;

            IsDraft = true;
        };
    }

    public bool IsDraft
    {
        get => _isDraft;
        private set => SetProperty(ref _isDraft, value);
    }

    public static IReadOnlyList<SpawnMode> SpawnModes { get; } = Enum.GetValues<SpawnMode>();

    public static IReadOnlyList<PermissionMode> PermissionModes { get; } = Enum.GetValues<PermissionMode>();

    public static IReadOnlyList<string> AntigravityModes { get; } = ["", "accept-edits", "auto", "plan"];

    public static IReadOnlyList<string> AntigravityEfforts { get; } = ["", "low", "medium", "high", "xhigh", "max"];

    public IReadOnlyList<IAgentProduct> AvailableProducts => ProductHost.All;

    public IAgentProduct? SelectedProduct
    {
        get => AvailableProducts.FirstOrDefault(p =>
            string.Equals(p.Id, ProductId, StringComparison.OrdinalIgnoreCase));
        set
        {
            if (value is null)
                return;
            ProductId = value.Id;
            OnPropertyChanged();
        }
    }

    public string Id
    {
        get => _id;
        private set => SetProperty(ref _id, value);
    }

    public bool IsNew
    {
        get => _isNew;
        private set => SetProperty(ref _isNew, value);
    }

    public string ProductId
    {
        get => _productId;
        set
        {
            if (!SetProperty(ref _productId, value))
                return;
            OnPropertyChanged(nameof(SelectedProduct));
            OnPropertyChanged(nameof(IsClaudeProduct));
            OnPropertyChanged(nameof(CanTrustDirectory));
            OnPropertyChanged(nameof(IsCursorProduct));
            OnPropertyChanged(nameof(IsAntigravityProduct));
            OnPropertyChanged(nameof(IsCodexProduct));
            OnPropertyChanged(nameof(ShowCodexCliConnection));
            OnPropertyChanged(nameof(ShowCodexNativeConnection));
            OnPropertyChanged(nameof(ShowInteractiveServer));
            OnPropertyChanged(nameof(ProductHelpText));
            OnPropertyChanged(nameof(NameLabel));
            OnPropertyChanged(nameof(DirectoryLabel));
            OnPropertyChanged(nameof(CommandPreview));
        }
    }

    public bool IsClaudeProduct =>
        string.Equals(ProductId, ProductIds.Claude, StringComparison.OrdinalIgnoreCase);

    public bool IsCursorProduct =>
        string.Equals(ProductId, ProductIds.Cursor, StringComparison.OrdinalIgnoreCase);

    public bool IsAntigravityProduct =>
        string.Equals(ProductId, ProductIds.Antigravity, StringComparison.OrdinalIgnoreCase);

    public string ProductHelpText => ProductId.ToLowerInvariant() switch
    {
        ProductIds.Cursor => "Cursor My Machines: one LiveClaude session is one long-lived worker. Name becomes --name; the project directory is the first --worker-dir.",
        ProductIds.Codex => "Choose native Codex Remote Control for the official clients or the CLI preview for a terminal client.",
        ProductIds.Antigravity => "Antigravity Remote Control: runs `agy --remote-control` in the project directory and connects it to antigravity.google.",
        _ => "These map one-to-one onto the flags of claude remote-control. The command preview at the bottom shows exactly what the supervisor will run."
    };

    public string NameLabel => ProductId.ToLowerInvariant() switch
    {
        ProductIds.Cursor => "Worker name (--name)",
        ProductIds.Antigravity or ProductIds.Codex => "LiveClaude session name",
        _ => "Name (shown at claude.ai/code)"
    };

    public string DirectoryLabel => IsCursorProduct
        ? "Primary worker directory (--worker-dir)"
        : "Project directory";

    public string Name
    {
        get => _name;
        set { if (SetProperty(ref _name, value)) OnPropertyChanged(nameof(CommandPreview)); }
    }

    public string Directory
    {
        get => _directory;
        set
        {
            if (SetProperty(ref _directory, value))
                RefreshPreview();
        }
    }

    public bool Enabled
    {
        get => _enabled;
        set => SetProperty(ref _enabled, value);
    }

    public bool AutoStart
    {
        get => _autoStart;
        set => SetProperty(ref _autoStart, value);
    }

    public SpawnMode Spawn
    {
        get => _spawn;
        set { if (SetProperty(ref _spawn, value)) OnPropertyChanged(nameof(CommandPreview)); }
    }

    public PermissionMode PermissionMode
    {
        get => _permissionMode;
        set { if (SetProperty(ref _permissionMode, value)) OnPropertyChanged(nameof(CommandPreview)); }
    }

    public int Capacity
    {
        get => _capacity;
        set { if (SetProperty(ref _capacity, Math.Clamp(value, 1, 32))) OnPropertyChanged(nameof(CommandPreview)); }
    }

    public bool CreateSessionInDir
    {
        get => _createSessionInDir;
        set { if (SetProperty(ref _createSessionInDir, value)) OnPropertyChanged(nameof(CommandPreview)); }
    }

    public bool Sandbox
    {
        get => _sandbox;
        set { if (SetProperty(ref _sandbox, value)) OnPropertyChanged(nameof(CommandPreview)); }
    }

    public bool Verbose
    {
        get => _verbose;
        set { if (SetProperty(ref _verbose, value)) OnPropertyChanged(nameof(CommandPreview)); }
    }

    public string Model
    {
        get => _model;
        set { if (SetProperty(ref _model, value)) OnPropertyChanged(nameof(CommandPreview)); }
    }

    public string SessionNamePrefix
    {
        get => _sessionNamePrefix;
        set { if (SetProperty(ref _sessionNamePrefix, value)) OnPropertyChanged(nameof(CommandPreview)); }
    }

    public bool ContinuePrevious
    {
        get => _continuePrevious;
        set { if (SetProperty(ref _continuePrevious, value)) OnPropertyChanged(nameof(CommandPreview)); }
    }

    public string SessionId
    {
        get => _sessionId;
        set { if (SetProperty(ref _sessionId, value)) OnPropertyChanged(nameof(CommandPreview)); }
    }

    public string ExtraArgs
    {
        get => _extraArgs;
        set { if (SetProperty(ref _extraArgs, value)) OnPropertyChanged(nameof(CommandPreview)); }
    }

    /// <summary>Newline- or semicolon-separated extra <c>--worker-dir</c> paths for Cursor.</summary>
    public string ExtraWorkerDirs
    {
        get => _extraWorkerDirs;
        set { if (SetProperty(ref _extraWorkerDirs, value)) OnPropertyChanged(nameof(CommandPreview)); }
    }

    public bool CursorVerbose
    {
        get => _cursorVerbose;
        set { if (SetProperty(ref _cursorVerbose, value)) OnPropertyChanged(nameof(CommandPreview)); }
    }

    public bool CursorDebug
    {
        get => _cursorDebug;
        set { if (SetProperty(ref _cursorDebug, value)) OnPropertyChanged(nameof(CommandPreview)); }
    }

    public string CursorApiKeyPath
    {
        get => _cursorApiKeyPath;
        set { if (SetProperty(ref _cursorApiKeyPath, value)) OnPropertyChanged(nameof(CommandPreview)); }
    }

    public string CursorAuthTokenFile
    {
        get => _cursorAuthTokenFile;
        set { if (SetProperty(ref _cursorAuthTokenFile, value)) OnPropertyChanged(nameof(CommandPreview)); }
    }

    public bool RunLoginInTerminal
    {
        get => _runLoginInTerminal;
        set { if (SetProperty(ref _runLoginInTerminal, value)) OnPropertyChanged(nameof(CommandPreview)); }
    }

    public string AntigravityMode
    {
        get => _antigravityMode;
        set { if (SetProperty(ref _antigravityMode, value)) OnPropertyChanged(nameof(CommandPreview)); }
    }

    public string AntigravityModel
    {
        get => _antigravityModel;
        set { if (SetProperty(ref _antigravityModel, value)) OnPropertyChanged(nameof(CommandPreview)); }
    }

    public string AntigravityEffort
    {
        get => _antigravityEffort;
        set { if (SetProperty(ref _antigravityEffort, value)) OnPropertyChanged(nameof(CommandPreview)); }
    }

    public string AntigravityAgent
    {
        get => _antigravityAgent;
        set { if (SetProperty(ref _antigravityAgent, value)) OnPropertyChanged(nameof(CommandPreview)); }
    }

    public string AntigravityProject
    {
        get => _antigravityProject;
        set { if (SetProperty(ref _antigravityProject, value)) OnPropertyChanged(nameof(CommandPreview)); }
    }

    public string AntigravityExtraDirs
    {
        get => _antigravityExtraDirs;
        set { if (SetProperty(ref _antigravityExtraDirs, value)) OnPropertyChanged(nameof(CommandPreview)); }
    }

    public bool AntigravitySandbox
    {
        get => _antigravitySandbox;
        set { if (SetProperty(ref _antigravitySandbox, value)) OnPropertyChanged(nameof(CommandPreview)); }
    }

    public bool AntigravityDangerouslySkipPermissions
    {
        get => _antigravityDangerouslySkipPermissions;
        set { if (SetProperty(ref _antigravityDangerouslySkipPermissions, value)) OnPropertyChanged(nameof(CommandPreview)); }
    }

    public bool AntigravityContinuePrevious
    {
        get => _antigravityContinuePrevious;
        set { if (SetProperty(ref _antigravityContinuePrevious, value)) OnPropertyChanged(nameof(CommandPreview)); }
    }

    public string AntigravityConversationId
    {
        get => _antigravityConversationId;
        set { if (SetProperty(ref _antigravityConversationId, value)) OnPropertyChanged(nameof(CommandPreview)); }
    }

    public bool IsCodexProduct => ProductId == ProductIds.Codex;
    public bool CanTrustDirectory => IsClaudeProduct || IsCodexProduct;
    public bool ShowInteractiveServer => !IsCodexProduct;

    public static IReadOnlyList<string> CodexEfforts { get; } = ["", "minimal", "low", "medium", "high", "xhigh", "max"];
    public static IReadOnlyList<string> CodexSandboxes { get; } = ["", "read-only", "workspace-write"];
    public static IReadOnlyList<string> CodexWindowsSandboxes { get; } = ["", "elevated", "unelevated"];
    public bool IsWindowsHost => OperatingSystem.IsWindows();
    public static IReadOnlyList<string> CodexApprovalPolicies { get; } = ["", "untrusted", "on-request", "never"];

    private CodexSessionOptions _codex = new();
    private Dictionary<string, string> _environment = new(StringComparer.OrdinalIgnoreCase);
    private string _codexExtraDirectories = "";

    public string CodexExtraDirectories
    {
        get => _codexExtraDirectories;
        set
        {
            if (SetProperty(ref _codexExtraDirectories, value))
                RefreshPreview();
        }
    }

    public CodexSessionOptions Codex
    {
        get => _codex;
        private set
        {
            if (SetProperty(ref _codex, value))
                NotifyCodexConnectionMode();
        }
    }

    public bool UseNativeCodexRemoteControl
    {
        get => Codex.UseNativeRemoteControl;
        set
        {
            if (Codex.UseNativeRemoteControl == value)
                return;

            Codex.UseNativeRemoteControl = value;
            NotifyCodexConnectionMode();
        }
    }

    public bool ShowCodexCliConnection => IsCodexProduct && !UseNativeCodexRemoteControl;
    public bool ShowCodexNativeConnection => IsCodexProduct && UseNativeCodexRemoteControl;

    private void NotifyCodexConnectionMode()
    {
        OnPropertyChanged(nameof(UseNativeCodexRemoteControl));
        OnPropertyChanged(nameof(ShowCodexCliConnection));
        OnPropertyChanged(nameof(ShowCodexNativeConnection));
        RefreshPreview();
    }

    private CodexSessionOptions BuildCodexOptions()
    {
        var options = Codex.Clone();
        options.TokenFile = options.TokenFile.Trim();
        options.Model = options.Model.Trim();
        options.ThreadId = options.ThreadId.Trim();
        options.ExtraDirectories = CodexExtraDirectories
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        return options;
    }

    public string CodexConnection => BuildCodexConnection(QuotePosix);
    public string CodexPowerShellConnection => BuildCodexConnection(value => "'" + value.Replace("'", "''") + "'");

    private string BuildCodexConnection(Func<string, string> quotePath)
    {
        var options = BuildCodexOptions();
        var (command, resume) = Guid.TryParse(options.ThreadId, out var thread)
            ? ("resume ", $" {thread:D}")
            : options.ContinuePrevious ? ("resume ", " --last") : ("", "");
        var directory = string.IsNullOrWhiteSpace(Directory) ? "HOST_PROJECT_PATH" : Directory.Trim();
        return $"ssh -N -o ExitOnForwardFailure=yes -L {options.Port}:127.0.0.1:{options.Port} user@host\n" +
               $"codex {command}--remote {options.Endpoint} --remote-auth-token-env LIVECLAUDE_CODEX_TOKEN --cd {quotePath(directory)}{resume}";
    }

    private static string QuotePosix(string value) => "'" + value.Replace("'", "'\\''") + "'";

    public string CommandPreview
    {
        get
        {
            try
            {
                var config = ToConfig();
                var product = ProductHost.Get(config.ProductId);
                var app = _appConfig?.Invoke() ?? new AppConfig();
                var plan = ManagedCli.PrepareLaunch(product.Id, product.BuildLaunch(config, app, new LaunchContext()));
                var command = PlatformLoader.Current.Processes.FormatCommandLine(plan.ExecutablePath, plan.Arguments);
                return config.ProductId == ProductIds.Codex && !string.IsNullOrEmpty(plan.WorkingDirectory)
                    ? $"Working directory: {plan.WorkingDirectory}{Environment.NewLine}{command}"
                    : command;
            }
            catch (Exception ex)
            {
                return $"({ex.Message})";
            }
        }
    }

    public void LoadNew()
    {
        _suppressDraftTracking = true;
        try
        {
            Id = Guid.NewGuid().ToString("n");
            IsNew = true;
        ProductId = ProductIds.Claude;
        Name = "";
        Directory = "";
        Enabled = true;
        AutoStart = true;
        Spawn = SpawnMode.SameDir;
        PermissionMode = PermissionMode.Default;
        Capacity = 32;
        CreateSessionInDir = true;
        Sandbox = false;
        Verbose = false;
        Model = "";
        SessionNamePrefix = "";
        ContinuePrevious = true;
        SessionId = "";
        ExtraArgs = "";
        ExtraWorkerDirs = "";
        CursorVerbose = false;
        CursorDebug = false;
        CursorApiKeyPath = "";
        CursorAuthTokenFile = "";
        RunLoginInTerminal = false;
        AntigravityMode = "";
        AntigravityModel = "";
        AntigravityEffort = "";
        AntigravityAgent = "";
        AntigravityProject = "";
        AntigravityExtraDirs = "";
        AntigravitySandbox = false;
        AntigravityDangerouslySkipPermissions = false;
        AntigravityContinuePrevious = true;
        AntigravityConversationId = "";
        Codex = new() { UseNativeRemoteControl = true };
        _environment = new(StringComparer.OrdinalIgnoreCase);
        CodexExtraDirectories = "";
        OnPropertyChanged(nameof(CommandPreview));
        }
        finally
        {
            _suppressDraftTracking = false;
        }
        IsDraft = true;
    }

    public void DuplicateCodex(IEnumerable<int> usedPorts)
    {
        var source = ToConfig();
        var reserved = usedPorts.ToHashSet();
        reserved.Add(source.Codex.Port);
        var port = Enumerable.Range(4500, 65536 - 4500).FirstOrDefault(candidate => !reserved.Contains(candidate));

        source.Id = Guid.NewGuid().ToString("n");
        source.Name += " (copy)";
        source.AutoStart = false;
        source.Codex.Port = port == 0 ? 4500 : port;
        source.Codex.TokenFile = "";
        source.Codex.ThreadId = "";
        source.Codex.ContinuePrevious = false;
        LoadFrom(source);
        IsNew = true;
        IsDraft = true;
    }

    public void LoadFrom(SessionConfig config)
    {
        _suppressDraftTracking = true;
        try
        {
            Id = config.Id;
            IsNew = false;
        ProductId = string.IsNullOrWhiteSpace(config.ProductId) ? ProductIds.Claude : config.ProductId;
        Name = config.Name;
        Directory = config.Directory;
        Enabled = config.Enabled;
        AutoStart = config.AutoStart;
        Spawn = config.Spawn;
        PermissionMode = config.PermissionMode;
        Capacity = config.Capacity;
        CreateSessionInDir = config.CreateSessionInDir;
        Sandbox = config.Sandbox;
        Verbose = config.Verbose;
        Model = config.Model ?? "";
        SessionNamePrefix = config.SessionNamePrefix ?? "";
        ContinuePrevious = config.ContinuePrevious;
        SessionId = config.SessionId ?? "";
        ExtraArgs = config.ExtraArgs;
        ExtraWorkerDirs = string.Join(Environment.NewLine, config.Cursor.ExtraWorkerDirs);
        CursorVerbose = config.Cursor.Verbose;
        CursorDebug = config.Cursor.Debug;
        CursorApiKeyPath = config.Cursor.ApiKeyPath ?? "";
        CursorAuthTokenFile = config.Cursor.AuthTokenFile ?? "";
        RunLoginInTerminal = config.Cursor.RunLoginInTerminal;
        AntigravityMode = config.Antigravity.Mode ?? "";
        AntigravityModel = config.Antigravity.Model ?? "";
        AntigravityEffort = config.Antigravity.Effort ?? "";
        AntigravityAgent = config.Antigravity.Agent ?? "";
        AntigravityProject = config.Antigravity.Project ?? "";
        AntigravityExtraDirs = string.Join(Environment.NewLine, config.Antigravity.ExtraDirs);
        AntigravitySandbox = config.Antigravity.Sandbox;
        AntigravityDangerouslySkipPermissions = config.Antigravity.DangerouslySkipPermissions;
        AntigravityContinuePrevious = config.Antigravity.ContinuePrevious;
        AntigravityConversationId = config.Antigravity.ConversationId ?? "";
        Codex = config.Codex.Clone();
        _environment = new(config.Environment, StringComparer.OrdinalIgnoreCase);
        CodexExtraDirectories = string.Join(Environment.NewLine, config.Codex.ExtraDirectories);
        OnPropertyChanged(nameof(CommandPreview));
        }
        finally
        {
            _suppressDraftTracking = false;
        }
        IsDraft = false;
    }

    public SessionConfig ToConfig() => new()
    {
        Id = string.IsNullOrWhiteSpace(Id) ? Guid.NewGuid().ToString("n") : Id,
        ProductId = string.IsNullOrWhiteSpace(ProductId) ? ProductIds.Claude : ProductId.Trim(),
        Name = Name.Trim(),
        Directory = Directory.Trim(),
        Enabled = Enabled,
        AutoStart = AutoStart,
        Spawn = Spawn,
        PermissionMode = PermissionMode,
        Capacity = Capacity,
        CreateSessionInDir = CreateSessionInDir,
        Sandbox = Sandbox,
        Verbose = Verbose,
        Model = string.IsNullOrWhiteSpace(Model) ? null : Model.Trim(),
        SessionNamePrefix = string.IsNullOrWhiteSpace(SessionNamePrefix) ? null : SessionNamePrefix.Trim(),
        ContinuePrevious = ContinuePrevious,
        SessionId = string.IsNullOrWhiteSpace(SessionId) ? null : SessionId.Trim(),
        ExtraArgs = ExtraArgs.Trim(),
        Environment = new(_environment, StringComparer.OrdinalIgnoreCase),
        Codex = BuildCodexOptions(),
        Cursor = new CursorSessionOptions
        {
            ExtraWorkerDirs = ParseWorkerDirs(ExtraWorkerDirs),
            Verbose = CursorVerbose,
            Debug = CursorDebug,
            ApiKeyPath = string.IsNullOrWhiteSpace(CursorApiKeyPath) ? null : CursorApiKeyPath.Trim(),
            AuthTokenFile = string.IsNullOrWhiteSpace(CursorAuthTokenFile) ? null : CursorAuthTokenFile.Trim(),
            RunLoginInTerminal = RunLoginInTerminal
        },
        Antigravity = new AntigravitySessionOptions
        {
            Mode = string.IsNullOrWhiteSpace(AntigravityMode) ? null : AntigravityMode.Trim(),
            Model = string.IsNullOrWhiteSpace(AntigravityModel) ? null : AntigravityModel.Trim(),
            Effort = string.IsNullOrWhiteSpace(AntigravityEffort) ? null : AntigravityEffort.Trim(),
            Agent = string.IsNullOrWhiteSpace(AntigravityAgent) ? null : AntigravityAgent.Trim(),
            Project = string.IsNullOrWhiteSpace(AntigravityProject) ? null : AntigravityProject.Trim(),
            ExtraDirs = ParseWorkerDirs(AntigravityExtraDirs),
            Sandbox = AntigravitySandbox,
            DangerouslySkipPermissions = AntigravityDangerouslySkipPermissions,
            ContinuePrevious = AntigravityContinuePrevious,
            ConversationId = string.IsNullOrWhiteSpace(AntigravityConversationId) ? null : AntigravityConversationId.Trim()
        }
    };

    public void RefreshPreview()
    {
        OnPropertyChanged(nameof(CommandPreview));
        OnPropertyChanged(nameof(CodexConnection));
        OnPropertyChanged(nameof(CodexPowerShellConnection));
    }

    private static List<string> ParseWorkerDirs(string raw) =>
        raw.Split(['\r', '\n', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => s.Length > 0)
            .ToList();
}
