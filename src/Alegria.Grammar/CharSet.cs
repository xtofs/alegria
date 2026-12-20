using System;
using System.Text;

namespace Alegria.Grammar;

/// <summary>Classes of non-ASCII characters a <see cref="CharSet"/> may include.</summary>
[Flags]
public enum NonAsciiClasses : byte
{
    /// <summary>No non-ASCII characters.</summary>
    None = 0,

    /// <summary>Non-ASCII whitespace (<c>\s</c>).</summary>
    Whitespace = 1,

    /// <summary>Non-ASCII decimal digits (<c>\d</c>).</summary>
    Digit = 2,

    /// <summary>Non-ASCII word characters (<c>\w</c>).</summary>
    Word = 4,

    /// <summary>Every non-ASCII character.</summary>
    Any = 8,
}

/// <summary>
/// A first-character set for the lexer's dispatch (section 8): exact for ASCII, by class for
/// everything else. It is a prefilter, so over-approximation is always safe.
/// </summary>
public readonly record struct CharSet(ulong Low, ulong High, NonAsciiClasses NonAscii)
{
    /// <summary>The empty set.</summary>
    public static CharSet Empty => default;

    /// <summary>Every character.</summary>
    public static CharSet Any => new(ulong.MaxValue, ulong.MaxValue, NonAsciiClasses.Any);

    /// <summary>True when the set contains every character.</summary>
    public bool IsAny => Low == ulong.MaxValue && High == ulong.MaxValue && (NonAscii & NonAsciiClasses.Any) != 0;

    /// <summary>True when the set is empty.</summary>
    public bool IsEmpty => Low == 0 && High == 0 && NonAscii == NonAsciiClasses.None;

    /// <summary>A set holding one character; non-ASCII characters widen to all non-ASCII.</summary>
    public static CharSet Of(char c) => c < 128 ? Range(c, c) : new CharSet(0, 0, NonAsciiClasses.Any);

    /// <summary>A set holding the range <paramref name="from"/>..<paramref name="to"/>.</summary>
    public static CharSet Range(char from, char to)
    {
        ulong low = 0, high = 0;
        NonAsciiClasses rest = NonAsciiClasses.None;
        for (int c = from; c <= to; c++)
        {
            if (c >= 128) { rest = NonAsciiClasses.Any; break; }
            if (c < 64) low |= 1UL << c; else high |= 1UL << (c - 64);
        }
        return new CharSet(low, high, rest);
    }

    /// <summary>ASCII <c>\d</c> plus non-ASCII digits.</summary>
    public static CharSet Digits => Range('0', '9') with { NonAscii = NonAsciiClasses.Digit };

    /// <summary>ASCII <c>\s</c> plus non-ASCII whitespace.</summary>
    public static CharSet Whitespace =>
        (Of(' ') | Of('\t') | Of('\n') | Of('\v') | Of('\f') | Of('\r')) with { NonAscii = NonAsciiClasses.Whitespace };

    /// <summary>ASCII <c>\w</c> plus non-ASCII word characters.</summary>
    public static CharSet Word =>
        (Range('a', 'z') | Range('A', 'Z') | Range('0', '9') | Of('_')) with { NonAscii = NonAsciiClasses.Word };

    /// <summary>Union.</summary>
    public static CharSet operator |(CharSet a, CharSet b) => new(a.Low | b.Low, a.High | b.High, Normalize(a.NonAscii | b.NonAscii));

    /// <summary>The ASCII complement; all non-ASCII characters are included.</summary>
    public CharSet Complement() => new(~Low, ~High, NonAsciiClasses.Any);

    /// <summary>True when <paramref name="c"/> may start a match.</summary>
    public bool Contains(char c)
    {
        if (c < 64) return (Low & (1UL << c)) != 0;
        if (c < 128) return (High & (1UL << (c - 64))) != 0;
        if ((NonAscii & NonAsciiClasses.Any) != 0) return true;
        if ((NonAscii & NonAsciiClasses.Whitespace) != 0 && char.IsWhiteSpace(c)) return true;
        if ((NonAscii & NonAsciiClasses.Digit) != 0 && char.IsDigit(c)) return true;
        if ((NonAscii & NonAsciiClasses.Word) != 0 && (char.IsLetterOrDigit(c) || c == '_')) return true;
        return false;
    }

    private static NonAsciiClasses Normalize(NonAsciiClasses c) =>
        (c & NonAsciiClasses.Any) != 0 ? NonAsciiClasses.Any : c;

    /// <summary>
    /// The set in .NET regex notation, such as <c>\d</c>, <c>[A-Z_a-z]</c> or <c>[^\n\r"]</c>.
    /// Non-ASCII classes print as the class escape they came from (<c>\d</c>, <c>\s</c>, <c>\w</c>);
    /// a set with every non-ASCII character prints as a negated class, and every character as
    /// <c>[\s\S]</c>.
    /// </summary>
    public override string ToString()
    {
        if (IsAny)
        {
            return @"[\s\S]";
        }
        if ((NonAscii & NonAsciiClasses.Any) != 0)
        {
            // Everything outside ASCII is in: list the ASCII characters that are not.
            CharSet self = this;
            return "[^" + Members(c => !self.Contains(c)) + "]";
        }

        var escapes = new StringBuilder();
        CharSet rest = this;
        if ((NonAscii & NonAsciiClasses.Word) != 0)
        {
            escapes.Append(@"\w");
            rest = rest.Without(Word);
        }
        if ((NonAscii & NonAsciiClasses.Digit) != 0 && (NonAscii & NonAsciiClasses.Word) == 0)
        {
            escapes.Append(@"\d");
            rest = rest.Without(Digits);
        }
        if ((NonAscii & NonAsciiClasses.Whitespace) != 0)
        {
            escapes.Append(@"\s");
            rest = rest.Without(Whitespace);
        }
        string members = Members(c => rest.Contains(c) && c < 128);
        if (members.Length == 0 && escapes.Length == 2)
        {
            return escapes.ToString(); // a lone \d, \s or \w
        }
        return "[" + escapes + members + "]";
    }

    private CharSet Without(CharSet other) => new(Low & ~other.Low, High & ~other.High, NonAsciiClasses.None);

    // ASCII characters for which include holds, as the body of a character class; runs of three
    // or more become ranges.
    private static string Members(Func<char, bool> include)
    {
        var sb = new StringBuilder();
        for (int c = 0; c < 128; c++)
        {
            if (!include((char)c))
            {
                continue;
            }
            int end = c;
            while (end + 1 < 128 && include((char)(end + 1)))
            {
                end++;
            }
            sb.Append(Show(c));
            if (end - c >= 2)
            {
                sb.Append('-').Append(Show(end));
            }
            else if (end > c)
            {
                sb.Append(Show(end));
            }
            c = end;
        }
        return sb.ToString();

        static string Show(int c) => c switch
        {
            '\t' => @"\t",
            '\n' => @"\n",
            '\v' => @"\v",
            '\f' => @"\f",
            '\r' => @"\r",
            '\\' or ']' or '[' or '^' or '-' => "\\" + (char)c,
            _ when c >= 32 && c < 127 => ((char)c).ToString(),
            _ => $"\\x{c:X2}",
        };
    }
}

