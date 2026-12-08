using TokenGauge.Core;

namespace TokenGauge;

public sealed class CreditHub : IAsyncDisposable
{
    public IReadOnlyList<CreditMonitor> Monitors { get; }
    public CreditMonitor this[CreditProvider provider] => Monitors.Single(m => m.Provider == provider);
    public CreditHub(bool demo = false) => Monitors = Enum.GetValues<CreditProvider>().Select(p => new CreditMonitor(p, demo)).ToArray();
    public Task StartAsync() => Task.WhenAll(Monitors.Select(m => m.StartAsync()));
    public void Wake() { foreach (var monitor in Monitors) monitor.Wake(); }
    public async ValueTask DisposeAsync() { foreach (var monitor in Monitors) await monitor.DisposeAsync(); }
}
