using System.Runtime.InteropServices;

namespace LiveClaude.Core.Products;

internal sealed record CliPackage(string Version, string Url, string Checksum, string Executable, bool IsArchive = false, string? MirrorUrl = null)
{
    private const string ClaudeReleaseBucket =
        "https://storage.googleapis.com/claude-code-dist-86c565f3-f756-42ad-8dfa-d59b1c096819/claude-code-releases";

    internal static CliPackage? ForProduct(string product, Architecture architecture)
    {
        if (architecture is not (Architecture.X64 or Architecture.Arm64))
            return null;

        var arm = architecture == Architecture.Arm64;
        if (product == ProductIds.Codex)
        {
            const string version = "0.172.0";
            var arch = arm ? "aarch64" : "x86_64";
            var (platform, sha) = (OperatingSystem.IsWindows(), OperatingSystem.IsMacOS(), OperatingSystem.IsLinux(), arm) switch
            {
                (true, _, _, true) => ("pc-windows-msvc", "6aa686d9ac16cc171b8207273ac20eb9321bf3963f2801722045e906c00ea804"),
                (true, _, _, false) => ("pc-windows-msvc", "b723674d7caf26a3f55121a02d6cad8f3ac8ddf5860747a6edde1c904cf593af"),
                (_, true, _, true) => ("apple-darwin", "0970016d48209a09c4039139629ed79b4a31c5e3d864e792c043419d98fa6466"),
                (_, true, _, false) => ("apple-darwin", "b5e94828f45171f13d81de2b96cae05c0b7e6a7f2f7d3c9d4e748be3d3906c02"),
                (_, _, true, true) => ("unknown-linux-musl", "faf17b8071927f33346a805dc8cb45de4e08c0d75cf0e5e68cecddca28b8861e"),
                (_, _, true, false) => ("unknown-linux-musl", "63e3b00065ed7f62166d0522e17f663cb866a31d80d03e63365482ed34a1d991"),
                _ => ("", "")
            };
            return platform.Length == 0 ? null : new(version,
                $"https://github.com/openai/codex/releases/download/rust-v{version}/codex-package-{arch}-{platform}.tar.gz",
                sha, OperatingSystem.IsWindows() ? "bin/codex.exe" : "bin/codex", IsArchive: true);
        }

        if (product == ProductIds.Cursor)
        {
            const string version = "2026.12.10-bbb5732";
            var platform = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "darwin" :
                OperatingSystem.IsLinux() ? "linux" : null;
            if (platform is null)
                return null;

            var archive = OperatingSystem.IsWindows() ? "agent-cli-package.zip" : "agent-cli-package.tar.gz";
            var url = $"https://downloads.cursor.com/lab/{version}/{platform}/{(arm ? "arm64" : "x64")}/{archive}";
            var executable = OperatingSystem.IsWindows() ? "dist-package/node.exe" : "dist-package/cursor-agent";
            // The vendor publishes a .sha256 beside each archive.
            var sha = (platform, arm) switch
            {
                ("windows", true) => "0e29c5030c7151e4835ab76a763731d46bdebf6f3589967f13db59fe119977b6",
                ("windows", false) => "08e09455787ce33d6acde2095e7ebb6f815f0c46028cb99c97c5a9a59da1e39d",
                ("darwin", true) => "cf50ffd75dd14682be97ccb03c7482c683afeab02b482fb9cee70cfb5602637f",
                ("darwin", false) => "3a872d61bac269dac38c68c37ab735d2a496ceced73423b6407f690b3a6af95d",
                (_, true) => "867102a8c063f1dff9333c443eb7f04a4c3a446bae9a4f03227d63afa70395cc",
                _ => "05cc4609d415b89d2ef087739d98c08c1cef8e01f96ffaf8ead766bab7794df5"
            };
            return new(version, url, sha, executable, IsArchive: true);
        }

        if (product == ProductIds.Claude && (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()))
        {
            const string version = "2.1.330";
            var platform = $"{(OperatingSystem.IsMacOS() ? "darwin" : "linux")}-{(arm ? "arm64" : "x64")}";
            var release = $"https://downloads.claude.ai/claude-code-releases/{version}";
            // Pinned from the vendor's release manifest.
            var sha = (OperatingSystem.IsMacOS(), arm) switch
            {
                (true, true) => "f7c5093b9dd6560d08af28bc27b123fb55091deae3180ac39df199522da86815",
                (true, false) => "bbed99bb8a39bb3f94389c5c99d3d02cb75f3f983b5d1bc40b1b0d1efca84713",
                (false, true) => "6016f90cac783e367fb1aa97c768a2efb94a0128a5b46b70fb3d8fcbbd9dd444",
                _ => "f390eaa0814e6a1bff74cbb47acb74cb9c89d30ced809fe0af5af00c7bfe8ebb"
            };
            return new(version, $"{ClaudeReleaseBucket}/{version}/{platform}/claude", sha, "claude",
                MirrorUrl: $"{release}/{platform}/claude");
        }

        if (product == ProductIds.Antigravity && (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()))
        {
            const string version = "1.5.18";
            var platform = OperatingSystem.IsMacOS() ? "darwin" : "linux";
            var family = OperatingSystem.IsMacOS() ? "mac" : "linux";
            // SHA-512 digests for the upstream binaries recorded by antigravity-nix.
            var sha = (OperatingSystem.IsMacOS(), arm) switch
            {
                (true, true) => "d10e124f5eb4da94ebb6c494cd2e7b38744f9f66e8e87145d2cbad1cbd3c4160fd88a79cd4220dfce7c9da0ddead652346bcc839914575f6447438ae8d1d5dcc",
                (true, false) => "c6ab39b41511ee0951223b6c178e0571e83105800701041d9abc520161ef0381724425ec6e9273fbc609411941c8986ed9aafd711b1a3f86857c705efe3ac2a0",
                (false, true) => "6c59cbce5a7632083dd4ef594296e52ce0abdc12f8b4ecb55523e093748cf178f8f8383d7e51e9ed7859ea6e46c83a43a7b46364b0e033dd13afb24d6bfbe4c8",
                _ => "ef379ec869719112f696e8c7cfddf776618712e58fc38e53df80801d6528abb4677782c7c8778f9c09c9123fa44c2c32675d228c06f2a8f7a8f4214e75f5bb26"
            };
            return new(version,
                $"https://storage.googleapis.com/antigravity-public/antigravity-cli/{version}-6386224290725888/{platform}-{(arm ? "arm" : "x64")}/cli_{family}_{(arm ? "arm64" : "x64")}.tar.gz",
                sha, "antigravity", IsArchive: true);
        }

        // Portable binaries and hashes published in Microsoft's WinGet manifests.
        if (OperatingSystem.IsWindows() && product == ProductIds.Claude)
        {
            const string version = "2.1.330";
            var asset = $"{version}/win32-{(arm ? "arm64" : "x64")}/claude.exe";
            return new(version, $"{ClaudeReleaseBucket}/{asset}",
                arm ? "782519C6241A2BEDFD4C0D225D59D5095B895037AE7CD2A14A12F5BC5DCBA1C3"
                    : "FA797C1BC7D4A3511DA42622BAE53A2B7F1276AE328C668F2BFEF44635301CAA",
                "claude.exe", MirrorUrl: $"https://downloads.claude.ai/claude-code-releases/{asset}");
        }

        if (OperatingSystem.IsWindows() && product == ProductIds.Antigravity)
        {
            const string version = "1.5.18";
            return new(version,
                $"https://storage.googleapis.com/antigravity-public/antigravity-cli/{version}-6386224290725888/windows-{(arm ? "arm/cli_windows_arm64.exe" : "x64/cli_windows_x64.exe")}",
                arm ? "3700B2B109BC83E30ABDF72A70ED26F1FB630B70EDAA088A8B57B137E9F87BA5"
                    : "A3C1DA45993AFFF85849D15C0C0BDFEF1EED8D048489F9C03F046EC3F8D3221D",
                "agy.exe");
        }

        return null;
    }
}