/// <summary>Result of <see cref="FirstChars.Compute"/>.</summary>
/// <param name="Set">Characters a match can start with.</param>
/// <param name="FellBack">True when an unsupported construct widened the set to every character (AL0110).</param>
public readonly record struct FirstCharsResult(CharSet Set, bool FellBack);

/// <summary>
/// Computes first-character sets from a regex subset (section 8): literals, escapes, classes,
/// <c>.</c>, groups, alternation and quantifiers. Anything else (lookarounds, <c>\p{...}</c>,
/// backreferences, inline options, class subtraction) widens the set to every character.
/// </summary>
public static class FirstChars
{
    /// <summary>Computes the first-character set of <paramref name="pattern"/>.</summary>
    public static FirstCharsResult Compute(string pattern)
    {
        try
        {
            var parser = new Parser(pattern);
            var (set, _) = parser.ParseAlternation();
            if (parser.Pos != pattern.Length) throw new UnsupportedException();
            return new FirstCharsResult(set, false);
        }
        catch (UnsupportedException)
        {
            return new FirstCharsResult(CharSet.Any, true);
        }
    }

    private sealed class UnsupportedException : Exception { }

    private sealed class Parser(string pattern)
    {
        public int Pos;

        private bool AtEnd => Pos >= pattern.Length;
        private char Peek => pattern[Pos];

