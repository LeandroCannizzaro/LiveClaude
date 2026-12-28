using System.Diagnostics;
using LiveClaude.Abstractions;
using LiveClaude.Core.Config;
using LiveClaude.Core.Model;
using LiveClaude.Core.Products;

namespace LiveClaude.Cli.Cli.Commands;

public static class TerminalCommands
{
    public static async Task<int> RunAsync(CliArgs args, CancellationToken ct)
    {
        var sub = args.Positional(1)?.ToLowerInvariant();
        return sub switch
        {
            "attach" => await AttachAsync(args, ct),
            "open" => await OpenAsync(args, ct),
            _ => Unknown(sub)
        };
    }

    private static int Unknown(string? sub)
    {
        CliOutput.Error($"Unknown terminal subcommand '{sub ?? "(none)"}'. Use 'attach <id|name>' or 'open <dir>'.");
        return 64;
    }

    private static async Task<int> AttachAsync(CliArgs args, CancellationToken ct)
    {
        var target = args.Positional(2);
        if (string.IsNullOrWhiteSpace(target))
        {
            CliOutput.Error("Usage: LiveClaude.Cli terminal attach <id|name>");
            return 64;
        }

        await using var conn = await SupervisorConnection.ConnectAsync(allowInProcess: false, forceInProcess: args.InProcess, ct);
        var status = await conn.Api.GetStatusAsync(ct);
        var matches = InstanceCommands.ResolveTargets(status.Instances, target);
        if (matches.Count == 0)
        {
            CliOutput.Error($"No session matches '{target}'.");
            return 1;
        }

        var inst = matches[0];
        Console.WriteLine($"Attaching to '{inst.Name}' ({InstanceCommands.ShortId(inst.Id)}). Press Ctrl+] to detach.");

        void OnOutput(string id, string data)
        {
            if (string.Equals(id, inst.Id, StringComparison.OrdinalIgnoreCase))
                Console.Write(data);
        }

        conn.Api.TerminalOutput += OnOutput;
        try
        {
            var cols = Math.Max(40, Console.WindowWidth);
            var rows = Math.Max(10, Console.WindowHeight);
            await conn.Api.ResizeAsync(inst.Id, cols, rows, ct);

            var initial = await conn.Api.AttachAsync(inst.Id, ct);
            if (!string.IsNullOrEmpty(initial))
                Console.Write(initial);

            while (!ct.IsCancellationRequested)
            {
                if (!Console.KeyAvailable)
                {
                    await Task.Delay(25, ct);
                    continue;
                }

                var key = Console.ReadKey(intercept: true);
                // Ctrl+] (GS, 0x1D) detaches cleanly.
                if (key.Key == ConsoleKey.Oem6 && key.Modifiers.HasFlag(ConsoleModifiers.Control) || key.KeyChar == '\x1d')
                    break;

                var seq = KeyInfoToVt(key);
                if (!string.IsNullOrEmpty(seq))
                    await conn.Api.SendInputAsync(inst.Id, seq, ct);
            }
        }
        finally
        {
            conn.Api.TerminalOutput -= OnOutput;
            await conn.Api.DetachAsync(inst.Id, CancellationToken.None);
            Console.WriteLine("\r\nDetached.");
        }

        return 0;
    }

    private static async Task<int> OpenAsync(CliArgs args, CancellationToken ct)
    {
        var dir = args.Positional(2) ?? Environment.CurrentDirectory;
        var fullDir = Path.GetFullPath(dir);
        if (!Directory.Exists(fullDir))
        {
            CliOutput.Error($"Directory does not exist: {fullDir}");
            return 1;
        }

        var config = new ConfigStore().Load();
        var productId = args.Option("product") ?? ProductIds.Claude;
        var product = ProductHost.Get(productId);
        var exe = product.ResolveExecutable(config);
        if (string.IsNullOrWhiteSpace(exe))
        {
            CliOutput.Error($"No executable found for {product.DisplayName}.");
            return 1;
        }

        var plan = product is IInteractiveAgentProduct interactive
            ? interactive.BuildInteractiveLaunch(new SessionConfig { ProductId = productId, Directory = fullDir }, config)
            : new LaunchPlan(exe, Array.Empty<string>(), fullDir, new Dictionary<string, string>());

        var psi = new ProcessStartInfo
        {
            FileName = plan.ExecutablePath,
            WorkingDirectory = fullDir,
            UseShellExecute = false
        };
        foreach (var arg in plan.Arguments)
            psi.ArgumentList.Add(arg);
        foreach (var kv in plan.Environment)
            psi.Environment[kv.Key] = kv.Value;

        using var process = Process.Start(psi);
        if (process is null)
            return 1;

        await process.WaitForExitAsync(ct);
        return process.ExitCode;
    }

    public static string KeyInfoToVt(ConsoleKeyInfo key) => key.Key switch
    {
        ConsoleKey.Enter => "\r",
        ConsoleKey.Backspace => "\x7f",
        ConsoleKey.Tab => "\t",
        ConsoleKey.Escape => "\x1b",
        ConsoleKey.UpArrow => "\x1b[A",
        ConsoleKey.DownArrow => "\x1b[B",
        ConsoleKey.RightArrow => "\x1b[C",
        ConsoleKey.LeftArrow => "\x1b[D",
        ConsoleKey.Home => "\x1b[H",
        ConsoleKey.End => "\x1b[F",
        ConsoleKey.Delete => "\x1b[3~",
        ConsoleKey.PageUp => "\x1b[5~",
        ConsoleKey.PageDown => "\x1b[6~",
        _ when key.KeyChar != '\0' => key.KeyChar.ToString(),
        _ => ""
    };
}
