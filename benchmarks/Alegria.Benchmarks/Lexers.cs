using System.Buffers;
using System.Text.RegularExpressions;
using K = Alegria.Benchmarks.MiniCToken;

namespace Alegria.Benchmarks;

/// <summary>
/// Strategy (b) of M4: switch on the first character, literals matched inline, one
/// <c>ValueMatch</c> per pattern token (section 8). Written by hand in the shape the generator emits.
/// </summary>
public static class SwitchLexer
{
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
                case (ushort)K.Whitespace or (ushort)K.LineComment or (ushort)K.BlockComment:
                    builder.AddTrivia(kind, pos, length);
                    break;
                case (ushort)K.Error:
                    builder.AddToken(kind, pos, length, flags: TokenFlags.Error);
                    break;
                default:
                    builder.AddToken(kind, pos, length);
                    break;
            }
            pos += length;
        }
        return builder.Complete((ushort)K.EndOfInput);
    }

    private static ushort Lit(K kind, int len, out int length) { length = len; return (ushort)kind; }

    private static ushort Two(ReadOnlySpan<char> s, int pos, char second, K pair, K single, out int length) =>
        pos + 1 < s.Length && s[pos + 1] == second ? Lit(pair, 2, out length) : Lit(single, 1, out length);

    private static ushort NextKind(ReadOnlySpan<char> s, int pos, out int length)
    {
        char c = s[pos];
        switch (c)
        {
            case ' ' or '\t' or '\r' or '\n':
                LexerHelpers.TryMatch(MiniCLexer.WsRegex(), s, pos, out length); return (ushort)K.Whitespace;
            case '=': return Two(s, pos, '=', K.EqEq, K.Assign, out length);
            case '!': return Two(s, pos, '=', K.NotEq, K.Bang, out length);
            case '<': return Two(s, pos, '=', K.LessEq, K.Less, out length);
            case '>': return Two(s, pos, '=', K.GreaterEq, K.Greater, out length);
            case '&': return Two(s, pos, '&', K.AndAnd, K.Amp, out length);
            case '|': return Two(s, pos, '|', K.OrOr, K.Pipe, out length);
            case '+':
                if (pos + 1 < s.Length && s[pos + 1] == '+') return Lit(K.PlusPlus, 2, out length);
                return Two(s, pos, '=', K.PlusEq, K.Plus, out length);
            case '-':
                if (pos + 1 < s.Length && s[pos + 1] == '-') return Lit(K.MinusMinus, 2, out length);
                return Two(s, pos, '=', K.MinusEq, K.Minus, out length);
            case '/':
                if (LexerHelpers.TryMatch(MiniCLexer.LineCommentRegex(), s, pos, out length)) return (ushort)K.LineComment;
                if (LexerHelpers.TryMatch(MiniCLexer.BlockCommentRegex(), s, pos, out length)) return (ushort)K.BlockComment;
                return Lit(K.Slash, 1, out length);
            case '*': return Lit(K.Star, 1, out length);
            case '%': return Lit(K.Percent, 1, out length);
            case ';': return Lit(K.Semi, 1, out length);
            case ',': return Lit(K.Comma, 1, out length);
            case '.': return Lit(K.Dot, 1, out length);
            case '(': return Lit(K.LParen, 1, out length);
            case ')': return Lit(K.RParen, 1, out length);
            case '{': return Lit(K.LBrace, 1, out length);
            case '}': return Lit(K.RBrace, 1, out length);
            case '[': return Lit(K.LBracket, 1, out length);
            case ']': return Lit(K.RBracket, 1, out length);
            case '"':
                if (LexerHelpers.TryMatch(MiniCLexer.StringRegex(), s, pos, out length)) return (ushort)K.String;
                break;
            case '\'':
                if (LexerHelpers.TryMatch(MiniCLexer.CharRegex(), s, pos, out length)) return (ushort)K.CharLit;
                break;
            case >= '0' and <= '9':
                LexerHelpers.TryMatch(MiniCLexer.NumberRegex(), s, pos, out length); return (ushort)K.Number;
            case '_' or (>= 'a' and <= 'z') or (>= 'A' and <= 'Z'):
                LexerHelpers.TryMatch(MiniCLexer.IdentRegex(), s, pos, out length);
                return Keyword(s.Slice(pos, length));
        }
        int end = pos + 1;
        while (end < s.Length && !Starts.Contains(s[end])) end++;
        length = end - pos;
        return (ushort)K.Error;
    }

    private static readonly SearchValues<char> Starts =
        SearchValues.Create(" \t\r\n=!<>&|+-/*%;,.(){}[]\"'0123456789_abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ");

    private static ushort Keyword(ReadOnlySpan<char> t) => t.Length switch
    {
        2 when t.SequenceEqual("if") => (ushort)K.If,
        3 when t.SequenceEqual("int") => (ushort)K.Int,
        3 when t.SequenceEqual("for") => (ushort)K.For,
        4 when t.SequenceEqual("char") => (ushort)K.Char,
        4 when t.SequenceEqual("void") => (ushort)K.Void,
        4 when t.SequenceEqual("else") => (ushort)K.Else,
        5 when t.SequenceEqual("while") => (ushort)K.While,
        5 when t.SequenceEqual("break") => (ushort)K.Break,
        6 when t.SequenceEqual("return") => (ushort)K.Return,
        6 when t.SequenceEqual("struct") => (ushort)K.Struct,
        _ => (ushort)K.Ident,
    };

    internal static ushort KeywordOf(ReadOnlySpan<char> t) => Keyword(t);
}