        // Returns (first set, nullable).
        public (CharSet, bool) ParseAlternation()
        {
            var (set, nullable) = ParseSequence();
            while (!AtEnd && Peek == '|')
            {
                Pos++;
                var (s, n) = ParseSequence();
                set |= s;
                nullable |= n;
            }
            return (set, nullable);
        }

        private (CharSet, bool) ParseSequence()
        {
            CharSet set = CharSet.Empty;
            bool nullable = true;
            while (!AtEnd && Peek != '|' && Peek != ')')
            {
                var (s, n) = ParseQuantified();
                if (nullable) set |= s;
                nullable &= n;
            }
            return (set, nullable);
        }

        private (CharSet, bool) ParseQuantified()
        {
            var (set, nullable) = ParseAtom();
            while (!AtEnd)
            {
                char c = Peek;
                if (c is '*' or '?') { Pos++; nullable = true; }
                else if (c == '+') { Pos++; }
                else if (c == '{' && TryParseBraces(out int min)) { if (min == 0) nullable = true; }
                else break;
                if (!AtEnd && Peek == '?') Pos++; // lazy quantifier
            }
            return (set, nullable);
        }

        private bool TryParseBraces(out int min)
        {
            int start = Pos;
            min = 0;
            Pos++;
            int digits = 0;
            while (!AtEnd && char.IsDigit(Peek)) { min = min * 10 + (Peek - '0'); Pos++; digits++; }
            if (digits == 0) { Pos = start; return false; }
            if (!AtEnd && Peek == ',') { Pos++; while (!AtEnd && char.IsDigit(Peek)) Pos++; }
            if (AtEnd || Peek != '}') { Pos = start; return false; }
            Pos++;
            return true;
        }

        private (CharSet, bool) ParseAtom()
        {
            char c = pattern[Pos++];
            switch (c)
            {
                case '^': case '$':
                    return (CharSet.Empty, true);
                case '.':
                    return (CharSet.Any, false);
                case '[':
                    return (ParseClass(), false);
                case '(':
                    return ParseGroup();
                case '\\':
                    return ParseEscape(inClass: false);
                case '*': case '+': case '?': case '{':
                    throw new UnsupportedException();
                default:
                    return (CharSet.Of(c), false);
            }
        }

        private (CharSet, bool) ParseGroup()
        {
            if (!AtEnd && Peek == '?')
            {
                Pos++;
                if (AtEnd) throw new UnsupportedException();
                char k = pattern[Pos];
                if (k == ':' || k == '>') Pos++;                     // non-capturing, atomic
                else if (k == '<' && Pos + 1 < pattern.Length && pattern[Pos + 1] is not ('=' or '!'))
                    SkipName('>');                                   // named group
                else if (k == '\'') SkipName('\'');
                else if (k is '=' or '!' || (k == '<' && Pos + 1 < pattern.Length && pattern[Pos + 1] is '=' or '!'))
                {
                    // A lookaround is zero-width: it adds no first character and matches empty. Skipping it
                    // can only widen the set (the following elements decide), which is safe.
                    Pos += k == '<' ? 2 : 1;
                    ParseAlternation();
                    if (AtEnd || Peek != ')') throw new UnsupportedException();
                    Pos++;
                    return (CharSet.Empty, true);
                }
                else throw new UnsupportedException();               // inline options, conditionals
            }
            var result = ParseAlternation();
            if (AtEnd || Peek != ')') throw new UnsupportedException();
            Pos++;
            return result;
        }

        private void SkipName(char close)
        {
            Pos++;
            while (!AtEnd && Peek != close) Pos++;
            if (AtEnd) throw new UnsupportedException();
            Pos++;
        }

