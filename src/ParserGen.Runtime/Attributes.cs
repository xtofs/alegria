using System;

namespace ParserGen;

/// <summary>Marks a token enum member as fixed text, such as an operator or punctuation.</summary>
/// <param name="text">The token text.</param>
[AttributeUsage(AttributeTargets.Field)]
public sealed class LiteralAttribute(string text) : Attribute
{
    /// <summary>The token text.</summary>
    public string Text { get; } = text;
}

/// <summary>Marks a token enum member as a reserved word, reclassified from the <c>Keywords = true</c> pattern token.</summary>
/// <param name="text">The keyword text.</param>
[AttributeUsage(AttributeTargets.Field)]
public sealed class KeywordAttribute(string text) : Attribute
{
    /// <summary>The keyword text.</summary>
    public string Text { get; } = text;
}

/// <summary>Marks a word that stays an identifier but can be tested with <c>AtContextual</c>.</summary>
/// <param name="text">The keyword text.</param>
[AttributeUsage(AttributeTargets.Field)]
public sealed class ContextualKeywordAttribute(string text) : Attribute
{
    /// <summary>The keyword text.</summary>
    public string Text { get; } = text;
}

/// <summary>Marks a token enum member matched by a <c>[Token&lt;T&gt;]</c> regex method.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class PatternAttribute : Attribute
{
    /// <summary>True for the one token keywords are reclassified from (usually the identifier).</summary>
    public bool Keywords { get; init; }
}

/// <summary>Marks whitespace or comments, matched by a <c>[Token&lt;T&gt;]</c> regex method and attached to the next token.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class TriviaAttribute : Attribute;

/// <summary>
/// Marks a hand-written token, matched by a user method
/// <c>bool Lex&lt;Member&gt;(ReadOnlySpan&lt;char&gt; s, int pos, out int length)</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class ExternalAttribute : Attribute;

/// <summary>Marks the end-of-input token kind. Every token enum needs exactly one.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class EndOfInputAttribute : Attribute;

/// <summary>Marks the token kind used for unrecognised characters. Every token enum needs exactly one.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class ErrorTokenAttribute : Attribute;

/// <summary>Restricts a token to a lexer mode. Tokens without it live in the default mode <c>""</c>.</summary>
/// <param name="name">The mode name.</param>
[AttributeUsage(AttributeTargets.Field)]
public sealed class ModeAttribute(string name) : Attribute
{
    /// <summary>The mode name.</summary>
    public string Name { get; } = name;
}

/// <summary>After this token, the lexer pushes mode <paramref name="name"/>.</summary>
/// <param name="name">The mode to enter.</param>
[AttributeUsage(AttributeTargets.Field)]
public sealed class PushModeAttribute(string name) : Attribute
{
    /// <summary>The mode to enter.</summary>
    public string Name { get; } = name;
}

/// <summary>After this token, the lexer pops the current mode.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class PopModeAttribute : Attribute;

/// <summary>Connects a regex method of the lexer class to a <c>[Pattern]</c> or <c>[Trivia]</c> token.</summary>
/// <typeparam name="TKind">The token enum.</typeparam>
/// <param name="kind">The token the method matches.</param>
[AttributeUsage(AttributeTargets.Method)]
public sealed class TokenAttribute<TKind>(TKind kind) : Attribute where TKind : struct, Enum
{
    /// <summary>The token the method matches.</summary>
    public TKind Kind { get; } = kind;

    /// <summary>Optional first-character set override, for example <c>"0-9"</c>.</summary>
    public string? First { get; init; }
}

/// <summary>Marks a partial class as the lexer for token enum <typeparamref name="TToken"/>.</summary>
/// <typeparam name="TToken">The token enum.</typeparam>
[AttributeUsage(AttributeTargets.Class)]
public sealed class LexerAttribute<TToken> : Attribute where TToken : struct, Enum;

/// <summary>Marks a partial class deriving from <c>Grammar&lt;TToken&gt;</c> as the parser using lexer <typeparamref name="TLexer"/>.</summary>
/// <typeparam name="TLexer">The lexer class.</typeparam>
[AttributeUsage(AttributeTargets.Class)]
public sealed class ParserAttribute<TLexer> : Attribute where TLexer : class;

/// <summary>Declares a bracket pair on a lexer class; error recovery skips such pairs as units.</summary>
/// <param name="open">Literal text of the opening bracket.</param>
/// <param name="close">Literal text of the closing bracket.</param>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
public sealed class BracketsAttribute(string open, string close) : Attribute
{
    /// <summary>Literal text of the opening bracket.</summary>
    public string Open { get; } = open;

    /// <summary>Literal text of the closing bracket.</summary>
    public string Close { get; } = close;
}
