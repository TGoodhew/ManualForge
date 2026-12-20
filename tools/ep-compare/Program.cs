using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using EpCompare;
using Microsoft.ML.OnnxRuntime;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

const string Usage = """
    ep-compare: OCR execution providers side by side, outside ManualForge (#88). See README.md.

      ep-compare adapters                        the GPUs, and the Windows ML providers on offer
      ep-compare rasterise                       draw the test pages once
      ep-compare run --provider <name>           read the pages and report
          --adapter <number or name>             default: the GPU Windows ranks fastest
          --in-flight <n>                        pages at once (default 1)
          --sessions shared|per-page             one engine for all pages, or one each (default shared)
          --limit <n>                            that many pages, spread over the books
      ep-compare shapes --provider <name>        what a change of input width costs
          --calls <n>                            default 200
      ep-compare compare <words.tsv> <words.tsv> words that differ between two runs

    Providers: cpu and directml in the WinML build; cpu, cuda and tensorrt in the Nvidia build.
    --compare <folder> says where the test books are, and --models <folder> the OCR models.
    """;

try
{
    var command = args.FirstOrDefault();
    var (values, named) = Parse(args.Skip(1));
    var models = named.GetValueOrDefault("models")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ManualForge", "models");

    switch (command)
    {
        case "adapters":
            foreach (var a in Adapters.List())
                Console.WriteLine($"{a.Index}: {a}{(a.PerformanceRank == 0 ? "  <- default" : "")}");
            Console.WriteLine($"ONNX Runtime {OrtEnv.Instance().GetVersionString()}: {string.Join(", ", OrtEnv.Instance().GetAvailableProviders())}");
            ListCatalog();
            return 0;

        case "rasterise":
            Pages.Rasterise(CompareFolder(named), RasterFolder(named));
            return 0;

        case "run":
            await RunAsync(named, models);
            return 0;

        case "shapes":
            await ShapesAsync(named, models);
            return 0;

        case "compare" when values.Count == 2:
            Console.Write(WordCompare.Compare(values[0], values[1]));
            return 0;

        default:
            Console.WriteLine(Usage);
            return command is null or "help" or "--help" ? 0 : 1;
    }
}
catch (UsageException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

static async Task RunAsync(Dictionary<string, string> named, string models)
{
    var (provider, adapter) = Target(named);
    var inFlight = Number(named, "in-flight", 1);
    var sessions = named.GetValueOrDefault("sessions") ?? "shared";
    if (sessions is not ("shared" or "per-page"))
        throw new UsageException("--sessions is shared or per-page.");
    var all = Pages.Load(RasterFolder(named), null);
    var pages = named.ContainsKey("limit") ? Pages.Load(RasterFolder(named), Number(named, "limit", 0)) : all;

    var report = Heading($"{provider}, {inFlight} in flight, {(sessions == "shared" ? "one session" : "a session each")}", provider, adapter);
    var read = new ConcurrentDictionary<PageImage, List<WordRead>>();
    var finished = new ConcurrentBag<double>();
    var engines = new List<Engine>();
    var sampler = new GpuSampler();
    double firstPage, total;
    try
    {
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < (sessions == "shared" ? 1 : inFlight); i++)
            engines.Add(new Engine(provider, adapter?.Index ?? 0, models));

        // An engine loads its models on its first page, so each reads one before the clock starts.
        var first = await File.ReadAllBytesAsync(pages[0].File);
        read[pages[0]] = await engines[0].ReadAsync(first);
        firstPage = clock.Elapsed.TotalSeconds;
        foreach (var engine in engines.Skip(1))
            await engine.ReadAsync(first);

        var queue = new ConcurrentQueue<PageImage>(pages.Skip(1));
        clock.Restart();
        await Task.WhenAll(Enumerable.Range(0, inFlight).Select(worker => Task.Run(async () =>
        {
            var engine = engines[worker % engines.Count];
            while (queue.TryDequeue(out var page))
            {
                read[page] = await engine.ReadAsync(await File.ReadAllBytesAsync(page.File));
                finished.Add(clock.Elapsed.TotalSeconds);
            }
        })));
        total = clock.Elapsed.TotalSeconds;
    }
    finally
    {
        await sampler.DisposeAsync();
        foreach (var engine in engines)
            await engine.DisposeAsync();
    }

    var times = finished.Order().ToList();
    report.Add($"- Pages: {pages.Count} of {all.Count}");
    report.Add($"- First page, with loading the models: {firstPage:F1} s");
    if (times.Count > 0)
        report.Add($"- **Pages a minute after the first: {times.Count / total * 60:F1}** ({times.Count} pages in {total:F0} s)");
    if (times.Count >= 8)
    {
        // Quarters by page count. A provider that caches shapes climbs; a laptop that is throttling falls.
        var rates = Enumerable.Range(0, 4).Select(q =>
        {
            int from = times.Count * q / 4, to = times.Count * (q + 1) / 4;
            return (to - from) / (times[to - 1] - (from == 0 ? 0 : times[from - 1])) * 60;
        });
        report.Add($"- By quarter of the run: {string.Join(", ", rates.Select(r => r.ToString("F1")))}. The books differ, so compare a quarter with the same quarter of another run");
    }

    report.Add($"- Words read: {read.Values.Sum(w => w.Count):N0}");
    report.AddRange(AdapterLines(sampler));

    var folder = Save(named, $"{provider}{Suffix(adapter)}-{inFlight}x-{sessions}-{pages.Count}p", report);
    WordFile.Write(Path.Combine(folder, "words.tsv"), pages.Select(p => (p, read[p])));
}