        private (CharSet, bool) ParseEscape(bool inClass)
        {
            if (AtEnd) throw new UnsupportedException();
            char e = pattern[Pos++];
            switch (e)
            {
                case 'd': return (CharSet.Digits, false);
                case 'D': return (CharSet.Digits.Complement(), false);
                case 'w': return (CharSet.Word, false);
                case 'W': return (CharSet.Word.Complement(), false);
                case 's': return (CharSet.Whitespace, false);
                case 'S': return (CharSet.Whitespace.Complement(), false);
                case 'G': case 'A': case 'z': case 'Z':
                    if (inClass) throw new UnsupportedException();
                    return (CharSet.Empty, true);
                case 'b':
                    if (inClass) return (CharSet.Of('\b'), false);
                    return (CharSet.Empty, true);
                case 'B':
                    if (inClass) throw new UnsupportedException();
                    return (CharSet.Empty, true);
                case 'n': return (CharSet.Of('\n'), false);
                case 't': return (CharSet.Of('\t'), false);
                case 'r': return (CharSet.Of('\r'), false);
                case 'f': return (CharSet.Of('\f'), false);
                case 'v': return (CharSet.Of('\v'), false);
                case 'e': return (CharSet.Of('\u001B'), false);
                case 'a': return (CharSet.Of('\a'), false);
                case '0': return (CharSet.Of('\0'), false);
                case 'x': return (CharSet.Of(ParseHex(2)), false);
                case 'u': return (CharSet.Of(ParseHex(4)), false);
                default:
                    if (char.IsLetterOrDigit(e)) throw new UnsupportedException(); // \p, \k, backreferences, ...
                    return (CharSet.Of(e), false);
            }
        }

        private char ParseHex(int digits)
        {
            if (Pos + digits > pattern.Length) throw new UnsupportedException();
            int value = 0;
            for (int i = 0; i < digits; i++)
            {
                int d = Uri.IsHexDigit(pattern[Pos + i]) ? Convert.ToInt32(pattern[Pos + i].ToString(), 16) : throw new UnsupportedException();
                value = value * 16 + d;
            }
            Pos += digits;
            return (char)value;
        }

        // Parses a class after '['; returns its set.
        private CharSet ParseClass()
        {
            bool negated = !AtEnd && Peek == '^';
            if (negated) Pos++;
            CharSet set = CharSet.Empty;
            bool first = true;
            while (true)
            {
                if (AtEnd) throw new UnsupportedException();
                char c = Peek;
                if (c == ']' && !first) { Pos++; break; }
                first = false;
                if (c == '[') throw new UnsupportedException(); // subtraction or nested classes

                CharSet item;
                char? single = null;
                Pos++;
                if (c == '\\')
                {
                    char before = AtEnd ? '\0' : Peek;
                    (item, _) = ParseEscape(inClass: true);
                    if (!(before is 'd' or 'D' or 'w' or 'W' or 's' or 'S'))
                        single = Single(item);
                }
                else
                {
                    item = CharSet.Of(c);
                    single = c;
                }

                // Range a-z (a '-' before ']' is literal).
                if (single.HasValue && !AtEnd && Peek == '-' && Pos + 1 < pattern.Length && pattern[Pos + 1] != ']')
                {
                    Pos++;
                    char hi;
                    char h = pattern[Pos++];
                    if (h == '\\')
                    {
                        var (hs, _) = ParseEscape(inClass: true);
                        hi = Single(hs) ?? throw new UnsupportedException();
                    }
                    else hi = h;
                    item = single.Value <= hi ? CharSet.Range(single.Value, hi) : throw new UnsupportedException();
                }
                set |= item;
            }
            return negated ? set.Complement() : set;
        }

        // The one ASCII character in a set built from a single escape, or null (non-ASCII widened).
        private static char? Single(CharSet s)
        {
            if (s.NonAscii != NonAsciiClasses.None) return null;
            for (int c = 0; c < 128; c++) if (s.Contains((char)c)) return (char)c;
            return null;
        }
    }
}
