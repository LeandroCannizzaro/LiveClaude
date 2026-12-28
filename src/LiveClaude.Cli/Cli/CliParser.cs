namespace LiveClaude.Cli.Cli;

/// <summary>
/// Parses command-line arguments into positional tokens, valued options (<c>--key val</c> or
/// <c>--key=val</c>) and boolean flags.
/// </summary>
public sealed class CliArgs
{
    private readonly List<string> _positionals = new();
    private readonly Dictionary<string, List<string>> _options = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _flags = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> Positionals => _positionals;

    public bool Json => HasFlag("json");
    public bool InProcess => HasFlag("in-process");
    public bool Yes => HasFlag("yes") || HasFlag("y");
    public bool Help => HasFlag("help") || HasFlag("h");

    public string? Positional(int index) =>
        index >= 0 && index < _positionals.Count ? _positionals[index] : null;

    public bool HasFlag(string name) => _flags.Contains(Normalize(name));

    public string? Option(string name)
    {
        var key = Normalize(name);
        return _options.TryGetValue(key, out var list) && list.Count > 0 ? list[^1] : null;
    }

    public IReadOnlyList<string> Options(string name)
    {
        var key = Normalize(name);
        return _options.TryGetValue(key, out var list) ? list : Array.Empty<string>();
    }

    public int? IntOption(string name) =>
        int.TryParse(Option(name), out var v) ? v : null;

    public double? DoubleOption(string name) =>
        double.TryParse(Option(name), System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;

    public bool? BoolOption(string name)
    {
        var raw = Option(name);
        if (raw is null)
            return HasFlag(name) ? true : null;

        return raw.ToLowerInvariant() switch
        {
            "1" or "true" or "yes" or "on" => true,
            "0" or "false" or "no" or "off" => false,
            _ => null
        };
    }

    public static CliArgs Parse(string[] args, IReadOnlySet<string>? valueOptions = null)
    {
        var result = new CliArgs();
        var endOfOptions = false;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (endOfOptions)
            {
                result._positionals.Add(arg);
                continue;
            }

            if (arg == "--")
            {
                endOfOptions = true;
                continue;
            }

            if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                var body = arg[2..];
                var eq = body.IndexOf('=');
                if (eq >= 0)
                {
                    var key = Normalize(body[..eq]);
                    var val = body[(eq + 1)..];
                    AddOption(result._options, key, val);
                }
                else
                {
                    var key = Normalize(body);
                    if (valueOptions is not null && valueOptions.Contains(key) && i + 1 < args.Length)
                    {
                        AddOption(result._options, key, args[++i]);
                    }
                    else if (valueOptions is null && i + 1 < args.Length && !args[i + 1].StartsWith("-", StringComparison.Ordinal))
                    {
                        // Heuristic when caller didn't supply a schema: only consume if not a known standalone flag.
                        if (!IsGlobalFlag(key))
                            AddOption(result._options, key, args[++i]);
                        else
                            result._flags.Add(key);
                    }
                    else
                    {
                        result._flags.Add(key);
                    }
                }
                continue;
            }

            if (arg.StartsWith("-", StringComparison.Ordinal) && arg.Length > 1)
            {
                foreach (var ch in arg[1..])
                    result._flags.Add(ch.ToString());
                continue;
            }

            result._positionals.Add(arg);
        }

        return result;
    }

    private static bool IsGlobalFlag(string key) =>
        key is "json" or "in-process" or "yes" or "help" or "force" or "all" or "follow"
            or "sandbox" or "verbose" or "enabled" or "autostart" or "continue" or "create-session"
            or "no-boot" or "no-start-before-sign-in" or "version";

    private static string Normalize(string name) => name.TrimStart('-').ToLowerInvariant();

    private static void AddOption(Dictionary<string, List<string>> map, string key, string value)
    {
        if (!map.TryGetValue(key, out var list))
        {
            list = new List<string>();
            map[key] = list;
        }
        list.Add(value);
    }
}
