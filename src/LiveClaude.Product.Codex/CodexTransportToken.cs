using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace LiveClaude.Product.Codex;

internal static class CodexTransportToken
{
    public static string GetOrCreate(string configDirectory, string sessionId)
    {
        var directory = Path.Combine(configDirectory, "codex-tokens");
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(directory);
        else
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var fileName = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sessionId.ToUpperInvariant())));
        var path = Path.Combine(directory, fileName + ".txt");
        if (File.Exists(path))
            return path;

        var temporaryPath = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = OperatingSystem.IsWindows() ? OpenWindowsFile(temporaryPath) : OpenUnixFile(temporaryPath))
                stream.Write(Encoding.ASCII.GetBytes(Convert.ToHexString(RandomNumberGenerator.GetBytes(32))));

            try
            {
                File.Move(temporaryPath, path);
            }
            catch (IOException) when (File.Exists(path))
            {
                // A concurrent save already published the token for this session.
            }

            return path;
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    [SupportedOSPlatform("windows")]
    private static FileStream OpenWindowsFile(string path)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User ?? throw new InvalidOperationException("The supervisor has no Windows user SID.");
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl, AccessControlType.Allow));
        return new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.None, 4096,
            FileOptions.None, security);
    }

    [UnsupportedOSPlatform("windows")]
    private static FileStream OpenUnixFile(string path) => new(path, new FileStreamOptions
    {
        Mode = FileMode.CreateNew,
        Access = FileAccess.Write,
        UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
    });
}
