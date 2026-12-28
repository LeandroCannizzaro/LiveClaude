using System.Text.Json;
using System.Text.Json.Serialization;
using LiveClaude.Core.Model;

namespace LiveClaude.Cli.Cli;

/// <summary>Consistent console formatting (tables, status badges, JSON) for non-interactive CLI commands.</summary>
public static class CliOutput
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public static void WriteJson(object value) =>
        Console.WriteLine(JsonSerializer.Serialize(value, JsonOptions));

    public static void WriteTable(IReadOnlyList<string> headers, IReadOnlyList<IReadOnlyList<string>> rows)
    {
        if (headers.Count == 0)
            return;

        var widths = new int[headers.Count];
        for (var c = 0; c < headers.Count; c++)
            widths[c] = headers[c].Length;

        foreach (var row in rows)
        {
            for (var c = 0; c < headers.Count && c < row.Count; c++)
                widths[c] = Math.Max(widths[c], row[c].Length);
        }

        WriteRow(headers, widths, isHeader: true);
        Console.WriteLine(string.Join("  ", widths.Select(w => new string('─', w))));
        foreach (var row in rows)
            WriteRow(row, widths, isHeader: false);
    }

    private static void WriteRow(IReadOnlyList<string> row, int[] widths, bool isHeader)
    {
        var parts = new string[widths.Length];
        for (var c = 0; c < widths.Length; c++)
        {
            var text = c < row.Count ? row[c] : "";
            parts[c] = text.PadRight(widths[c]);
        }

        var line = string.Join("  ", parts);
        if (isHeader)
        {
            Console.WriteLine($"\x1b[1m{line}\x1b[0m");
        }
        else
        {
            Console.WriteLine(line);
        }
    }

    public static string FormatState(InstanceState state) => state switch
    {
        InstanceState.Running => "Running",
        InstanceState.Starting => "Starting",
        InstanceState.NeedsAttention => "Needs attention",
        InstanceState.Backoff => "Backoff",
        InstanceState.Stopping => "Stopping",
        InstanceState.Failed => "Failed",
        _ => "Stopped"
    };

    public static string FormatUptime(DateTimeOffset? startedUtc)
    {
        if (startedUtc is null)
            return "—";
        var span = DateTimeOffset.UtcNow - startedUtc.Value;
        if (span.TotalDays >= 1)
            return $"{(int)span.TotalDays}d {span.Hours}h";
        if (span.TotalHours >= 1)
            return $"{(int)span.TotalHours}h {span.Minutes}m";
        if (span.TotalMinutes >= 1)
            return $"{(int)span.TotalMinutes}m {span.Seconds}s";
        return $"{Math.Max(0, (int)span.TotalSeconds)}s";
    }

    public static string FormatCommand(string executable, IReadOnlyList<string> arguments)
    {
        static string Quote(string s) => s.Contains(' ') || s.Contains('"') ? $"\"{s.Replace("\"", "\\\"")}\"" : s;
        return arguments.Count == 0
            ? Quote(executable)
            : $"{Quote(executable)} {string.Join(' ', arguments.Select(Quote))}";
    }

    public static void Info(string message) => Console.WriteLine(message);
    public static void Success(string message) => Console.WriteLine($"\x1b[32m{message}\x1b[0m");
    public static void Warn(string message) => Console.WriteLine($"\x1b[33m{message}\x1b[0m");
    public static void Error(string message) => Console.Error.WriteLine($"\x1b[31m{message}\x1b[0m");
}
