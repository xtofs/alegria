namespace Alegria;

/// <summary>A range of characters in the source text.</summary>
/// <param name="Start">Offset of the first character.</param>
/// <param name="Length">Number of characters.</param>
public readonly record struct TextSpan(int Start, int Length)
{
    /// <summary>Offset just past the last character.</summary>
    public int End => Start + Length;

    /// <summary>True when <paramref name="position"/> lies inside the span.</summary>
    public bool Contains(int position) => position >= Start && position < End;

    /// <summary>Creates a span from start and end offsets.</summary>
    public static TextSpan FromBounds(int start, int end) => new(start, end - start);

    /// <inheritdoc/>
    public override string ToString() => $"[{Start}..{End})";
}

/// <summary>A 1-based line and column in a source text.</summary>
public readonly record struct LinePosition(int Line, int Column)
{
    /// <summary>The line and column of <paramref name="offset"/> in <paramref name="text"/>; lines end at '\n'.</summary>
    public static LinePosition Of(string text, int offset)
    {
        System.ArgumentNullException.ThrowIfNull(text);
        offset = System.Math.Clamp(offset, 0, text.Length);
        int line = 1, lineStart = 0;
        int newline = text.IndexOf('\n');
        while (newline >= 0 && newline < offset)
        {
            line++;
            lineStart = newline + 1;
            newline = text.IndexOf('\n', lineStart);
        }
        return new LinePosition(line, offset - lineStart + 1);
    }

    /// <inheritdoc/>
    public override string ToString() => $"({Line},{Column})";
}
