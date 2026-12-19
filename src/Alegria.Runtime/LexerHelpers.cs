using System;
using System.Text.RegularExpressions;

namespace Alegria;

/// <summary>Helpers shared by generated and hand-written lexers.</summary>
public static class LexerHelpers
{
    /// <summary>
    /// Runs <paramref name="regex"/> (which must start with <c>\G</c>) at <paramref name="pos"/>
    /// and returns the length of the match. Reads the first <see cref="ValueMatch"/> only, so no
    /// <see cref="Match"/> object is allocated and no capture groups are scanned. Empty matches
    /// count as no match.
    /// </summary>
    public static bool TryMatch(Regex regex, ReadOnlySpan<char> source, int pos, out int length)
    {
        // EnumerateMatches: is the only API that takes a span and a start position and also returns the length.
        // The regex must start with \G so the match is anchored at the requested position.
        // and we only need the first match's length, not a Match object or capture groups.
        foreach (ValueMatch match in regex.EnumerateMatches(source, pos))
        {
            if (match.Index == pos && match.Length > 0)
            {
                length = match.Length;
                return true;
            }
            break;
        }
        length = 0;
        return false;
    }
}
