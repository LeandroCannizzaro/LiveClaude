using LiveClaude.Core.Model;
using LiveClaude.Core.Products;

namespace LiveClaude.App;

/// <summary>
/// Product-agnostic entry point for interactive agent sign-in. Resolves a login <see cref="Abstractions.LaunchPlan"/>
/// from <see cref="IAgentAuth"/> and opens it in the embedded terminal (UI process identity).
/// </summary>
public sealed class InteractiveLoginHost
{
    private readonly Func<AppConfig> _config;
    private readonly Action<string, string[], string?, IReadOnlyDictionary<string, string>?> _openTerminal;

    public InteractiveLoginHost(Func<AppConfig> config, Action<string, string[], string?, IReadOnlyDictionary<string, string>?> openTerminal)
    {
        _config = config;
        _openTerminal = openTerminal;
    }

    /// <summary>Products that can run an interactive login in the terminal.</summary>
    public IReadOnlyList<IAgentProduct> LoginCapableProducts =>
        ProductHost.All
            .Where(p => p.AsAuth() is { SupportsInteractiveLogin: true })
            .ToList();

    /// <summary>
    /// Starts interactive login for <paramref name="productId"/>. Returns false when the product
    /// cannot login or the CLI is missing (after showing a warning).
    /// </summary>
    public async Task<bool> StartLoginAsync(string productId, string? workingDirectory = null,
        IReadOnlyDictionary<string, string>? environment = null, Action<string>? reportStatus = null)
    {
        var product = ProductHost.TryGet(productId);
        var auth = product.AsAuth();
        if (product is null || auth is null || !auth.SupportsInteractiveLogin)
        {
            await Dialogs.ShowWarningAsync(
                "This agent product does not support interactive sign-in from LiveClaude.",
                "Sign in");
            return false;
        }

        var config = _config();
        var directory = string.IsNullOrWhiteSpace(workingDirectory)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : workingDirectory.Trim();

        reportStatus?.Invoke($"Preparing {product.DisplayName} sign-in…");
        var cliError = await ManagedCli.EnsureAvailableAsync(
            product,
            config,
            report: null,
            onProgress: p => reportStatus?.Invoke(p.Message));
        if (cliError is not null)
        {
            await Dialogs.ShowWarningAsync(cliError, $"Sign in — {product.DisplayName}");
            return false;
        }

        var plan = auth.BuildLoginLaunch(config, directory);
        if (plan is null)
        {
            await Dialogs.ShowWarningAsync(
                $"{product.DisplayName} CLI was not found. Set its path in Settings → Products, or install it first.",
                $"Sign in — {product.DisplayName}");
            return false;
        }

        var terminalEnvironment = new Dictionary<string, string>(
            environment ?? plan.Environment, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in plan.Environment)
            terminalEnvironment[key] = value;

        plan = ManagedCli.PrepareLaunch(productId, plan with { Environment = terminalEnvironment });
        _openTerminal(plan.WorkingDirectory, plan.Arguments.ToArray(), plan.ExecutablePath, plan.Environment);
        return true;
    }
}
