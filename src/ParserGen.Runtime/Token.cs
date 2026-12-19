using System;
using System.Runtime.InteropServices;

namespace ParserGen;

/// <summary>Flags attached to a token.</summary>
[Flags]
public enum TokenFlags : byte
{
    /// <summary>No flags.</summary>
    None = 0,

    /// <summary>The token was inserted by error recovery and has zero width.</summary>
    Missing = 1,

    /// <summary>The token covers characters the lexer could not recognise.</summary>
    Error = 2,

    /// <summary>The leading trivia of the token contains a line break.</summary>
    PrecededByNewline = 4,

    /// <summary>The token's text is a contextual keyword; its kind stays the identifier kind.</summary>
    ContextualKeyword = 8,
}

/// <summary>
/// A 16-byte snapshot of one lexed token, assembled on demand by <see cref="TokenBuffer"/>,
/// which stores tokens as a structure of arrays. Tokens store absolute offsets into the source;
/// the tree built from them stores widths only (decision D7).
/// </summary>
/// <remarks>
/// Trivia is always leading: a token owns the trivia between the previous token and itself, and
/// the end-of-input token owns the trivia at the end of the source. Because trivia is stored in
/// source order, a token's trivia starts where the previous token's trivia ends, so storing the
/// end index (<see cref="TriviaEnd"/>) is enough.
/// </remarks>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public readonly struct Token : IEquatable<Token>
{
    /// <summary>The token kind: the numeric value of the user's token enum member.</summary>
    public readonly ushort Kind;

    /// <summary>Index of the lexer mode the token was lexed in (decision D7).</summary>
    public readonly byte Mode;

    /// <summary>Token flags.</summary>
    public readonly TokenFlags Flags;

    /// <summary>Offset of the token's first character in the source.</summary>
    public readonly int Start;

    /// <summary>Number of characters of the token, excluding trivia.</summary>
    public readonly int Length;

    /// <summary>Index just past the token's last leading trivia piece in <see cref="TokenBuffer.Trivia"/>.</summary>
    public readonly int TriviaEnd;

    /// <summary>Creates a token.</summary>
    public Token(ushort kind, byte mode, TokenFlags flags, int start, int length, int triviaEnd)
    {
        Kind = kind;
        Mode = mode;
        Flags = flags;
        Start = start;
        Length = length;
        TriviaEnd = triviaEnd;
    }

    /// <summary>Offset just past the token's last character.</summary>
    public int End => Start + Length;

    /// <summary>The token's span, excluding trivia.</summary>
    public TextSpan Span => new(Start, Length);

    /// <summary>True when the token was inserted by error recovery.</summary>
    public bool IsMissing => (Flags & TokenFlags.Missing) != 0;

    /// <summary>True when the token covers unrecognised characters.</summary>
    public bool IsError => (Flags & TokenFlags.Error) != 0;

    /// <inheritdoc/>
    public bool Equals(Token other) =>
        Kind == other.Kind && Mode == other.Mode && Flags == other.Flags && Start == other.Start &&
        Length == other.Length && TriviaEnd == other.TriviaEnd;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is Token t && Equals(t);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Kind, Mode, Flags, Start, Length, TriviaEnd);

    /// <summary>Equality operator.</summary>
    public static bool operator ==(Token left, Token right) => left.Equals(right);

    /// <summary>Inequality operator.</summary>
    public static bool operator !=(Token left, Token right) => !left.Equals(right);

    /// <inheritdoc/>
    public override string ToString() => $"Token(kind {Kind}, {Start}..{End}, {Flags})";
}

/// <summary>One trivia piece (whitespace, comment) in the source.</summary>
/// <param name="Kind">The trivia token kind.</param>
/// <param name="Start">Offset of the first character.</param>
/// <param name="Length">Number of characters.</param>
public readonly record struct Trivia(ushort Kind, int Start, int Length)
{
    /// <summary>Offset just past the last character.</summary>
    public int End => Start + Length;

    /// <summary>The trivia's span.</summary>
    public TextSpan Span => new(Start, Length);
}
