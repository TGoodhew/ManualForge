using System.Diagnostics;

namespace EpCompare;

/// <summary>What one adapter did for this process while it was watched.</summary>
internal sealed class AdapterUse
{
    public long PeakDedicatedMiB { get; set; }
    public long PeakSharedMiB { get; set; }
    public double BusySum { get; set; }
    public int BusySamples { get; set; }
    public double MeanBusyPercent => BusySamples == 0 ? 0 : BusySum / BusySamples;
}

/// <summary>
/// Watches this process in the Windows GPU counters, adapter by adapter. These are vendor-neutral, and
/// <c>Shared Usage</c> is the counter ManualForge's tuning reads to see a card spilling (#31). Being per
/// adapter, they also show which GPU did the work rather than which one was asked for.
/// </summary>
internal sealed class GpuSampler : IAsyncDisposable
{
    private readonly string _prefix = $"pid_{Environment.ProcessId}_luid_";
    private readonly Dictionary<string, AdapterUse> _use = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CounterSample> _previous = [];
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;

    public GpuSampler() => _loop = Task.Run(LoopAsync);

    /// <summary>By LUID. Complete once the sampler is disposed.</summary>
    public IReadOnlyDictionary<string, AdapterUse> Use => _use;

    /// <summary>Why nothing could be read, or null.</summary>
    public string? Failure { get; private set; }

    private async Task LoopAsync()
    {
        try
        {
            var memory = new PerformanceCounterCategory("GPU Process Memory");
            var engine = new PerformanceCounterCategory("GPU Engine");
            while (!_stop.IsCancellationRequested)
            {
                ReadMemory(memory);
                ReadEngines(engine);
                await Task.Delay(500, _stop.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        catch (Exception ex)
        {
            Failure = ex.Message;
        }
    }

    private void ReadMemory(PerformanceCounterCategory category)
    {
        var all = category.ReadCategory();
        foreach (var (luid, value) in Values(all, "Dedicated Usage"))
            For(luid).PeakDedicatedMiB = Math.Max(For(luid).PeakDedicatedMiB, value.RawValue / (1024 * 1024));
        foreach (var (luid, value) in Values(all, "Shared Usage"))
            For(luid).PeakSharedMiB = Math.Max(For(luid).PeakSharedMiB, value.RawValue / (1024 * 1024));
    }

    private void ReadEngines(PerformanceCounterCategory category)
    {
        // A GPU has several engines, and Task Manager's figure is the busiest of them, so that is what is
        // recorded here: adding them up would count one second of work twice.
        var busiest = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (luid, value) in Values(category.ReadCategory(), "Utilization Percentage"))
        {
            if (_previous.TryGetValue(value.InstanceName, out var before))
                busiest[luid] = Math.Max(busiest.GetValueOrDefault(luid), Math.Clamp(CounterSample.Calculate(before, value.Sample), 0, 100));
            _previous[value.InstanceName] = value.Sample;
        }

        foreach (var (luid, percent) in busiest)
        {
            For(luid).BusySum += percent;
            For(luid).BusySamples++;
        }
    }

    /// <summary>This process's instances of a counter. <c>pid_1_luid_0x0_0x1_phys_0…</c> belongs to <c>0x0_0x1</c>.</summary>
    private IEnumerable<(string Luid, InstanceData Value)> Values(InstanceDataCollectionCollection all, string counter)
    {
        if (all[counter] is not { } instances)
            yield break;
        foreach (InstanceData instance in instances.Values)
        {
            var end = instance.InstanceName.IndexOf("_phys", StringComparison.OrdinalIgnoreCase);
            if (end > 0 && instance.InstanceName.StartsWith(_prefix, StringComparison.OrdinalIgnoreCase))
                yield return (instance.InstanceName[_prefix.Length..end], instance);
        }
    }

    private AdapterUse For(string luid)
    {
        if (!_use.TryGetValue(luid, out var use))
            _use[luid] = use = new AdapterUse();
        return use;
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        await _loop.ConfigureAwait(false);
        _stop.Dispose();
    }
}
