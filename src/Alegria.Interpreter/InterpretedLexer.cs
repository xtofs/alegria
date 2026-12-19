using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Alegria.Grammar;

namespace Alegria.Interpreter;

/// <summary>
/// Lexes with the dispatch rules of section 8, driven from the IR instead of generated code:
/// first-character prefilter, literal matching, per-token regex calls, maximal munch (ties go to
/// the earlier enum member), keyword reclassification, modes and error runs.
/// </summary>
internal sealed class InterpretedLexer
{
    private sealed record Candidate(ushort Kind, int Order, string? Literal, Regex? Regex, CharSet First, bool IsTrivia,
                                    int PushMode, bool PopMode);

    private sealed class Mode
    {
        public readonly List<Candidate> Candidates = new();
        public CharSet StartChars = CharSet.Empty;
    }

    private readonly Mode[] _modes;
    private readonly ushort _endOfInput;
    private readonly ushort _error;
    private readonly ushort? _keywordsToken;
    private readonly Dictionary<string, (ushort Kind, bool Contextual)> _keywords = new(StringComparer.Ordinal);

    public InterpretedLexer(LexerModel lexer, IReadOnlyDictionary<string, Regex> regexes)
    {
        _modes = new Mode[lexer.Modes.Count];
        for (int i = 0; i < _modes.Length; i++) _modes[i] = new Mode();
        int order = 0;
        foreach (TokenModel t in lexer.Tokens)
        {
            int mode = IndexOf(lexer.Modes, t.Mode);
            int push = t.PushMode == null ? -1 : IndexOf(lexer.Modes, t.PushMode);
            switch (t.Kind)
            {
                case TokenKind.Literal:
                    Add(mode, new Candidate(t.Value, order, t.Text, null, t.First, false, push, t.PopMode));
                    break;
                case TokenKind.Pattern:
                case TokenKind.Trivia:
                    Add(mode, new Candidate(t.Value, order, null, regexes[t.Name], t.First, t.Kind == TokenKind.Trivia, push, t.PopMode));
                    if (t.Keywords) _keywordsToken = t.Value;
                    break;
                case TokenKind.Keyword:
                    _keywords[t.Text!] = (t.Value, false);
                    break;
                case TokenKind.ContextualKeyword:
                    _keywords[t.Text!] = (t.Value, true);
                    break;
                case TokenKind.External:
                    throw new NotSupportedException($"The interpreter does not run [External] tokens yet ({t.Name}).");
                case TokenKind.EndOfInput:
                    _endOfInput = t.Value;
                    break;
                case TokenKind.Error:
                    _error = t.Value;
                    break;
            }
            order++;
        }
    }

    private void Add(int mode, Candidate c)
    {
        _modes[mode].Candidates.Add(c);
        _modes[mode].StartChars |= c.First;
    }

    private static int IndexOf(EquatableArray<string> modes, string name)
    {
        for (int i = 0; i < modes.Count; i++) if (modes[i] == name) return i;
        throw new ArgumentException($"Unknown lexer mode '{name}'.");
    }

    // Maximal munch over the candidates whose first-character set admits source[pos]; ties go to
    // the earlier enum member. Null when nothing matches a non-empty prefix.
    private static Candidate? Match(Mode m, string source, int pos, out int bestLength)
    {
        char c = source[pos];
        Candidate? best = null;
        bestLength = 0;
        foreach (Candidate candidate in m.Candidates)
        {
            if (!candidate.First.Contains(c)) continue;
            int length;
            if (candidate.Literal != null)
                length = string.CompareOrdinal(source, pos, candidate.Literal, 0, candidate.Literal.Length) == 0 ? candidate.Literal.Length : 0;
            else
                LexerHelpers.TryMatch(candidate.Regex!, source, pos, out length);
            if (length > bestLength || (length == bestLength && length > 0 && candidate.Order < best!.Order))
            {
                best = candidate;
                bestLength = length;
            }
        }
        return best;
    }

    public TokenBuffer Lex(string source)
    {
        var builder = new TokenBufferBuilder(source);
        var modeStack = new Stack<int>();
        int mode = 0;
        int pos = 0;
        while (pos < source.Length)
        {
            Mode m = _modes[mode];
            Candidate? best = Match(m, source, pos, out int bestLength);

            if (best == null)
            {
                int end = pos + 1;
                // The run ends where a token can actually start: the prefilter alone is not
                // enough, since a character can pass it and still match nothing (Json: the 'n'
                // of an unquoted word passes for 'null').
                while (end < source.Length && (!m.StartChars.Contains(source[end]) || Match(m, source, end, out _) == null)) end++;
                builder.AddToken(_error, pos, end - pos, (byte)mode, TokenFlags.Error);
                builder.AddDiagnostic(DiagnosticMessages.Create(DiagnosticIds.UnrecognizedCharacters,
                    new TextSpan(pos, end - pos), source.Substring(pos, end - pos)));
                pos = end;
                continue;
            }

            if (best.IsTrivia)
            {
                builder.AddTrivia(best.Kind, pos, bestLength);
            }
            else
            {
                ushort kind = best.Kind;
                TokenFlags flags = TokenFlags.None;
                if (kind == _keywordsToken && _keywords.TryGetValue(source.Substring(pos, bestLength), out var keyword))
                {
                    if (keyword.Contextual) flags |= TokenFlags.ContextualKeyword;
                    else kind = keyword.Kind;
                }
                builder.AddToken(kind, pos, bestLength, (byte)mode, flags);
            }

            if (best.PushMode >= 0) { modeStack.Push(mode); mode = best.PushMode; }
            else if (best.PopMode && modeStack.Count > 0) mode = modeStack.Pop();
            pos += bestLength;
        }
        return builder.Complete(_endOfInput, (byte)mode);
    }
}
