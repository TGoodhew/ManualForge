using PDFtoImage;
using SkiaSharp;

namespace EpCompare;

/// <summary>One page of a test book, rasterised to a PNG on disk.</summary>
internal sealed record PageImage(string Book, int Number, string File);

/// <summary>The 280 test pages, drawn once so that no run is timed drawing them.</summary>
internal static class Pages
{
    /// <summary>The six books the 280 pages come from. 431C-OSM is the seventh, and not one of them.</summary>
    private static readonly string[] Books = ["circuit", "picked", "schematic", "table", "tableonly", "typical"];

    // ManualForge's RasterOptions.
    private const int Dpi = 300;
    private const long MaxPixels = 120_000_000;

    public static void Rasterise(string compareFolder, string rasterFolder)
    {
        foreach (var book in Books)
        {
            var pdf = Path.Combine(compareFolder, $"{book}-test.pdf");
            if (!File.Exists(pdf))
                throw new UsageException($"{pdf} is not there. The test books are not in git; copy _compare from a PC that has it.");

            var bytes = File.ReadAllBytes(pdf);
            var count = Conversion.GetPageCount(bytes);
            var folder = Directory.CreateDirectory(Path.Combine(rasterFolder, book)).FullName;
            var drawn = 0;
            for (var i = 0; i < count; i++)
            {
                var png = Path.Combine(folder, $"p{i + 1:D3}.png");
                if (File.Exists(png))
                    continue;

                var size = Conversion.GetPageSize(bytes, i, password: null);
                var pixels = size.Width / 72.0 * Dpi * (size.Height / 72.0 * Dpi);
                var dpi = pixels <= MaxPixels ? Dpi : (int)Math.Floor(Dpi * Math.Sqrt(MaxPixels / pixels) * 0.99);
                using var bitmap = Conversion.ToImage(bytes, i, password: null, options: new RenderOptions(
                    Dpi: dpi, WithAnnotations: false, WithFormFill: false, Grayscale: true));
                using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);

                // Under another name first, so a run stopped halfway leaves no half-written page behind.
                using (var file = File.Create(png + ".part"))
                    data.SaveTo(file);
                File.Move(png + ".part", png, overwrite: true);
                drawn++;
            }

            Console.WriteLine($"{book}: {count} pages, {drawn} drawn now");
        }
    }

    /// <summary>
    /// The pages to read. With a limit, they are spread evenly over all the books rather than taken from
    /// the first, so that a short run meets the same mix of page as a full one.
    /// </summary>
    public static IReadOnlyList<PageImage> Load(string rasterFolder, int? limit)
    {
        var pages = Books
            .Select(book => (Book: book, Folder: Path.Combine(rasterFolder, book)))
            .Where(b => Directory.Exists(b.Folder))
            .SelectMany(b => Directory.GetFiles(b.Folder, "p*.png").Order(StringComparer.Ordinal)
                .Select(f => new PageImage(b.Book, int.Parse(Path.GetFileNameWithoutExtension(f)[1..]), f)))
            .ToList();
        if (pages.Count == 0)
            throw new UsageException($"There are no pages in {rasterFolder}. Run ep-compare rasterise first.");
        if (limit is not { } n || n >= pages.Count)
            return pages;

        return Enumerable.Range(0, n).Select(i => pages[(int)((long)i * pages.Count / n)]).ToList();
    }
}
