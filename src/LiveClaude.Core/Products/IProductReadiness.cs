using LiveClaude.Abstractions;
using LiveClaude.Core.Model;

namespace LiveClaude.Core.Products;

/// <summary>Products whose readiness can be verified independently of terminal output.</summary>
public interface IProductReadiness
{
    bool UsesReadinessProbe(SessionConfig session) => true;
    Task WaitUntilReadyAsync(SessionConfig session, CancellationToken cancellationToken);
}

/// <summary>A startup requirement that must be resolved before retrying.</summary>
public sealed class ProductStartException(string message, OutputSignal signal = OutputSignal.None) : Exception(message)
{
    public OutputSignal Signal { get; } = signal;
}
