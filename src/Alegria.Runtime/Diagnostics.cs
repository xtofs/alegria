using System;
using System.Collections.Generic;
using System.Globalization;

namespace Alegria;

/// <summary>Severity of a diagnostic.</summary>
public enum Severity
{
    /// <summary>Informational.</summary>
    Info,

    /// <summary>A warning.</summary>
    Warning,

    /// <summary>An error.</summary>
    Error,
}

/// <summary>A problem found in the input, located by a span of the source.</summary>
/// <param name="Id">Stable id such as <c>AL1002</c> (section 14 of the architecture).</param>
/// <param name="Severity">Severity.</param>
/// <param name="Span">Location in the source.</param>
/// <param name="Message">Formatted message.</param>
public sealed record Diagnostic(string Id, Severity Severity, TextSpan Span, string Message)
{
    /// <inheritdoc/>
    public override string ToString() => $"{Id} {Span}: {Message}";

    /// <summary>
    /// Formats the diagnostic the way compilers print them, with a 1-based line and column:
    /// <c>input.calc(3,7): error AL1002: expected ';'</c>.
    /// </summary>
    /// <param name="sourceName">The file name or a placeholder such as <c>&lt;text&gt;</c>.</param>
    /// <param name="source">The source text the span points into.</param>
    public string Format(string sourceName, string source)
    {
        LinePosition at = LinePosition.Of(source, Span.Start);
        return $"{sourceName}({at.Line},{at.Column}): {Severity.ToString().ToLowerInvariant()} {Id}: {Message}";
    }
}

/// <summary>Ids of the diagnostics the runtime reports in <see cref="SyntaxTree.Diagnostics"/>.</summary>
public static class DiagnosticIds
{
    /// <summary>Unrecognised characters (one per run).</summary>
    public const string UnrecognizedCharacters = "AL1001";

    /// <summary>Expected X, found Y.</summary>
    public const string Expected = "AL1002";

    /// <summary>Unexpected token (single-token deletion).</summary>
    public const string UnexpectedToken = "AL1003";

    /// <summary>Unterminated construct reported by an external token.</summary>
    public const string Unterminated = "AL1004";
}

/// <summary>The message table: one template per diagnostic id.</summary>
public static class DiagnosticMessages
{
    private static readonly Dictionary<string, (Severity Severity, string Template)> Table = new()
    {
        [DiagnosticIds.UnrecognizedCharacters] = (Severity.Error, "unrecognised characters '{0}'"),
        [DiagnosticIds.Expected] = (Severity.Error, "expected {0}, found {1}"),
        [DiagnosticIds.UnexpectedToken] = (Severity.Error, "unexpected {0}"),
        [DiagnosticIds.Unterminated] = (Severity.Error, "unterminated {0}"),
    };

    /// <summary>Severity registered for <paramref name="id"/>.</summary>
    public static Severity SeverityOf(string id) =>
        Table.TryGetValue(id, out var entry) ? entry.Severity : throw new ArgumentException($"Unknown diagnostic id '{id}'.", nameof(id));

    /// <summary>Formats the message of <paramref name="id"/> with <paramref name="args"/>.</summary>
    public static string Format(string id, params object?[] args) =>
        Table.TryGetValue(id, out var entry)
            ? string.Format(CultureInfo.InvariantCulture, entry.Template, args)
            : throw new ArgumentException($"Unknown diagnostic id '{id}'.", nameof(id));

    /// <summary>Creates a diagnostic of <paramref name="id"/> at <paramref name="span"/>.</summary>
    public static Diagnostic Create(string id, TextSpan span, params object?[] args) =>
        new(id, SeverityOf(id), span, Format(id, args));
}
