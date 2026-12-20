namespace Alegria.Grammar;

/// <summary>Severity of a grammar diagnostic.</summary>
public enum GrammarSeverity
{
    /// <summary>The grammar works, but something is likely wrong.</summary>
    Warning,

    /// <summary>The grammar cannot be run or generated.</summary>
    Error,
}

/// <summary>
/// A problem found by the grammar analysis (section 14, AL01xx and AL03xx). The generator turns
/// these into Roslyn diagnostics at <see cref="Loc"/>; the interpreter refuses grammars with errors.
/// </summary>
/// <param name="Id">Stable id, e.g. <c>AL0304</c>.</param>
/// <param name="Severity">Severity.</param>
/// <param name="Message">Message text.</param>
/// <param name="Rule">The rule the problem is in, if any.</param>
/// <param name="Loc">Source location (<see cref="SourceLocation.None"/> for IR lowered at run time).</param>
public sealed record GrammarDiagnostic(string Id, GrammarSeverity Severity, string Message, string? Rule, SourceLocation Loc)
{
    /// <inheritdoc/>
    public override string ToString() =>
        $"{Id} {(Severity == GrammarSeverity.Error ? "error" : "warning")}: {Message}";
}

/// <summary>Grammar diagnostic ids (section 14). Ids are stable; new ones are added within their range.</summary>
public static class GrammarDiagnosticIds
{
    /// <summary>Zero or several <c>Keywords = true</c> tokens while keywords exist (also: <c>Contextual</c> without one).</summary>
    public const string KeywordsToken = "AL0108";

    /// <summary>Missing <c>[EndOfInput]</c> or <c>[ErrorToken]</c> member.</summary>
    public const string MissingSpecialToken = "AL0109";

    /// <summary>Reference to an unknown rule or token.</summary>
    public const string UnknownReference = "AL0301";

    /// <summary>Unreachable rule.</summary>
    public const string UnreachableRule = "AL0302";

    /// <summary>Left recursion that is not rewritten (indirect, or behind a nullable prefix).</summary>
    public const string LeftRecursion = "AL0303";

    /// <summary>LL(1) conflict.</summary>
    public const string Conflict = "AL0304";

    /// <summary>Nullable body inside a loop.</summary>
    public const string NullableLoop = "AL0305";

    /// <summary>Pratt operator conflict.</summary>
    public const string PrattConflict = "AL0306";

    /// <summary>Same label with incompatible types in one node.</summary>
    public const string LabelTypes = "AL0307";

    /// <summary>Direct left recursion that cannot be rewritten (added in M3).</summary>
    public const string DirectLeftRecursion = "AL0308";

    /// <summary>A label that cannot be a property of the typed wrapper (added in M8).</summary>
    public const string LabelName = "AL0309";

    /// <summary>A rule or node name starting with '_', which is kept for generated Pratt node kinds.</summary>
    public const string ReservedName = "AL0310";
}