/// <summary>
/// Strategy (a) of M4: one alternation regex with a named group per token, checked in order
/// after each match. Longer literals come first so the alternation picks the longest literal.
/// </summary>
public static partial class AlternationLexer
{
    // Group order = token order below; a Match is needed to see which group matched.
    [GeneratedRegex(@"\G(?:(?<Whitespace>[ \t\r\n]+)|(?<LineComment>//[^\n]*)|(?<BlockComment>/\*(?:[^*]|\*(?!/))*\*/)" +
                    @"|(?<Ident>[A-Za-z_][A-Za-z0-9_]*)|(?<Number>[0-9]+(?:\.[0-9]+)?)|(?<String>""(?:[^""\\\n]|\\.)*"")|(?<CharLit>'(?:[^'\\\n]|\\.)')" +
                    @"|(?<EqEq>==)|(?<NotEq>!=)|(?<LessEq><=)|(?<GreaterEq>>=)|(?<AndAnd>&&)|(?<OrOr>\|\|)|(?<PlusPlus>\+\+)|(?<MinusMinus>--)|(?<PlusEq>\+=)|(?<MinusEq>-=)" +
                    @"|(?<Plus>\+)|(?<Minus>-)|(?<Star>\*)|(?<Slash>/)|(?<Percent>%)|(?<Assign>=)|(?<Less><)|(?<Greater>>)|(?<Bang>!)|(?<Amp>&)|(?<Pipe>\|)" +
                    @"|(?<Semi>;)|(?<Comma>,)|(?<Dot>\.)|(?<LParen>\()|(?<RParen>\))|(?<LBrace>\{)|(?<RBrace>\})|(?<LBracket>\[)|(?<RBracket>\]))",
                    RegexOptions.ExplicitCapture)]
    private static partial Regex All();

    private static readonly (int Group, ushort Kind)[] Groups = BuildGroups();

    private static (int, ushort)[] BuildGroups()
    {
        Regex r = All();
        return r.GetGroupNames().Where(n => n != "0")
            .Select(n => (r.GroupNumberFromName(n), (ushort)Enum.Parse<K>(n))).ToArray();
    }

    public static TokenBuffer Lex(string source)
    {
        var builder = new TokenBufferBuilder(source);
        Regex regex = All();
        int pos = 0;
        while (pos < source.Length)
        {
            Match m = regex.Match(source, pos);
            if (!m.Success || m.Index != pos)
            {
                int end = pos + 1;
                while (end < source.Length)
                {
                    Match next = regex.Match(source, end);
                    if (next.Success && next.Index == end) break;
                    end++;
                }
                builder.AddToken((ushort)K.Error, pos, end - pos, flags: TokenFlags.Error);
                pos = end;
                continue;
            }
            ushort kind = 0;
            foreach ((int group, ushort k) in Groups)
            {
                if (m.Groups[group].Success) { kind = k; break; }
            }
            if (kind is (ushort)K.Whitespace or (ushort)K.LineComment or (ushort)K.BlockComment)
                builder.AddTrivia(kind, pos, m.Length);
            else
            {
                if (kind == (ushort)K.Ident) kind = SwitchLexer.KeywordOf(source.AsSpan(pos, m.Length));
                builder.AddToken(kind, pos, m.Length);
            }
            pos += m.Length;
        }
        return builder.Complete((ushort)K.EndOfInput);
    }
}
