namespace Alegria.Grammar;

/// <summary>
/// A value-type source location (file path, span and line/column span). Never a Roslyn Location,
/// which would break incremental caching (section 7). <see cref="None"/> for IR built at run time.
/// </summary>
/// <param name="Path">File path, or empty.</param>
/// <param name="Start">Offset of the first character.</param>
/// <param name="Length">Number of characters.</param>
/// <param name="StartLine">Zero-based line of the first character.</param>
/// <param name="StartColumn">Zero-based column of the first character.</param>
/// <param name="EndLine">Zero-based line of the end.</param>
/// <param name="EndColumn">Zero-based column of the end.</param>
public readonly record struct SourceLocation(string Path, int Start, int Length,
                                             int StartLine = 0, int StartColumn = 0, int EndLine = 0, int EndColumn = 0)
{
    /// <summary>No location (IR lowered from executed DSL objects).</summary>
    public static SourceLocation None => new(string.Empty, 0, 0);

    /// <summary>True for <see cref="None"/>.</summary>
    public bool IsNone => string.IsNullOrEmpty(Path);

    /// <inheritdoc/>
    public override string ToString() => IsNone ? "<no location>" : $"{Path}({StartLine + 1},{StartColumn + 1})";
}
