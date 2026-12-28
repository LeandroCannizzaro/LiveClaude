using System.Collections.Concurrent;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using LiveClaude.Abstractions;
using LiveClaude.Core.Model;

namespace LiveClaude.Core.Products;

public static class ManagedCli
{
    private static readonly HttpClient Http = new();
    private static readonly ConcurrentDictionary<string, CliInstallProgress> ActiveInstalls = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raised whenever any managed CLI installation changes phase or download progress.</summary>
    public static event Action<CliInstallProgress>? ProgressChanged;

    public static CliInstallProgress? GetActiveInstall(string productId) =>
        ActiveInstalls.TryGetValue(productId, out var progress) ? progress : null;

    private static void PublishProgress(CliInstallProgress progress, Action<CliInstallProgress>? onProgress)
    {
        if (progress.Phase is CliInstallPhase.Available or CliInstallPhase.Failed)
            ActiveInstalls.TryRemove(progress.ProductId, out _);
        else
            ActiveInstalls[progress.ProductId] = progress;

        onProgress?.Invoke(progress);
        ProgressChanged?.Invoke(progress);
    }

    public static bool IsAvailable(string productId) => GetPackage(productId) is not null;

    public static string? Resolve(string productId, CliProductSettings settings, Func<string?, string?> findExternal) =>
        settings.EffectiveSource switch
        {
            CliSource.External => ResolveExternal(settings.Path, findExternal),
            CliSource.Managed => Installed(productId)?.Path,
            _ => findExternal(null) ?? Installed(productId)?.Path
        };

    private static string? ResolveExternal(string? configuredPath, Func<string?, string?> findExternal)
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
            return findExternal(null);