static async Task ShapesAsync(Dictionary<string, string> named, string models)
{
    var (provider, adapter) = Target(named);
    var report = Heading($"Input shapes: {provider}", provider, adapter);
    var sampler = new GpuSampler();
    try
    {
        report.AddRange(ShapeProbe.Run(provider, adapter?.Index ?? 0, models, Number(named, "calls", 200)).Select(l => $"- {l}"));
    }
    finally
    {
        await sampler.DisposeAsync();
    }

    report.AddRange(AdapterLines(sampler));
    Save(named, $"shapes-{provider}{Suffix(adapter)}", report);
}

static (string Provider, Adapter? Adapter) Target(Dictionary<string, string> named)
{
    var provider = named.GetValueOrDefault("provider")?.ToLowerInvariant() ?? throw new UsageException("Say which with --provider.");
    if (provider == "amdgpu")
    {
        throw new UsageException(
            "amdgpu is not measured yet: Windows has to download it, and PaddleOcrNet has no way to be given it. See README.md.");
    }

#if WINML
    string[] here = ["cpu", "directml"];
#else
    string[] here = ["cpu", "cuda", "tensorrt"];
#endif
    if (!here.Contains(provider))
        throw new UsageException($"This build has {string.Join(", ", here)}. See README.md for the other build.");

    switch (provider)
    {
        case "cpu":
            return (provider, null);
        case "directml":
            return (provider, Adapters.Choose(Adapters.List(), named.GetValueOrDefault("adapter")));
        default:
            // CUDA numbers NVIDIA cards only, so with one card its number is 0 whatever DXGI's is.
            var nvidia = Adapters.List().Where(a => a.IsNvidia).ToList();
            return nvidia.Count == 1
                ? (provider, nvidia[0] with { Index = 0 })
                : throw new UsageException($"{provider} needs exactly one NVIDIA card, and {nvidia.Count} were found.");
    }
}

static List<string> Heading(string title, string provider, Adapter? adapter)
{
    var paddle = typeof(PaddleOcrNet.Services.PaddleOcrService).Assembly;
    var lines = new List<string>
    {
        $"# {title}",
        "",
        $"- When: {DateTime.Now:yyyy-MM-dd HH:mm}",
        $"- Machine: {Environment.MachineName}, {CpuName()}, {Environment.ProcessorCount} threads, {RuntimeInformation.OSDescription}",
        $"- Power: {SystemPower.Describe()}",
        $"- Asked for: {(adapter is null ? "the CPU" : adapter)}",
        $"- ONNX Runtime {OrtEnv.Instance().GetVersionString()}, PaddleOcrNet {paddle.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion}",
    };
    if (provider == "directml")
    {
        var dll = Path.Combine(AppContext.BaseDirectory, "DirectML.dll");
        lines.Add($"- DirectML {(File.Exists(dll) ? FileVersionInfo.GetVersionInfo(dll).ProductVersion : "from Windows")}");
    }

    return lines;
}

