using System.Text.Json;
using LiveClaude.App.ViewModels;
using LiveClaude.Core.Model;
using LiveClaude.Core.Products;
using LiveClaude.Product.Codex;
using Xunit;

namespace LiveClaude.Tests;

public sealed class CodexProductTests
{
    [Fact]
    public void ProvisioningGeneratesOnePrivateTokenPerSessionAndKeepsItOnEdit()
    {
        var root = Directory.CreateTempSubdirectory("liveclaude-codex-test-");
        try
        {
            var product = new CodexAgentProduct();
            var first = new SessionConfig { ProductId = ProductIds.Codex };
            product.PrepareSession(first, null, root.FullName);
            var original = File.ReadAllText(first.Codex.TokenFile);
            Assert.Equal(32, Convert.FromHexString(original).Length);

            var edit = first.Clone();
            edit.Codex.TokenFile = "";
            product.PrepareSession(edit, first, root.FullName);
            Assert.Equal(first.Codex.TokenFile, edit.Codex.TokenFile);
            Assert.Equal(original, File.ReadAllText(edit.Codex.TokenFile));

            var copy = first.Clone();
            copy.Id = Guid.NewGuid().ToString("n");
            product.PrepareSession(copy, null, root.FullName);
            Assert.NotEqual(first.Codex.TokenFile, copy.Codex.TokenFile);
            Assert.NotEqual(original, File.ReadAllText(copy.Codex.TokenFile));
            Assert.DoesNotContain(original, JsonSerializer.Serialize(first));
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(first.Codex.TokenFile));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void BuildLaunchUsesAuthenticatedLoopbackAndKeepsCredentialsOutOfArguments()
    {
        var directory = Path.Combine(Path.GetTempPath(), "Projet 日本 📁");
        var session = new SessionConfig { ProductId = ProductIds.Codex, Directory = directory };
        session.Codex.Port = 5432;
        session.Codex.TokenFile = Path.Combine(directory, "app-server token.txt");
        session.Codex.Model = "model \"name\"";
        session.Codex.Effort = "high";
        session.Codex.SandboxMode = "workspace-write";
        session.Codex.ApprovalPolicy = "on-request";
        session.Codex.WindowsSandbox = "elevated";
        session.Codex.ExtraDirectories.Add(directory);
        session.Codex.ThreadId = "df996d9c-9b41-4a2d-92af-f5aec6a088c4";
        session.Codex.UseLocalWorktree = true;
        session.ExtraArgs = "--listen ws://0.0.0.0:9000";

        var launch = new CodexAgentProduct().BuildLaunch(session, new AppConfig(), new());

        Assert.Equal(directory, launch.WorkingDirectory);
        Assert.Equal(["app-server", "--listen", "ws://127.0.0.1:5432", "--ws-auth",
            "capability-token", "--ws-token-file", session.Codex.TokenFile], launch.Arguments.TakeLast(7));
        Assert.Contains("model=\"model \\\"name\\\"\"", launch.Arguments);
        Assert.Contains("model_reasoning_effort=\"high\"", launch.Arguments);
        Assert.Contains("sandbox_mode=\"workspace-write\"", launch.Arguments);
        Assert.Contains("approval_policy=\"on-request\"", launch.Arguments);
        Assert.Contains(launch.Arguments, arg => arg.StartsWith("sandbox_workspace_write.writable_roots=") && arg.Contains("Projet 日本 📁"));
        Assert.Equal(OperatingSystem.IsWindows(), launch.Arguments.Contains("windows.sandbox=\"elevated\""));
        Assert.DoesNotContain(session.Codex.ThreadId, launch.Arguments);
        Assert.DoesNotContain("--worktree", launch.Arguments);
        Assert.DoesNotContain("--cd", launch.Arguments);
        Assert.DoesNotContain(launch.Arguments, arg => arg.Contains("0.0.0.0"));
    }

    [Fact]
    public void ValidationRejectsTransportOverridesAndCredentialEnvironment()
    {
        var tokenPath = Path.GetTempFileName();
        try
        {
            var session = new SessionConfig { ProductId = ProductIds.Codex, Directory = Path.GetTempPath() };
            session.Codex.TokenFile = tokenPath;
            var product = new CodexAgentProduct();
            var config = new AppConfig();
            Assert.Null(product.Validate(session, config));

            session.ExtraArgs = "--listen ws://0.0.0.0:9000";
            Assert.NotNull(product.Validate(session, config));
            session.ExtraArgs = "";

            session.Environment["OPENAI_API_KEY"] = "test credential";
            Assert.NotNull(product.Validate(session, config));
            session.Environment.Clear();

            session.Codex.Port = 65536;
            Assert.NotNull(product.Validate(session, config));
        }
        finally
        {
            File.Delete(tokenPath);
        }
    }

    [Fact]
    public void LegacyConfigAndCodexEditorRoundTripKeepIndependentOptions()
    {
        var legacy = JsonSerializer.Deserialize<SessionConfig>("""{"ProductId":"cursor"}""")!;
        Assert.Equal(ProductIds.Cursor, legacy.ProductId);
        Assert.Equal(4500, legacy.Codex.Port);

        var directory = Path.Combine(Path.GetTempPath(), "Team's project");
        var session = new SessionConfig { ProductId = ProductIds.Codex, Directory = directory };
        session.Codex.UseLocalWorktree = true;
        session.Codex.WindowsSandbox = "elevated";
        session.Environment["CODEX_HOME"] = Path.GetTempPath();
        session.Codex.ExtraDirectories.Add(Path.GetTempPath());
        session.Codex.Port = 4510;
        session.Codex.ThreadId = "df996d9c-9b41-4a2d-92af-f5aec6a088c4";
        session.Codex.ContinuePrevious = true;
        var editor = new SessionEditorViewModel();
        editor.LoadFrom(JsonSerializer.Deserialize<SessionConfig>(JsonSerializer.Serialize(session))!);
        var saved = editor.ToConfig();
        Assert.Equal(session.Environment, saved.Environment);
        Assert.Equal(session.Codex.ExtraDirectories.Select(dir => dir.Trim()), saved.Codex.ExtraDirectories);
        Assert.True(saved.Codex.UseLocalWorktree);
        Assert.Equal("elevated", saved.Codex.WindowsSandbox);
        var changed = saved.Codex.Clone();
        changed.WindowsSandbox = "";
        Assert.False(saved.Codex.HasSameServerOptions(changed));
        Assert.Contains(session.Codex.ThreadId, editor.CodexConnection);
        Assert.Contains("--cd '" + directory.Replace("'", "'\\''") + "'", editor.CodexConnection);
        Assert.Contains("--cd '" + directory.Replace("'", "''") + "'", editor.CodexPowerShellConnection);
        Assert.DoesNotContain("HOST_PROJECT_PATH", editor.CodexConnection);
        Assert.DoesNotContain("--last", editor.CodexConnection);

        var clone = session.Clone();
        clone.Codex.ExtraDirectories.Clear();
        Assert.Single(session.Codex.ExtraDirectories);

        editor.DuplicateCodex([4510, 4500]);
        var copy = editor.ToConfig();
        Assert.True(editor.IsNew);
        Assert.NotEqual(session.Id, copy.Id);
        Assert.Equal(4501, copy.Codex.Port);
        Assert.False(copy.AutoStart);
        Assert.Empty(copy.Codex.ThreadId);
    }

    [Fact]
    public void NativeRemoteControlUsesForegroundAndWaitsForCodexConnectionOutput()
    {
        var product = new CodexAgentProduct();
        var session = new SessionConfig { ProductId = ProductIds.Codex, Directory = Path.GetTempPath() };
        session.Codex.UseNativeRemoteControl = true;
        session.Codex.Port = 0;
        var editor = new SessionEditorViewModel();
        editor.LoadFrom(session);
        Assert.True(editor.ShowCodexNativeConnection);
        Assert.False(editor.ShowCodexCliConnection);
        session = editor.ToConfig();

        var config = new AppConfig();
        Assert.Null(product.Validate(session, config));
        product.PrepareSession(session, null, session.Directory);
        Assert.Empty(session.Codex.TokenFile);
        Assert.False(product.UsesReadinessProbe(session));
        session.Codex.Model = "gpt-5.4";
        session.Codex.Effort = "high";
        session.Codex.SandboxMode = "workspace-write";
        session.Codex.ApprovalPolicy = "on-request";
        session.Codex.ExtraDirectories.Add(session.Directory);
        session.Codex.UseLocalWorktree = true;

        var launch = product.BuildLaunch(session, config, new());
        Assert.Equal(Path.GetFullPath(session.Directory), launch.WorkingDirectory);
        Assert.Equal(["remote-control", "--no-daemon"], launch.Arguments.TakeLast(2));
        Assert.Contains("model=\"gpt-5.4\"", launch.Arguments);
        Assert.Contains("model_reasoning_effort=\"high\"", launch.Arguments);
        Assert.Contains("sandbox_mode=\"workspace-write\"", launch.Arguments);
        Assert.Contains("approval_policy=\"on-request\"", launch.Arguments);
        Assert.Contains(launch.Arguments, arg => arg.StartsWith("sandbox_workspace_write.writable_roots="));
        Assert.DoesNotContain("--cd", launch.Arguments);
        Assert.DoesNotContain("--worktree", launch.Arguments);

        var interpreter = product.CreateOutputInterpreter();
        Assert.Equal(LiveClaude.Abstractions.OutputSignal.None,
            interpreter.Classify("Remote control is enabled on dev-pc and still connecting."));
        Assert.Equal(LiveClaude.Abstractions.OutputSignal.Ready,
            interpreter.Classify("This machine is available for remote control as dev-pc."));
    }

    [Fact]
    public void InteractiveLaunchAppliesProjectDirectoryAndLocalWorktreeChoice()
    {
        var product = new CodexAgentProduct();
        var directory = Path.Combine(Path.GetTempPath(), "Codex project");
        var session = new SessionConfig { ProductId = ProductIds.Codex, Directory = directory };
        session.Codex.Model = "gpt-5.4";
        session.Codex.Effort = "high";
        session.Environment["CODEX_HOME"] = Path.GetTempPath();

        var inPlace = product.BuildInteractiveLaunch(session, new AppConfig());
        Assert.Equal(directory, inPlace.WorkingDirectory);
        Assert.Equal(["--cd", directory], inPlace.Arguments.Take(2));
        Assert.Contains("model=\"gpt-5.4\"", inPlace.Arguments);
        Assert.Contains("model_reasoning_effort=\"high\"", inPlace.Arguments);
        Assert.DoesNotContain("--worktree", inPlace.Arguments);
        Assert.Equal(session.Environment, inPlace.Environment);

        session.Codex.UseLocalWorktree = true;
        var isolated = product.BuildInteractiveLaunch(session, new AppConfig());
        Assert.Equal(directory, isolated.WorkingDirectory);
        Assert.Equal(inPlace.Arguments.Append("--worktree"), isolated.Arguments);
    }

    [Fact]
    public void ProviderLoadsAndDiscardsSensitiveServerOutput()
    {
        var product = ProductHost.TryGet(ProductIds.Codex);
        Assert.IsType<CodexAgentProduct>(product);
        var interpreter = product!.CreateOutputInterpreter();
        Assert.False(interpreter.AllowRawTerminalOutput);
        Assert.Empty(interpreter.ToLogLines("Authorization: Bearer test-secret"));
        Assert.Equal("Codex could not bind its local port because it is already in use.",
            Assert.Single(interpreter.ToLogLines("address already in use test-secret")));
    }
}
