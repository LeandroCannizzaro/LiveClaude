using LiveClaude.Abstractions;

namespace LiveClaude.Product.Codex;

internal sealed class CodexOutputInterpreter : IOutputInterpreter
{
    public bool AllowRawTerminalOutput => false;
    private const string RemoteReady = "This machine is available for remote control as ";

    public OutputSignal Classify(string text)
    {
        if (text.Contains(RemoteReady, StringComparison.Ordinal))
            return OutputSignal.Ready;
        if (text.Contains("Do you trust", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("trust this directory", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("trust the contents", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("untrusted directory", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("workspace trust", StringComparison.OrdinalIgnoreCase))
            return OutputSignal.TrustPrompt;
        return OutputSignal.None;
    }

    public string Describe(OutputSignal signal) => signal switch
    {
        OutputSignal.TrustPrompt => "Codex is asking to trust this directory. Confirm trust or open the Terminal tab.",
        _ => ""
    };
    public string? FindSessionUrl(string text) => null;
    public string StripAnsi(string text) => text;

    // App-server can include user data in diagnostics. Publish only bounded, recognizable errors.
    public IEnumerable<string> ToLogLines(string chunk)
    {
        if (Classify(chunk) == OutputSignal.Ready)
            yield return "Codex Remote Control is connected.";
        else if (chunk.Contains("and still connecting.", StringComparison.Ordinal))
            yield return "Codex Remote Control is still connecting.";
        else if (chunk.Contains("but the connection is errored.", StringComparison.Ordinal))
            yield return "Codex Remote Control could not connect. Check ChatGPT sign-in and remote access for the workspace.";
        else if (chunk.Contains("address already in use", StringComparison.OrdinalIgnoreCase))
            yield return "Codex could not bind its local port because it is already in use.";
        else if (chunk.Contains("failed to load configuration", StringComparison.OrdinalIgnoreCase))
            yield return "Codex could not load its configuration. Check your Codex config and session settings.";
        else if (chunk.Contains("auth error code: invalid_api_key", StringComparison.OrdinalIgnoreCase) ||
                 chunk.Contains("auth error code: token_expired", StringComparison.OrdinalIgnoreCase))
            yield return "Codex rejected its OpenAI credentials. Check sign-in as the account running the supervisor.";
    }
}
