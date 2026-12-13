using LiveClaude.Abstractions;
using LiveClaude.App;
using LiveClaude.Core.Model;
using LiveClaude.Core.Products;
using LiveClaude.Product.Claude;
using LiveClaude.Product.Cursor;
using Xunit;

namespace LiveClaude.Tests;

public class AgentAuthTests
{
    [Fact]
    public void ClaudeProductExposesInteractiveLogin()
    {
        var product = new ClaudeAgentProduct();
        var auth = Assert.IsAssignableFrom<IAgentAuth>(product);

        Assert.True(auth.SupportsInteractiveLogin);
        Assert.Equal(ProductIds.Claude, product.Id);
    }

    [Fact]
    public void CursorProductExposesInteractiveLogin()
    {
        var product = new CursorAgentProduct();
        var auth = Assert.IsAssignableFrom<IAgentAuth>(product);

        Assert.True(auth.SupportsInteractiveLogin);
        Assert.Equal(ProductIds.Cursor, product.Id);
    }

    [Fact]
    public void ClaudeBuildLoginLaunchUsesLoginArgvWhenExecutableIsConfigured()
    {
        var exe = CreateTempExecutable("claude-login-test");
        try
        {
            var config = new AppConfig { Products = { Claude = { Path = exe } } };
            var plan = new ClaudeAgentProduct().BuildLoginLaunch(config, Path.GetTempPath());

            Assert.NotNull(plan);
            Assert.Equal(exe, plan!.ExecutablePath);
            Assert.Equal(["/login"], plan.Arguments);
            Assert.True(Directory.Exists(plan.WorkingDirectory));
        }
        finally
        {
            File.Delete(exe);
        }
    }

    [Fact]
    public void CursorBuildLoginLaunchUsesLoginArgvWhenExecutableIsConfigured()
    {
        var exe = CreateTempExecutable("cursor-login-test");
        try
        {
            var config = new AppConfig { Products = { Cursor = { Path = exe } } };
            var plan = new CursorAgentProduct().BuildLoginLaunch(config, Path.GetTempPath());

            Assert.NotNull(plan);
            Assert.Equal(exe, plan!.ExecutablePath);
            Assert.Equal(["login"], plan.Arguments);
        }
        finally
        {
            File.Delete(exe);
        }
    }

    [Fact]
    public void CursorReportsSignedInWhenApiKeyFileExists()
    {
        var keyPath = Path.Combine(Path.GetTempPath(), $"cursor-key-{Guid.NewGuid()}.txt");
        File.WriteAllText(keyPath, "test-key");
        try
        {
            var config = new AppConfig { Products = { Cursor = { ApiKeyPath = keyPath } } };
            var state = new CursorAgentProduct().GetAuthState(config);

            Assert.Equal(AgentAuthStatus.SignedIn, state.Status);
        }
        finally
        {
            File.Delete(keyPath);
        }
    }

    [Fact]
    public void CursorReportsUnknownWhenPreferringExistingLoginWithoutKeyFiles()
    {
        var config = new AppConfig
        {
            Products = { Cursor = { PreferExistingLogin = true, ApiKeyPath = null, AuthTokenFile = null } }
        };

        var state = new CursorAgentProduct().GetAuthState(config);
        Assert.Equal(AgentAuthStatus.Unknown, state.Status);
    }

    [Theory]
    [InlineData(ProductIds.Codex)]
    [InlineData(ProductIds.Antigravity)]
    public async Task InteractiveLoginUsesSelectedProviderAndSessionEnvironment(string productId)
    {
        var config = new AppConfig();
        var codex = CreateTempExecutable("codex-terminal");
        var antigravity = CreateTempExecutable("agy-terminal");
        try
        {
            config.Products.Codex.Path = codex;
            config.Products.Antigravity.Path = antigravity;
            var expectedExecutable = productId == ProductIds.Codex ? codex : antigravity;
            string[] expectedArguments = productId == ProductIds.Codex ? ["login"] : [];
            var directory = Path.GetTempPath();
            var opened = false;
            var host = new InteractiveLoginHost(() => config, (cwd, args, executable, environment) =>
            {
                opened = true;
                Assert.Equal(directory, cwd);
                Assert.Equal(expectedExecutable, executable);
                Assert.Equal(expectedArguments, args);
                Assert.Equal(directory, environment?["CODEX_HOME"]);
            });

            Assert.True(await host.StartLoginAsync(productId, directory,
                new Dictionary<string, string> { ["CODEX_HOME"] = directory }));
            Assert.True(opened);
        }
        finally
        {
            File.Delete(codex);
            File.Delete(antigravity);
        }
    }

    private static string CreateTempExecutable(string prefix)
    {
        // Locators only require the file to exist (and be "executable" per platform checks).
        var suffix = OperatingSystem.IsWindows() ? ".exe" : string.Empty;
        var path = Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid()}{suffix}");
        File.WriteAllText(path, "");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return path;
    }
}
