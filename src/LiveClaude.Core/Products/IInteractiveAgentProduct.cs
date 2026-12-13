using LiveClaude.Abstractions;
using LiveClaude.Core.Model;

namespace LiveClaude.Core.Products;

/// <summary>Builds a local interactive client using the selected session's options.</summary>
public interface IInteractiveAgentProduct
{
    LaunchPlan BuildInteractiveLaunch(SessionConfig session, AppConfig appConfig);
}