static IEnumerable<string> AdapterLines(GpuSampler sampler)
{
    if (sampler.Failure is { } why)
    {
        yield return $"- The Windows GPU counters could not be read: {why}";
        yield break;
    }

    foreach (var a in Adapters.List())
    {
        yield return sampler.Use.TryGetValue(a.Luid, out var use)
            ? $"- {a.Name}: busy {use.MeanBusyPercent:F0}% on average, peak {use.PeakDedicatedMiB:N0} MiB dedicated and {use.PeakSharedMiB:N0} MiB shared"
            : $"- {a.Name}: not used";
    }
}

static string Save(Dictionary<string, string> named, string name, List<string> report)
{
    var folder = Directory.CreateDirectory(Path.Combine(
        WorkFolder(named), "runs", $"{DateTime.Now:yyyyMMdd-HHmmss}-{Environment.MachineName}-{name}")).FullName;
    File.WriteAllLines(Path.Combine(folder, "report.md"), report);
    foreach (var line in report)
        Console.WriteLine(line);
    Console.WriteLine($"Saved in {folder}");
    return folder;
}

static void ListCatalog()
{
#if WINML
    // Only asks. EnsureReadyAsync is what would download a provider, for the whole PC.
    foreach (var p in Microsoft.Windows.AI.MachineLearning.ExecutionProviderCatalog.GetDefault().FindAllProviders())
        Console.WriteLine($"Windows ML offers {p.Name}: {p.Certification}, {p.ReadyState}");
#endif
}

static string Suffix(Adapter? adapter) =>
    adapter is null ? "" : "-" + string.Concat(adapter.Name.Split(' ').Last().Where(char.IsLetterOrDigit)).ToLowerInvariant();

static string CpuName() =>
    (Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null) as string)?.Trim() ?? "unknown CPU";

static int Number(Dictionary<string, string> named, string key, int otherwise) =>
    !named.TryGetValue(key, out var text) ? otherwise
    : int.TryParse(text, out var n) && n > 0 ? n
    : throw new UsageException($"--{key} takes a number above zero.");

static (List<string> Values, Dictionary<string, string> Named) Parse(IEnumerable<string> arguments)
{
    string[] known = ["provider", "adapter", "in-flight", "sessions", "limit", "calls", "compare", "models"];
    var values = new List<string>();
    var named = new Dictionary<string, string>();
    using var e = arguments.GetEnumerator();
    while (e.MoveNext())
    {
        if (!e.Current.StartsWith("--", StringComparison.Ordinal))
        {
            values.Add(e.Current);
            continue;
        }

        var key = e.Current[2..];
        if (!known.Contains(key))
            throw new UsageException($"There is no option --{key}.");
        named[key] = e.MoveNext() ? e.Current : throw new UsageException($"--{key} needs a value.");
    }

    return (values, named);
}

// Everything written goes under _compare, which git ignores: the pages and words come from manuals.
static string WorkFolder(Dictionary<string, string> named) => Path.Combine(CompareFolder(named), "ep-compare");

static string RasterFolder(Dictionary<string, string> named) => Path.Combine(WorkFolder(named), "raster");

static string CompareFolder(Dictionary<string, string> named)
{
    if (named.TryGetValue("compare", out var given))
        return given;
    for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
    {
        if (File.Exists(Path.Combine(d.FullName, "ManualForge.slnx")))
            return Path.Combine(d.FullName, "_compare");
    }

    throw new UsageException("Say where the test books are with --compare.");
}

/// <summary>Something the person running it can put right, shown without a stack trace.</summary>
internal sealed class UsageException(string message) : Exception(message);

/// <summary>A laptop on battery may be held back, so every report says what it was running on.</summary>
internal static partial class SystemPower
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Status
    {
        public byte AcLine, BatteryFlag, BatteryPercent, SaverOn;
        public int LifeTime, FullLifeTime;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemPowerStatus(out Status status);

    public static string Describe() => !GetSystemPowerStatus(out var s) ? "unknown"
        : (s.AcLine switch { 0 => "battery", 1 => "mains", _ => "unknown" })
          + (s.BatteryPercent <= 100 && (s.BatteryFlag & 128) == 0 ? $", battery at {s.BatteryPercent}%" : "")
          + (s.SaverOn == 1 ? ", battery saver on" : "");
}
