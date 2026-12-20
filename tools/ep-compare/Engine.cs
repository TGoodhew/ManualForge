using System.Globalization;
using PaddleOcrNet.Models;
using PaddleOcrNet.Services;

namespace EpCompare;

internal sealed record WordRead(string Text, double Confidence, OcrBoundingBox Box);

/// <summary>
/// PaddleOcrNet at the settings ManualForge reads with, and its check on the page-orientation
/// classifier, which reads a page a second time whenever the classifier says it is turned.
///
/// ManualForge's rescue of lone characters and its splitting of tall stacks are not here. They are its
/// own code, run after PaddleOcrNet, and add short recogniser calls on table pages.
/// </summary>
internal sealed class Engine : IAsyncDisposable
{
    private static readonly RecognitionOptions Options = new()
    {
        Grouping = TextGrouping.Line,
        ReturnWordBoxes = true,
        BatchSize = 8,
        DropScore = 0.30,
        Preprocessing = new PreprocessingOptions { Deskew = false, Denoise = true },
    };

    private static readonly RecognitionOptions Upright = Options with { UseDocOrientation = false };
    private static readonly OcrLanguage[] Languages = [OcrLanguage.English];

    private readonly PaddleOcrService _service;

    public Engine(string provider, int device, string models)
    {
        var wanted = provider switch
        {
            "cpu" => OcrExecutionProvider.Cpu,
            "directml" => OcrExecutionProvider.DirectMl,
            "cuda" => OcrExecutionProvider.Cuda,
            "tensorrt" => OcrExecutionProvider.TensorRt,
            _ => throw new UsageException($"PaddleOcrNet cannot be asked for \"{provider}\"."),
        };

        _service = new PaddleOcrService(new PaddleOcrServiceOptions
        {
            ModelCachePath = models,
            ExecutionProvider = wanted,
            DeviceId = device,
            TensorRt = new TensorRtOptions { Models = TensorRtModels.Classifier | TensorRtModels.Recognizer },
            // Never fetched from here: a run must not stop to download, and must use ManualForge's own files.
            Download = new ModelDownloadOptions { Offline = true },
            MaxImagePixels = 120_000_000,
        }, logger: null);

        // PaddleOcrNet falls back rather than failing. A fallback measured here would be reported as the
        // provider it fell back from.
        if (_service.ActiveExecutionProvider != wanted)
        {
            throw new InvalidOperationException(
                $"Asked for {wanted} and got {_service.ActiveExecutionProvider}. {_service.GpuAccelerationHint}");
        }
    }

    public async Task<List<WordRead>> ReadAsync(byte[] png)
    {
        var result = await _service.ExtractTextFromImage(png, Languages, Options).ConfigureAwait(false);
        if (result.ExecutionProvider != _service.ActiveExecutionProvider)
            throw new InvalidOperationException($"The page was read on {result.ExecutionProvider}, not {_service.ActiveExecutionProvider}.");

        var words = WordsOf(result);
        if (result.DetectedOrientation == 0)
            return words;

        var upright = WordsOf(await _service.ExtractTextFromImage(png, Languages, Upright).ConfigureAwait(false));
        return ConfidentCharacters(upright) >= ConfidentCharacters(words) ? upright : words;
    }

    private static List<WordRead> WordsOf(OcrResult result) => result.Lines
        .SelectMany(line => line.Words is { Count: > 0 }
            ? line.Words.Select(w => new WordRead(w.Text, w.Confidence, w.BoundingBox))
            : [new WordRead(line.Text, line.Confidence, line.BoundingBox)])
        .Where(w => !string.IsNullOrWhiteSpace(w.Text) && w.Box is { Width: > 0, Height: > 0 })
        .ToList();

    private static int ConfidentCharacters(IEnumerable<WordRead> words) =>
        words.Where(w => w.Confidence >= 0.8).Sum(w => w.Text.Count(char.IsLetterOrDigit));

    public ValueTask DisposeAsync() => _service.DisposeAsync();
}

/// <summary>A run's words, one to a row, in reading order.</summary>
internal static class WordFile
{
    private const string Header = "book\tpage\ttext\tconfidence\tx0\ty0\tx1\ty1";

    public static void Write(string path, IEnumerable<(PageImage Page, List<WordRead> Words)> pages)
    {
        using var writer = new StreamWriter(path);
        writer.WriteLine(Header);
        foreach (var (page, words) in pages)
        {
            // A page with no words still gets a row, so that comparing can tell it from one not read.
            if (words.Count == 0)
                writer.WriteLine($"{page.Book}\t{page.Number}\t\t\t\t\t\t");
            foreach (var w in words)
            {
                var text = w.Text.Replace('\t', ' ').ReplaceLineEndings(" ");
                writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{page.Book}\t{page.Number}\t{text}\t{w.Confidence:F3}\t{w.Box.MinX:F1}\t{w.Box.MinY:F1}\t{w.Box.MaxX:F1}\t{w.Box.MaxY:F1}"));
            }
        }
    }

    public static Dictionary<(string Book, int Page), List<string>> Read(string path)
    {
        if (!File.Exists(path))
            throw new UsageException($"{path} is not there.");

        var pages = new Dictionary<(string, int), List<string>>();
        using var lines = File.ReadLines(path).GetEnumerator();
        if (!lines.MoveNext() || lines.Current != Header)
            throw new UsageException($"{path} is not a words file from ep-compare run.");
        while (lines.MoveNext())
        {
            var f = lines.Current.Split('\t');
            var key = (f[0], int.Parse(f[1], CultureInfo.InvariantCulture));
            if (!pages.TryGetValue(key, out var words))
                pages[key] = words = [];
            if (f[2].Length > 0)
                words.Add(f[2]);
        }

        return pages;
    }
}
