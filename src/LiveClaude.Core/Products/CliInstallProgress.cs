using System.Text.Json.Serialization;

namespace LiveClaude.Core.Products;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CliInstallPhase
{
    Resolving,
    WaitingForLock,
    Downloading,
    VerifyingChecksum,
    Extracting,
    VerifyingExecutable,
    Available,
    Failed
}

/// <summary>
/// Real-time progress for a managed CLI installation or update, propagated both to direct
/// callers and over IPC so concurrent sessions on the same provider can follow one install.
/// </summary>
public sealed record CliInstallProgress(
    string ProductId,
    string ProductDisplayName,
    string? Version,
    CliInstallPhase Phase,
    string Message,
    long BytesReceived = 0,
    long? TotalBytes = null,
    bool IsResumed = false,
    bool UsingMirror = false)
{
    public double? ProgressPercent =>
        TotalBytes is > 0
            ? Math.Clamp(BytesReceived * 100.0 / TotalBytes.Value, 0.0, 100.0)
            : null;

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
            return $"{bytes} B";
        if (bytes < 1024 * 1024)
            return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024 * 1024)
            return $"{bytes / (1024.0 * 1024.0):F1} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
    }
}
