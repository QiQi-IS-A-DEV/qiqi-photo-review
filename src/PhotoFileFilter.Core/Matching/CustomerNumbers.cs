using System.Globalization;

namespace PhotoFileFilter.Core;

public static class CustomerNumbers
{
    // Bound the expansion work as well as the final number of distinct values.
    public static bool TryParse(string input, out HashSet<int> numbers)
    {
        numbers = [];
        if (input.Length > 65536) return false;
        int budget = 20000;
        foreach (var token in input.Replace('–', '-').Split([' ', '\t', '\n', '\r', ',', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = token.Split('-');
            if (parts.Length > 2 || !Parse(parts[0], out var start) || !Parse(parts[^1], out var end)
                || end < start || end - start >= budget) { numbers.Clear(); return false; }
            budget -= end - start + 1;
            for (var n = start; n <= end; n++) numbers.Add(n);
        }
        return numbers.Count > 0;
    }

    public static int? Suffix(string filename)
    {
        var stem = Path.GetFileNameWithoutExtension(filename.AsSpan());
        int i = stem.Length;
        while (i > 0 && char.IsAsciiDigit(stem[i - 1])) i--;
        return Parse(stem[i..], out var n) ? n : null;
    }

    private static bool Parse(ReadOnlySpan<char> value, out int n)
        => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out n) && n < int.MaxValue;
}
