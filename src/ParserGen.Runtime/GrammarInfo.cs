using System;

namespace ParserGen;

/// <summary>
/// Facts about one grammar that the runtime needs but cannot know: kind names for dumps and
/// messages, the end-of-input and error token kinds, and the bracket pairs used for balanced
/// skipping. Generated code emits one subclass per grammar.
/// </summary>
public abstract class GrammarInfo
{
    /// <summary>The node kind of error nodes. Generated <c>SyntaxKind</c> enums reserve 0 for it.</summary>
    public const ushort ErrorNodeKind = 0;

    /// <summary>Kind of the end-of-input token (the enum member marked <c>[EndOfInput]</c>).</summary>
    public abstract ushort EndOfInputKind { get; }

    /// <summary>Kind of the token the lexer emits for unrecognised characters (marked <c>[ErrorToken]</c>).</summary>
    public abstract ushort ErrorTokenKind { get; }

    /// <summary>Name of a token kind, for dumps (the enum member name).</summary>
    public abstract string TokenKindName(ushort kind);

    /// <summary>Name of a node kind, for dumps (the <c>SyntaxKind</c> member name).</summary>
    public abstract string NodeKindName(ushort kind);

    /// <summary>
    /// Name of a token kind in messages: the literal or keyword text in quotes, or the member
    /// name for pattern tokens. Defaults to <see cref="TokenKindName"/>.
    /// </summary>
    public virtual string TokenDisplayName(ushort kind) => TokenKindName(kind);

    /// <summary>Bracket pairs (open, close) skipped as units during error recovery.</summary>
    public virtual ReadOnlySpan<(ushort Open, ushort Close)> BracketPairs => default;
}
