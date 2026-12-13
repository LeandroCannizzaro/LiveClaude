using System.Text.Json.Serialization;

namespace LiveClaude.Core.Model;

public sealed class CodexProductSettings : CliProductSettings
{
    public bool DeviceLogin { get; set; }

    public CodexProductSettings Clone() => (CodexProductSettings)MemberwiseClone();
}

public sealed class CodexSessionOptions
{
    public bool UseNativeRemoteControl { get; set; }
    public int Port { get; set; } = 4500;
    public string TokenFile { get; set; } = "";
    public string Model { get; set; } = "";
    public string Effort { get; set; } = "";
    public string SandboxMode { get; set; } = "";
    public string WindowsSandbox { get; set; } = "";
    public string ApprovalPolicy { get; set; } = "";
    public List<string> ExtraDirectories { get; set; } = [];
    public bool UseLocalWorktree { get; set; }
    public bool ContinuePrevious { get; set; }
    public string ThreadId { get; set; } = "";

    [JsonIgnore]
    public string Endpoint => $"ws://127.0.0.1:{Port}";

    public CodexSessionOptions Clone()
    {
        var clone = (CodexSessionOptions)MemberwiseClone();
        clone.ExtraDirectories = [.. ExtraDirectories];
        return clone;
    }

    public bool HasSameServerOptions(CodexSessionOptions other) =>
        UseNativeRemoteControl == other.UseNativeRemoteControl &&
        Port == other.Port && TokenFile == other.TokenFile && Model == other.Model &&
        Effort == other.Effort && SandboxMode == other.SandboxMode && WindowsSandbox == other.WindowsSandbox &&
        ApprovalPolicy == other.ApprovalPolicy &&
        ExtraDirectories.SequenceEqual(other.ExtraDirectories, StringComparer.Ordinal);
}
