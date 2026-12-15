using Epms.Kernel.Time;
using Epms.Modules.Lib.Application;

namespace Epms.Modules.Lib.Tests;

/// <summary>After a search failure, search is skipped for a short while so requests fall back at once.</summary>
public sealed class SearchCircuitTests
{
    private sealed class Clock : IClock { public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero); }

    [Fact]
    public void Opens_on_a_failure_and_closes_after_the_pause_or_a_successful_probe()
    {
        var clock = new Clock();
        var circuit = new SearchCircuit(clock);
        Assert.False(circuit.IsOpen);

        circuit.Trip();
        Assert.True(circuit.IsOpen);
        clock.UtcNow += SearchCircuit.OpenFor - TimeSpan.FromSeconds(1);
        Assert.True(circuit.IsOpen);
        clock.UtcNow += TimeSpan.FromSeconds(2);
        Assert.False(circuit.IsOpen);

        circuit.Trip();
        circuit.Reset();
        Assert.False(circuit.IsOpen);
    }
}
