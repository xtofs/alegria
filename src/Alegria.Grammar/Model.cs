using System;

namespace Alegria.Grammar;

/// <summary>A whole grammar: the lexer, the rules and the start rule (section 7).</summary>
/// <param name="Namespace">Namespace of the parser class.</param>
/// <param name="ParserName">Name of the parser class.</param>
/// <param name="Lexer">The lexer model.</param>
/// <param name="Rules">Rules in declaration order.</param>
/// <param name="StartRule">Name of the start rule (the first rule).</param>
public sealed record GrammarModel(string Namespace, string ParserName, LexerModel Lexer,
                                  EquatableArray<RuleModel> Rules, string StartRule);

/// <summary>The lexer: token enum, tokens and modes.</summary>
/// <param name="EnumName">Name of the token enum.</param>
/// <param name="LexerName">Name of the lexer class.</param>
/// <param name="Tokens">Tokens in enum declaration order.</param>
/// <param name="Modes">Mode names; index 0 is the default mode <c>""</c>.</param>
/// <param name="Brackets">Bracket pairs used for balanced skipping.</param>
public sealed record LexerModel(string EnumName, string LexerName, EquatableArray<TokenModel> Tokens,
                                EquatableArray<string> Modes, EquatableArray<BracketModel> Brackets);

/// <summary>Kinds of tokens (section 5).</summary>
public enum TokenKind
{
    /// <summary><c>[Literal("==")]</c>.</summary>
    Literal,

    /// <summary><c>[Keyword("let")]</c>.</summary>
    Keyword,

    /// <summary><c>[ContextualKeyword("get")]</c>.</summary>
    ContextualKeyword,

    /// <summary><c>[Pattern]</c>.</summary>
    Pattern,

    /// <summary><c>[Trivia]</c>.</summary>
    Trivia,

    /// <summary><c>[External]</c>.</summary>
    External,

    /// <summary><c>[EndOfInput]</c>.</summary>
    EndOfInput,

    /// <summary><c>[ErrorToken]</c>.</summary>
    Error,
}

/// <summary>One token enum member.</summary>
/// <param name="Name">Member name.</param>
/// <param name="Value">Numeric value (the token kind).</param>
/// <param name="Kind">Token kind.</param>
/// <param name="Text">Literal or keyword text.</param>
/// <param name="Pattern">Regex pattern of pattern and trivia tokens.</param>
/// <param name="RegexMethod">Name of the <c>[Token&lt;T&gt;]</c> regex method.</param>
/// <param name="Mode">Lexer mode name; <c>""</c> is the default mode.</param>
/// <param name="First">First-character set.</param>
/// <param name="Keywords">True for the token keywords are reclassified from.</param>
/// <param name="PushMode">Mode pushed after this token, or null.</param>
/// <param name="PopMode">True when the lexer pops the mode after this token.</param>
/// <param name="Loc">Source location.</param>
public sealed record TokenModel(string Name, ushort Value, TokenKind Kind, string? Text, string? Pattern,
                                string? RegexMethod, string Mode, CharSet First, bool Keywords,
                                string? PushMode, bool PopMode, SourceLocation Loc)
{
    /// <summary>Name in messages: quoted literal or keyword text, else the member name.</summary>
    public string DisplayName => Kind switch
    {
        TokenKind.Literal or TokenKind.Keyword or TokenKind.ContextualKeyword => "'" + Text + "'",
        TokenKind.EndOfInput => "end of input",
        _ => Name,
    };
}

/// <summary>A bracket pair, by token name.</summary>
/// <param name="Open">Opening bracket token.</param>
/// <param name="Close">Closing bracket token.</param>
public sealed record BracketModel(string Open, string Close);

/// <summary>Rule flags.</summary>
[Flags]
public enum RuleFlags
{
    /// <summary>None.</summary>
    None = 0,

    /// <summary><c>Hidden(...)</c>: the rule produces no node of its own.</summary>
    Hidden = 1,
}

/// <summary>One grammar rule.</summary>
/// <param name="Name">Rule name, which is also its node kind.</param>
/// <param name="Body">Rule body, with rule-level modifiers (Hidden, Label, SyncAt) lifted off.</param>
/// <param name="Flags">Rule flags.</param>
/// <param name="Label">Human name used in messages.</param>
/// <param name="SyncTokens">Extra recovery anchors (token names).</param>
/// <param name="Loc">Source location.</param>
public sealed record RuleModel(string Name, Expr Body, RuleFlags Flags, string? Label,
                               EquatableArray<string> SyncTokens, SourceLocation Loc)
{
    /// <summary>True when the rule produces no node of its own: hidden rules and Pratt rules (whose operator nodes are the nodes).</summary>
    public bool ProducesNoNode => (Flags & RuleFlags.Hidden) != 0 || Body is Pratt;
}
