using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Alegria.Grammar;

namespace Alegria.Generator;

/// <summary>An equatable diagnostic for the incremental pipeline; turned into a Roslyn <see cref="Diagnostic"/> at output.</summary>
internal sealed record DiagnosticInfo(string Id, GrammarSeverity Severity, string Message, SourceLocation Loc)
{
    public Diagnostic ToDiagnostic()
    {
        Location location = Loc.IsNone
            ? Location.None
            : Location.Create(Loc.Path, new TextSpan(Loc.Start, Loc.Length),
                new LinePositionSpan(new LinePosition(Loc.StartLine, Loc.StartColumn), new LinePosition(Loc.EndLine, Loc.EndColumn)));
        return Diagnostic.Create(Descriptors.For(Id, Severity), location, Message);
    }

    public override string ToString() => $"{Id}: {Message}";
}

/// <summary>One descriptor per id of section 14 (message text comes with each diagnostic).</summary>
internal static class Descriptors
{
    private static readonly Dictionary<string, string> Titles = new()
    {
        ["AL0101"] = "Token regex method missing or duplicated",
        ["AL0102"] = "[Token] method points at a token that is not [Pattern] or [Trivia]",
        ["AL0103"] = "[Token<T>] uses a different enum than [Lexer<T>]",
        ["AL0104"] = "Token needs exactly one kind attribute",
        ["AL0105"] = "Too many token kinds",
        ["AL0106"] = "Pattern must start with \\G",
        ["AL0107"] = "Duplicate literal or keyword text",
        ["AL0108"] = "Keywords token problem",
        ["AL0109"] = "Missing [EndOfInput] or [ErrorToken] member",
        ["AL0110"] = "First-character set fell back to any character",
        ["AL0111"] = "Lexer or parser class must be a top-level partial class",
        ["AL0112"] = "[Brackets] text is not a literal token",
        ["AL0113"] = "[External] token without a Lex method",
        ["AL0201"] = "Unsupported expression in a rule body",
        ["AL0202"] = "Malformed rule property",
        ["AL0203"] = "External rule and hand-written Parse method do not match",
        ["AL0204"] = "Bitwise OR of two tokens",
        ["AL0205"] = "Parser and lexer disagree on the token enum",
        ["AL0301"] = "Unknown rule or token",
        ["AL0302"] = "Unreachable rule",
        ["AL0303"] = "Left recursion",
        ["AL0304"] = "LL(1) conflict",
        ["AL0305"] = "Nullable loop body",
        ["AL0306"] = "Pratt operator conflict",
        ["AL0307"] = "Label used with different types",
        ["AL0308"] = "Direct left recursion that cannot be rewritten",
        ["AL0309"] = "Label cannot be a typed-wrapper property",
        ["AL0310"] = "Name starting with '_' is reserved",
    };

    private static readonly Dictionary<(string, GrammarSeverity), DiagnosticDescriptor> Cache = new();

    public static DiagnosticDescriptor For(string id, GrammarSeverity severity)
    {
        lock (Cache)
        {
            if (!Cache.TryGetValue((id, severity), out DiagnosticDescriptor? d))
            {
                string category = id.StartsWith("AL01") ? "Alegria.Lexer" : id.StartsWith("AL02") ? "Alegria.Dsl" : "Alegria.Grammar";
                d = new DiagnosticDescriptor(id, Titles.TryGetValue(id, out string? t) ? t : id, "{0}", category,
                    severity == GrammarSeverity.Error ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning, isEnabledByDefault: true);
                Cache[(id, severity)] = d;
            }
            return d;
        }
    }
}

internal static class Locations
{
    public static SourceLocation Of(Location? location)
    {
        if (location == null || !location.IsInSource) return SourceLocation.None;
        FileLinePositionSpan line = location.GetLineSpan();
        return new SourceLocation(line.Path ?? "", location.SourceSpan.Start, location.SourceSpan.Length,
            line.StartLinePosition.Line, line.StartLinePosition.Character, line.EndLinePosition.Line, line.EndLinePosition.Character);
    }

    public static SourceLocation Of(SyntaxNode? node) => node == null ? SourceLocation.None : Of(node.GetLocation());

    public static SourceLocation Of(ISymbol symbol) => symbol.Locations.Length > 0 ? Of(symbol.Locations[0]) : SourceLocation.None;

    public static SourceLocation Of(AttributeData attribute) =>
        attribute.ApplicationSyntaxReference?.GetSyntax() is SyntaxNode node ? Of(node) : SourceLocation.None;
}