        var found = findExternal(configuredPath);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        try
        {
            return found is not null && string.Equals(Path.GetFullPath(found), Path.GetFullPath(configuredPath), comparison)
                ? found : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    public static IReadOnlyList<DiscoveredCli> List(string productId, IEnumerable<DiscoveredCli> external)
    {
        var installs = external.ToList();
        if (Installed(productId) is { } managed && !installs.Any(install =>
                string.Equals(install.Path, managed.Path, OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
            installs.Add(managed);
        return installs;
    }

    public static bool IsManaged(string productId, string executable)
    {
        if (GetPackage(productId) is null || !Path.IsPathFullyQualified(executable))
            return false;

        try
        {
            var relative = Path.GetRelativePath(ProductDirectory(productId), executable);
            return !Path.IsPathRooted(relative) && !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && relative is not ("." or "..");
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    public static LaunchPlan PrepareLaunch(string productId, LaunchPlan plan)
    {
        if (IsManaged(productId, plan.ExecutablePath))
            return PrepareManagedLaunch(productId, plan);

        return OperatingSystem.IsWindows() && productId == ProductIds.Cursor
            ? PrepareExternalCursorLaunch(plan) : plan;
    }

    private static LaunchPlan PrepareManagedLaunch(string productId, LaunchPlan plan)
    {
        var environment = new Dictionary<string, string>(plan.Environment, StringComparer.OrdinalIgnoreCase);
        if (productId == ProductIds.Claude)
            environment["DISABLE_UPDATES"] = "1";
        if (productId == ProductIds.Antigravity)
            environment["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true";

        var prepared = plan with { Environment = environment };
        return OperatingSystem.IsWindows() && productId == ProductIds.Cursor
            ? PrepareCursorNodeLaunch(prepared, plan.ExecutablePath, "cursor-agent.cmd")
            : prepared;
    }

    private static LaunchPlan PrepareExternalCursorLaunch(LaunchPlan plan)
    {
        var name = Path.GetFileName(plan.ExecutablePath);
        if (!new[] { "agent.cmd", "agent.ps1", "cursor-agent.cmd", "cursor-agent.ps1" }
                .Contains(name, StringComparer.OrdinalIgnoreCase))
            return plan;

        var directory = Path.GetDirectoryName(Path.GetFullPath(plan.ExecutablePath))!;
        if (HasCursorRuntime(directory))
            return PrepareCursorNodeLaunch(plan, Path.Combine(directory, "node.exe"), name);

        var versions = Path.Combine(directory, "versions");
        if (!File.Exists(Path.Combine(directory, "cursor-agent.cmd")) || !Directory.Exists(versions))
            return plan;

        var version = Directory.EnumerateDirectories(versions)
            .Where(path => char.IsAsciiDigit(Path.GetFileName(path)[0]) && HasCursorRuntime(path))
            .OrderDescending(StringComparer.OrdinalIgnoreCase).FirstOrDefault();

        return version is null ? plan : PrepareCursorNodeLaunch(plan, Path.Combine(version, "node.exe"), name);
    }

    private static bool HasCursorRuntime(string directory) =>
        File.Exists(Path.Combine(directory, "node.exe")) && File.Exists(Path.Combine(directory, "index.js"));

    private static LaunchPlan PrepareCursorNodeLaunch(LaunchPlan plan, string node, string invokedAs)
    {
        // The vendor shim invokes the bundled Node with index.js. Use the same entry point
        // directly so the PTY receives the arguments without involving a command shell.
        var entryPoint = Path.Combine(Path.GetDirectoryName(node)!, "index.js");
        var environment = new Dictionary<string, string>(plan.Environment, StringComparer.OrdinalIgnoreCase)
        {
            ["CURSOR_INVOKED_AS"] = invokedAs
        };
        return plan with { ExecutablePath = node, Arguments = [entryPoint, .. plan.Arguments], Environment = environment };
    }

    public static Task<string?> EnsureAvailableAsync(IAgentProduct product, AppConfig config,
        Action<string>? report = null, CancellationToken cancellationToken = default, bool update = false) =>
        EnsureAvailableAsync(product, config, report, onProgress: null, cancellationToken, update);

    public static async Task<string?> EnsureAvailableAsync(IAgentProduct product, AppConfig config,
        Action<string>? report, Action<CliInstallProgress>? onProgress, CancellationToken cancellationToken = default, bool update = false)
    {
        if (!update && product.ResolveExecutable(config) is not null)
            return null;

        var settings = config.Products.ForProduct(product.Id);
        if (settings is null || settings.EffectiveSource == CliSource.External)
            return $"No {product.DisplayName} CLI found. Check the executable path in Settings → Products.";

        var package = GetPackage(product.Id);
        if (package is null)
            return $"Managed installation for {product.DisplayName} is unavailable on this platform. Select an external CLI in Settings → Products.";

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        void Report(CliInstallProgress progress)
        {
            PublishProgress(progress, onProgress);
            report?.Invoke(progress.Message);
        }

        try
        {
            Report(new CliInstallProgress(
                product.Id,
                product.DisplayName,
                package.Version,
                CliInstallPhase.Resolving,
                $"Resolving {product.DisplayName} CLI {package.Version} ({RuntimeInformation.ProcessArchitecture})…"));

            await InstallAsync(ProductDirectory(product.Id), product.Id, product.DisplayName, package, update, Report, timeout.Token)
                .ConfigureAwait(false);

            if (Installed(product.Id) is null)
            {
                var missing = $"The managed {product.DisplayName} CLI is missing after installation. Try again.";
                Report(new CliInstallProgress(product.Id, product.DisplayName, package.Version, CliInstallPhase.Failed, missing));
                return missing;
            }

            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            var msg = $"Installing {product.DisplayName} CLI timed out. Try again.";
            Report(new CliInstallProgress(product.Id, product.DisplayName, package.Version, CliInstallPhase.Failed, msg));
            return msg;
        }
        catch (OperationCanceledException)
        {
            var msg = $"Installing {product.DisplayName} CLI was cancelled.";
            Report(new CliInstallProgress(product.Id, product.DisplayName, package.Version, CliInstallPhase.Failed, msg));
            throw;
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or UnauthorizedAccessException
                                       or System.ComponentModel.Win32Exception or InvalidOperationException or InvalidDataException)
        {
            var msg = $"Installing {product.DisplayName} CLI failed: {ex.Message}";
            Report(new CliInstallProgress(product.Id, product.DisplayName, package.Version, CliInstallPhase.Failed, msg));
            return msg;
        }
    }

    private static CliPackage? GetPackage(string productId) =>
        CliPackage.ForProduct(productId, RuntimeInformation.ProcessArchitecture);

    private static string ProductDirectory(string productId)
    {
        // Use the executing account's profile, even when the config is shared with a system service.
        var home = Environment.GetFolderPath(OperatingSystem.IsWindows()
            ? Environment.SpecialFolder.LocalApplicationData : Environment.SpecialFolder.UserProfile);
        if (!Path.IsPathFullyQualified(home))
            throw new InvalidOperationException("The account has no usable local data directory.");

        return OperatingSystem.IsWindows()
            ? Path.Combine(home, "LiveClaude", "cli", productId)
            : Path.Combine(home, ".local", "share", "LiveClaude", "cli", productId);
    }

    private static string VersionDirectory(string root, string version) =>
        Path.Combine(root, $"{version}-{RuntimeInformation.ProcessArchitecture}");

    private static string ActiveVersionFile(string root) =>
        Path.Combine(root, $"active-{RuntimeInformation.ProcessArchitecture}.txt");

    private static DiscoveredCli? Installed(string productId, string? installationRoot = null)
    {
        var package = GetPackage(productId);
        if (package is null)
            return null;

        try
        {
            var root = installationRoot ?? ProductDirectory(productId);
            var active = ActiveVersionFile(root);
            if (!File.Exists(active))
                return null;

            // Readers may race an activation on Windows, so allow renaming the pointer while open.
            using var stream = new FileStream(active, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var version = reader.ReadLine();
            if (string.IsNullOrEmpty(version) || !version.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-'))
                return null;

            var executable = Path.Combine(VersionDirectory(root, version), package.Executable);
            return File.Exists(executable) ? new DiscoveredCli(executable, version, "Managed by LiveClaude") : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    private static async Task InstallAsync(
        string root,
        string productId,
        string displayName,
        CliPackage package,
        bool update,
        Action<CliInstallProgress> report,
        CancellationToken ct)
    {
        Directory.CreateDirectory(root);
        await using var installLock = await AcquireLockAsync(
            Path.Combine(root, ".install.lock"),
            () => report(new CliInstallProgress(
                productId,
                displayName,
                package.Version,
                CliInstallPhase.WaitingForLock,
                $"Waiting for another {displayName} CLI installation…")),
            ct).ConfigureAwait(false);

        if (Installed(productId, root) is { } installed && (!update || installed.Version == package.Version))
        {
            report(new CliInstallProgress(
                productId,
                displayName,
                installed.Version,
                CliInstallPhase.Available,
                $"{displayName} CLI {installed.Version} is available."));
            return;
        }

        // Stage under the destination root so publishing never crosses filesystems.
        var staging = Path.Combine(root, $".staging-{Guid.NewGuid():N}");
        var payload = Path.Combine(staging, "package");
        Directory.CreateDirectory(payload);
        try
        {
            var expected = package.Checksum;
            var download = Path.Combine(staging, "download");
            try
            {
                await DownloadAsync(package.Url, download, productId, displayName, package.Version, usingMirror: false, report, ct)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (package.MirrorUrl is { } mirror && !ct.IsCancellationRequested &&
                                       (ex is HttpRequestException or IOException))
            {
                await DownloadAsync(mirror, download, productId, displayName, package.Version, usingMirror: true, report, ct)
                    .ConfigureAwait(false);
            }

            report(new CliInstallProgress(
                productId,
                displayName,
                package.Version,
                CliInstallPhase.VerifyingChecksum,
                $"Verifying {displayName} CLI {package.Version} checksum…"));

            await using (var downloaded = File.OpenRead(download))
            {
                var sha = expected.Length == 128
                    ? await SHA512.HashDataAsync(downloaded, ct).ConfigureAwait(false)
                    : await SHA256.HashDataAsync(downloaded, ct).ConfigureAwait(false);
                if (!Convert.ToHexString(sha).Equals(expected, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The downloaded package did not match its published checksum.");
            }

            report(new CliInstallProgress(
                productId,
                displayName,
                package.Version,
                CliInstallPhase.Extracting,
                package.IsArchive || package.Url.EndsWith(".zip", StringComparison.Ordinal)
                    ? $"Extracting {displayName} CLI {package.Version}…"
                    : $"Copying {displayName} CLI {package.Version}…"));

            var executable = Path.Combine(payload, package.Executable);
            if (package.Url.EndsWith(".zip", StringComparison.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                ZipFile.ExtractToDirectory(download, payload);
                ct.ThrowIfCancellationRequested();
            }
            else if (package.IsArchive)
            {
                await using var archive = new GZipStream(File.OpenRead(download), CompressionMode.Decompress);
                await TarFile.ExtractToDirectoryAsync(archive, payload, overwriteFiles: false, cancellationToken: ct).ConfigureAwait(false);
            }
            else
            {
                File.Copy(download, executable);
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            if (!File.Exists(executable))
                throw new InvalidDataException("The package did not contain the expected executable.");

            report(new CliInstallProgress(
                productId,
                displayName,
                package.Version,
                CliInstallPhase.VerifyingExecutable,
                $"Verifying {displayName} CLI {package.Version} executable…"));

            var probe = PrepareManagedLaunch(productId, new LaunchPlan(executable, ["--version"], payload,
                new Dictionary<string, string>()));
            var version = await ProcessRunner.RunAsync(probe.ExecutablePath, probe.Arguments, payload, ct, probe.Environment)
                .ConfigureAwait(false);
            if (!version.Success || !version.Combined.Contains(package.Version, StringComparison.Ordinal))
                throw new InvalidDataException("The installed executable did not report the expected version.");

            var destination = VersionDirectory(root, package.Version);
            if (Directory.Exists(destination))
            {
                if (File.Exists(Path.Combine(destination, package.Executable)))
                {
                    // A previous attempt may have completed the directory move before activation.
                    await PublishVersionAsync(staging, root, package.Version, ct).ConfigureAwait(false);
                    report(new CliInstallProgress(
                        productId,
                        displayName,
                        package.Version,
                        CliInstallPhase.Available,
                        $"{displayName} CLI {package.Version} is ready."));
                    return;
                }

                Directory.Move(destination, Path.Combine(staging, "incomplete"));
            }

            Directory.Move(payload, destination);
            await PublishVersionAsync(staging, root, package.Version, ct).ConfigureAwait(false);
            report(new CliInstallProgress(
                productId,
                displayName,
                package.Version,
                CliInstallPhase.Available,
                $"{displayName} CLI {package.Version} is ready."));
        }
        finally
        {
            TryRemove(staging);
        }
    }

    private static async Task PublishVersionAsync(string staging, string root, string version, CancellationToken ct)
    {
        var pointer = Path.Combine(staging, "active.txt");
        await File.WriteAllTextAsync(pointer, version, ct).ConfigureAwait(false);
        File.Move(pointer, ActiveVersionFile(root), overwrite: true);
    }

    private static async Task DownloadAsync(
        string url,
        string destination,
        string productId,
        string displayName,
        string version,
        bool usingMirror,
        Action<CliInstallProgress> report,
        CancellationToken ct)
    {
        const int maxAttempts = 4;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var file = new FileInfo(destination);
                var offset = file.Exists ? file.Length : 0;
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (offset > 0)
                    request.Headers.Range = new RangeHeaderValue(offset, null);

                using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && offset > 0)
                {
                    File.Delete(destination);
                    throw new IOException("The download could not be resumed.");
                }
                response.EnsureSuccessStatusCode();

                var append = response.StatusCode == HttpStatusCode.PartialContent && offset > 0;
                if (response.StatusCode == HttpStatusCode.PartialContent &&
                    response.Content.Headers.ContentRange?.From != offset)
                    throw new InvalidDataException("The server returned an unexpected download range.");

                long? totalBytes = response.StatusCode == HttpStatusCode.PartialContent
                    ? response.Content.Headers.ContentRange?.Length
                      ?? (response.Content.Headers.ContentLength is { } cl ? offset + cl : null)
                    : response.Content.Headers.ContentLength;

                long received = append ? offset : 0;
                var prefix = usingMirror
                    ? "Downloading (mirror)"
                    : append
                        ? "Resuming download"
                        : "Downloading";

                string FormatDownloadMessage(long bytes) => totalBytes is > 0
                    ? $"{prefix} {displayName} CLI {version} ({CliInstallProgress.FormatBytes(bytes)} / {CliInstallProgress.FormatBytes(totalBytes.Value)})…"
                    : $"{prefix} {displayName} CLI {version} ({CliInstallProgress.FormatBytes(bytes)})…";

                report(new CliInstallProgress(
                    productId,
                    displayName,
                    version,
                    CliInstallPhase.Downloading,
                    FormatDownloadMessage(received),
                    received,
                    totalBytes,
                    append,
                    usingMirror));

                var lastReportTick = Environment.TickCount64;

                await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var output = new FileStream(destination, append ? FileMode.Append : FileMode.Create,
                    FileAccess.Write, FileShare.None, bufferSize: 64 * 1024, FileOptions.Asynchronous);
                var buffer = new byte[64 * 1024];
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
                while (true)
                {
                    idle.CancelAfter(TimeSpan.FromSeconds(45));
                    var read = await input.ReadAsync(buffer, idle.Token).ConfigureAwait(false);
                    idle.CancelAfter(Timeout.InfiniteTimeSpan);
                    if (read == 0)
                    {
                        report(new CliInstallProgress(
                            productId,
                            displayName,
                            version,
                            CliInstallPhase.Downloading,
                            FormatDownloadMessage(received),
                            received,
                            totalBytes,
                            append,
                            usingMirror));
                        return;
                    }

                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    received += read;

                    var now = Environment.TickCount64;
                    if (now - lastReportTick >= 100)
                    {
                        lastReportTick = now;
                        report(new CliInstallProgress(
                            productId,
                            displayName,
                            version,
                            CliInstallPhase.Downloading,
                            FormatDownloadMessage(received),
                            received,
                            totalBytes,
                            append,
                            usingMirror));
                    }
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested &&
                                       (ex is HttpRequestException { StatusCode: null } or IOException or OperationCanceledException or ObjectDisposedException))
            {
                if (attempt == maxAttempts)
                    throw new IOException("The connection was interrupted while downloading the package.", ex);

                await Task.Delay(TimeSpan.FromSeconds(attempt), ct).ConfigureAwait(false);
            }
            catch (ObjectDisposedException) when (ct.IsCancellationRequested)
            {
                ct.ThrowIfCancellationRequested();
                throw;
            }
        }
    }

    private static async Task<FileStream> AcquireLockAsync(string path, Action onWaiting, CancellationToken ct)
    {
        var notified = false;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                if (!notified)
                {
                    notified = true;
                    onWaiting();
                }

                await Task.Delay(250, ct).ConfigureAwait(false);
            }
        }
    }

    private static void TryRemove(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Cleanup must not hide an installation failure.
        }
    }
}
