using LiveClaude.Abstractions;
using LiveClaude.Core.Model;
using LiveClaude.Core.Products;
using LiveClaude.Product.Cursor;
using Xunit;

namespace LiveClaude.Tests;

public class CursorArgsTests
{
    [Fact]
    public void WindowsCursorShimUsesTheInstalledNodeRuntimeAndPreservesArguments()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var directory = Directory.CreateTempSubdirectory("liveclaude-cursor-");
        try
        {
            var shim = Path.Combine(directory.FullName, "cursor-agent.cmd");
            var node = Path.Combine(directory.FullName, "node.exe");
            var script = Path.Combine(directory.FullName, "index.js");
            File.WriteAllText(shim, "");
            File.WriteAllText(node, "");
            File.WriteAllText(script, "");

            var plan = new LaunchPlan(shim, ["worker", "--name", "project & tools"], directory.FullName,
                new Dictionary<string, string> { ["CUSTOM"] = "value" });
            var launch = ManagedCli.PrepareLaunch(ProductIds.Cursor, plan);

            Assert.Equal(node, launch.ExecutablePath);
            Assert.Equal(new[] { script, "worker", "--name", "project & tools" }, launch.Arguments);
            Assert.Equal("value", launch.Environment["CUSTOM"]);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void WorkerStartUsesNameAndPrimaryDirectory()
    {
        var session = new SessionConfig
        {
            ProductId = "cursor",
            Name = "my-devbox",
            Directory = @"C:\repos\app"
        };

        var args = CursorArgs.BuildWorkerStart(session, new AppConfig());

        Assert.Equal("worker", args[0]);
        Assert.Contains("--name", args);
        Assert.Contains("my-devbox", args);
        Assert.Contains("--worker-dir", args);
        Assert.Contains(@"C:\repos\app", args);
        Assert.Contains("start", args);
    }

    [Fact]
    public void BuildLoginUsesLoginSubcommand() =>
        Assert.Equal(["login"], CursorArgs.BuildLogin());

    [Fact]
    public void ExtraWorkerDirsAreRepeated()
    {
        var session = new SessionConfig
        {
            Name = "box",
            Directory = @"C:\repos\app",
            Cursor = new CursorSessionOptions
            {
                ExtraWorkerDirs = [@"C:\repos\infra"],
                Verbose = true
            }
        };

        var args = CursorArgs.BuildWorkerStart(session, new AppConfig());
        Assert.Equal(2, args.Count(a => a == "--worker-dir"));
        Assert.Contains(@"C:\repos\infra", args);
        Assert.Contains("--verbose", args);
    }
}
