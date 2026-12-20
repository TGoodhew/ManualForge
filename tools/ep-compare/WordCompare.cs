namespace EpCompare;

/// <summary>
/// What #53 counted: page by page, the words only one side read, positions left out; and part numbers one
/// side ran into their neighbours. Pages only one file holds are left out, and the report says how many.
/// </summary>
internal static class WordCompare
{
    public static string Compare(string first, string second)
    {
        var a = WordFile.Read(first);
        var b = WordFile.Read(second);
        var common = a.Keys.Intersect(b.Keys).Order().ToList();
        if (common.Count == 0)
            throw new UsageException("The two files have no pages in common.");

        int wordsA = 0, wordsB = 0, onlyA = 0, onlyB = 0, pagesDiffering = 0;
        var joinedByB = new List<string>();
        var joinedByA = new List<string>();
        foreach (var page in common)
        {
            var leftA = Subtract(a[page], b[page]);
            var leftB = Subtract(b[page], a[page]);
            wordsA += a[page].Count;
            wordsB += b[page].Count;
            onlyA += leftA.Count;
            onlyB += leftB.Count;
            if (leftA.Count + leftB.Count > 0)
                pagesDiffering++;
            joinedByB.AddRange(Joined(a[page], leftB).Select(w => $"{page.Book} p{page.Page}: {w}"));
            joinedByA.AddRange(Joined(b[page], leftA).Select(w => $"{page.Book} p{page.Page}: {w}"));
        }

        var report = new StringWriter();
        report.WriteLine($"A: {first}");
        report.WriteLine($"B: {second}");
        report.WriteLine($"Pages compared: {common.Count}. Only in A: {a.Count - common.Count}. Only in B: {b.Count - common.Count}.");
        report.WriteLine($"Words: A {wordsA:N0}, B {wordsB:N0}.");
        report.WriteLine($"Only A read: {onlyA:N0} ({Percent(onlyA, wordsA)}). Only B read: {onlyB:N0} ({Percent(onlyB, wordsB)}). Pages that differ: {pagesDiffering}.");
        Write("Words with a digit that B ran together and A kept apart", joinedByB);
        Write("Words with a digit that A ran together and B kept apart", joinedByA);
        return report.ToString();

        void Write(string title, List<string> found)
        {
            report.WriteLine($"{title}: {found.Count}");
            foreach (var word in found.Take(20))
                report.WriteLine($"  {word}");
            if (found.Count > 20)
                report.WriteLine($"  and {found.Count - 20} more");
        }
    }

    private static string Percent(int part, int whole) => whole == 0 ? "-" : $"{100.0 * part / whole:F1}%";

    /// <summary>What is in <paramref name="from"/> beyond what is in <paramref name="other"/>, counting repeats.</summary>
    private static List<string> Subtract(List<string> from, List<string> other)
    {
        var counts = other.CountBy(w => w).ToDictionary(StringComparer.Ordinal);
        return from.Where(w =>
        {
            if (counts.GetValueOrDefault(w) == 0)
                return true;
            counts[w]--;
            return false;
        }).ToList();
    }

    /// <summary>The words of <paramref name="suspects"/> that are two neighbours of <paramref name="apart"/> put together.</summary>
    private static IEnumerable<string> Joined(List<string> apart, List<string> suspects)
    {
        var pairs = apart.Zip(apart.Skip(1), (x, y) => x + y).ToHashSet(StringComparer.Ordinal);
        return suspects.Where(w => w.Any(char.IsDigit) && pairs.Contains(w));
    }
}
