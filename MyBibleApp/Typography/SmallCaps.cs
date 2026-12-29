using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace MyBibleApp.Typography;

/// <summary>Finds the letters to set in small capitals: all but the first of the whole words LORD and GOD.</summary>
public static partial class SmallCaps
{
    public static IReadOnlyList<(int Start, int Length)> Find(string text)
    {
        var ranges = new List<(int Start, int Length)>();
        foreach (var match in DivineName().EnumerateMatches(text))
        {
            ranges.Add((match.Index + 1, match.Length - 1));
        }

        return ranges;
    }

    [GeneratedRegex(@"\b(?:LORD|GOD)\b")]
    private static partial Regex DivineName();
}
