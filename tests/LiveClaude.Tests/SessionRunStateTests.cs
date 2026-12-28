using LiveClaude.Core.Config;
using LiveClaude.Core.Model;
using LiveClaude.Core.Supervision;
using Xunit;

namespace LiveClaude.Tests;

public sealed class SessionRunStateTests
{
    [Fact]
    public async Task ManualStopSurvivesShutdownAndSupervisorRecreation()
    {
        var root = Directory.CreateTempSubdirectory("liveclaude-run-state-");
        var store = new ConfigStore(Path.Combine(root.FullName, "config.json"));
        var session = new SessionConfig { AutoStart = true };
        var config = new AppConfig { Sessions = [session] };
        try
        {
            await using (var first = new Supervisor(store))
            {
                await first.ReconcileAsync(config);
                await first.StopInstanceAsync(session.Id);
                await first.StopAllAsync();
            }

            await using var second = new Supervisor(store);
            await second.ReconcileAsync(config, startAutoStart: true);
            Assert.False(new InstanceStateStore().Load(session.Id).RequestedRunning);
            Assert.Equal(InstanceState.Stopped, Assert.Single(second.GetStatus().Instances).State);
        }
        finally
        {
            new InstanceStateStore().Delete(session.Id);
            root.Delete(true);
        }
    }
}
