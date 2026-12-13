using LiveClaude.Core.Model;

namespace LiveClaude.Core.Products;

/// <summary>Prepares product-owned files before a session is persisted by the supervisor.</summary>
public interface ISessionProvisioning
{
    void PrepareSession(SessionConfig session, SessionConfig? previous, string configDirectory);
}
