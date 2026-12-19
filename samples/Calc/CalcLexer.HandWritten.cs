using System;
using System.Buffers;
using System.Text.RegularExpressions;
using Alegria;
using K = Demo.Calc.CalcKinds;

namespace Demo.Calc;

/// <summary>Token kinds as <c>ushort</c> constants, the way generated code refers to them.</summary>
internal static class CalcKinds
{
    public const ushort Plus = (ushort)CalcToken.Plus;
    public const ushort Minus = (ushort)CalcToken.Minus;
    public const ushort Star = (ushort)CalcToken.Star;
    public const ushort Slash = (ushort)CalcToken.Slash;
    public const ushort LParen = (ushort)CalcToken.LParen;
    public const ushort RParen = (ushort)CalcToken.RParen;
    public const ushort Assign = (ushort)CalcToken.Assign;
    public const ushort Semi = (ushort)CalcToken.Semi;
    public const ushort Let = (ushort)CalcToken.Let;
    public const ushort Print = (ushort)CalcToken.Print;
    public const ushort Number = (ushort)CalcToken.Number;
    public const ushort Ident = (ushort)CalcToken.Ident;
    public const ushort Whitespace = (ushort)CalcToken.Whitespace;
    public const ushort Comment = (ushort)CalcToken.Comment;
    public const ushort EndOfInput = (ushort)CalcToken.EndOfInput;
    public const ushort Error = (ushort)CalcToken.Error;
}

// The M1 hand-written lexer, kept as an independent baseline for the generated CalcLexer.Lex
// (M5): first-char switch, unrolled literal matching, per-token regex calls, maximal munch,
// keyword reclassification and error runs (section 8). It has its own copies of the patterns.
public static partial class HandWrittenCalcLexer
{
    [GeneratedRegex(@"\G\d+(?:\.\d+)?")] private static partial Regex Number();
    [GeneratedRegex(@"\G[A-Za-z_]\w*")] private static partial Regex Ident();
    [GeneratedRegex(@"\G\s+")] private static partial Regex Ws();
    [GeneratedRegex(@"\G//[^\n]*")] private static partial Regex LineComment();

    // Every character that can start a token in the default mode.
    private static readonly SearchValues<char> FirstChars =
        SearchValues.Create("+-*/()=;0123456789_ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz \t\r\n\f\v");

    /// <summary>Lexes <paramref name="source"/> into a token buffer. Never throws on bad input.</summary>
    public static TokenBuffer Lex(string source)
    {
        var builder = new TokenBufferBuilder(source);
        ReadOnlySpan<char> s = source;
        int pos = 0;
        while (pos < s.Length)
        {
            ushort kind = NextKind(s, pos, out int length);
            switch (kind)
            {
                case K.Whitespace:
                case K.Comment:
                    builder.AddTrivia(kind, pos, length);
                    break;
                case K.Error:
                    builder.AddToken(kind, pos, length, flags: TokenFlags.Error);
                    builder.AddDiagnostic(DiagnosticMessages.Create(DiagnosticIds.UnrecognizedCharacters,
                        new TextSpan(pos, length), source.Substring(pos, length)));
                    break;
                default:
                    builder.AddToken(kind, pos, length);
                    break;
            }
            pos += length;
        }
        return builder.Complete(K.EndOfInput);
    }

    private static ushort NextKind(ReadOnlySpan<char> s, int pos, out int length)
    {
        switch (s[pos])
        {
            case '+': length = 1; return K.Plus;
            case '-': length = 1; return K.Minus;
            case '*': length = 1; return K.Star;
            case '/':
                if (LexerHelpers.TryMatch(LineComment(), s, pos, out length)) return K.Comment; // longer than '/'
                length = 1; return K.Slash;
            case '(': length = 1; return K.LParen;
            case ')': length = 1; return K.RParen;
            case '=': length = 1; return K.Assign;
            case ';': length = 1; return K.Semi;
            case >= '0' and <= '9':
                LexerHelpers.TryMatch(Number(), s, pos, out length); return K.Number;
            case '_' or (>= 'a' and <= 'z') or (>= 'A' and <= 'Z'):
                LexerHelpers.TryMatch(Ident(), s, pos, out length);
                return ClassifyKeyword(s.Slice(pos, length));
            case ' ' or '\t' or '\r' or '\n' or '\f' or '\v':
                LexerHelpers.TryMatch(Ws(), s, pos, out length); return K.Whitespace;
            default:
                // Non-ASCII first characters: try the patterns whose first-char set reaches beyond ASCII.
                if (LexerHelpers.TryMatch(Ws(), s, pos, out length)) return K.Whitespace;
                if (LexerHelpers.TryMatch(Number(), s, pos, out length)) return K.Number;
                return LexErrorRun(s, pos, out length);
        }
    }

    // Generated shape: switch on length, then on content.
    private static ushort ClassifyKeyword(ReadOnlySpan<char> text) => text.Length switch
    {
        3 when text.SequenceEqual("let") => K.Let,
        5 when text.SequenceEqual("print") => K.Print,
        _ => K.Ident,
    };

    // Consumes characters up to the next one that can start a token, as one error token.
    private static ushort LexErrorRun(ReadOnlySpan<char> s, int pos, out int length)
    {
        int end = pos + 1;
        while (end < s.Length && !CanStartToken(s[end]))
            end++;
        length = end - pos;
        return K.Error;
    }

    private static bool CanStartToken(char c) =>
        FirstChars.Contains(c) || (c >= 0x80 && (char.IsWhiteSpace(c) || char.IsDigit(c)));
}
