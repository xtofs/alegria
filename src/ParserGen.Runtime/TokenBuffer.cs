using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace ParserGen;

/// <summary>Position data of one token: 12 bytes, stored apart from the kinds.</summary>
internal readonly struct TokenPosition(int start, int length, int triviaEnd)
{
    public readonly int Start = start;
    public readonly int Length = length;
    public readonly int TriviaEnd = triviaEnd;
}

/// <summary>
/// The output of a lexer and the input of a parser: the real tokens (always ending with one
/// end-of-input token), the trivia they own, the source text and the lexer's diagnostics.
/// </summary>
/// <remarks>
/// Tokens are stored as a structure of arrays. The parser's hot path reads only kinds, so they
/// live in their own dense <c>ushort</c> array (<see cref="Kinds"/>); start, length and trivia
/// end share a 12-byte array, and mode and flags a 2-byte one. <see cref="this[int]"/> assembles
/// a <see cref="Token"/> on demand.
/// </remarks>
public sealed class TokenBuffer
{
    private readonly ushort[] _kinds;
    private readonly TokenPosition[] _positions;
    private readonly (byte Mode, TokenFlags Flags)[] _attributes;
    private readonly int _count;
    private readonly Trivia[] _trivia;
    private readonly int _triviaCount;
    private readonly Diagnostic[] _diagnostics;

    internal TokenBuffer(string source, ushort[] kinds, TokenPosition[] positions, (byte, TokenFlags)[] attributes,
        int count, Trivia[] trivia, int triviaCount, Diagnostic[] diagnostics)
    {
        Source = source;
        _kinds = kinds;
        _positions = positions;
        _attributes = attributes;
        _count = count;
        _trivia = trivia;
        _triviaCount = triviaCount;
        _diagnostics = diagnostics;
    }

    /// <summary>The source text the tokens were lexed from.</summary>
    public string Source { get; }

    /// <summary>Number of real tokens, including the end-of-input token.</summary>
    public int Count => _count;

    /// <summary>The kinds of all real tokens, densely packed. The last one is the end-of-input kind.</summary>
    public ReadOnlySpan<ushort> Kinds => new(_kinds, 0, _count);

    /// <summary>All trivia pieces, in source order. Tokens refer to them by index.</summary>
    public ReadOnlySpan<Trivia> Trivia => new(_trivia, 0, _triviaCount);

    /// <summary>Diagnostics reported by the lexer (for example PG1001).</summary>
    public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics;

    /// <summary>Assembles the token at <paramref name="index"/>.</summary>
    public Token this[int index]
    {
        get
        {
            ref readonly TokenPosition p = ref _positions[CheckIndex(index)];
            var (mode, flags) = _attributes[index];
            return new Token(_kinds[index], mode, flags, p.Start, p.Length, p.TriviaEnd);
        }
    }

    /// <summary>Kind of the token at <paramref name="index"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ushort KindOf(int index) => _kinds[CheckIndex(index)];

    /// <summary>Source offset of the token at <paramref name="index"/>, excluding trivia.</summary>
    public int StartOf(int index) => _positions[CheckIndex(index)].Start;

    /// <summary>Length of the token at <paramref name="index"/>, excluding trivia.</summary>
    public int LengthOf(int index) => _positions[CheckIndex(index)].Length;

    /// <summary>Span of the token at <paramref name="index"/>, excluding trivia.</summary>
    public TextSpan SpanOf(int index)
    {
        ref readonly TokenPosition p = ref _positions[CheckIndex(index)];
        return new TextSpan(p.Start, p.Length);
    }

    /// <summary>Flags of the token at <paramref name="index"/>.</summary>
    public TokenFlags FlagsOf(int index) => _attributes[CheckIndex(index)].Flags;

    /// <summary>Lexer mode of the token at <paramref name="index"/>.</summary>
    public byte ModeOf(int index) => _attributes[CheckIndex(index)].Mode;

    /// <summary>Text of the token at <paramref name="index"/>, excluding trivia.</summary>
    public ReadOnlySpan<char> TextOf(int index)
    {
        ref readonly TokenPosition p = ref _positions[CheckIndex(index)];
        return Source.AsSpan(p.Start, p.Length);
    }

    /// <summary>Leading trivia of the token at <paramref name="index"/>.</summary>
    public ReadOnlySpan<Trivia> LeadingTrivia(int index)
    {
        int end = _positions[CheckIndex(index)].TriviaEnd;
        int start = index == 0 ? 0 : _positions[index - 1].TriviaEnd;
        return new ReadOnlySpan<Trivia>(_trivia, start, end - start);
    }

    /// <summary>Text of a trivia piece.</summary>
    public ReadOnlySpan<char> TextOf(in Trivia trivia) => Source.AsSpan(trivia.Start, trivia.Length);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int CheckIndex(int index)
    {
        if ((uint)index >= (uint)_count)
            ThrowIndex(index);
        return index;
    }

    private static void ThrowIndex(int index) => throw new ArgumentOutOfRangeException(nameof(index), index, "Token index out of range.");
}

/// <summary>
/// Builds a <see cref="TokenBuffer"/>. Used by generated and hand-written lexers: trivia added
/// with <see cref="AddTrivia"/> becomes the leading trivia of the next token added with
/// <see cref="AddToken"/>, or of the end-of-input token added by <see cref="Complete"/>.
/// </summary>
public sealed class TokenBufferBuilder
{
    private readonly string _source;
    private ushort[] _kinds;
    private TokenPosition[] _positions;
    private (byte Mode, TokenFlags Flags)[] _attributes;
    private int _count;
    private Trivia[] _trivia;
    private int _triviaCount;
    private bool _pendingNewline;
    private List<Diagnostic>? _diagnostics;
    private bool _completed;

    /// <summary>Creates a builder for <paramref name="source"/>.</summary>
    public TokenBufferBuilder(string source)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        // Rough guess: one token and one trivia piece per 4 characters.
        int guess = Math.Max(16, source.Length / 4);
        _kinds = new ushort[guess];
        _positions = new TokenPosition[guess];
        _attributes = new (byte, TokenFlags)[guess];
        _trivia = new Trivia[guess];
    }

    /// <summary>The source text.</summary>
    public string Source => _source;

    /// <summary>Adds a trivia piece, which will lead the next real token.</summary>
    public void AddTrivia(ushort kind, int start, int length)
    {
        EnsureNotCompleted();
        if (_triviaCount == _trivia.Length)
            Array.Resize(ref _trivia, _trivia.Length * 2);
        _trivia[_triviaCount++] = new Trivia(kind, start, length);
        if (!_pendingNewline && _source.AsSpan(start, length).IndexOfAny('\n', '\r') >= 0)
            _pendingNewline = true;
    }

    /// <summary>Adds a real token; pending trivia becomes its leading trivia.</summary>
    public void AddToken(ushort kind, int start, int length, byte mode = 0, TokenFlags flags = TokenFlags.None)
    {
        EnsureNotCompleted();
        if (_count == _kinds.Length)
        {
            int size = _kinds.Length * 2;
            Array.Resize(ref _kinds, size);
            Array.Resize(ref _positions, size);
            Array.Resize(ref _attributes, size);
        }
        if (_pendingNewline)
            flags |= TokenFlags.PrecededByNewline;
        _kinds[_count] = kind;
        _positions[_count] = new TokenPosition(start, length, _triviaCount);
        _attributes[_count] = (mode, flags);
        _count++;
        _pendingNewline = false;
    }

    /// <summary>Records a lexer diagnostic.</summary>
    public void AddDiagnostic(Diagnostic diagnostic)
    {
        EnsureNotCompleted();
        (_diagnostics ??= new List<Diagnostic>()).Add(diagnostic);
    }

    /// <summary>
    /// Adds the end-of-input token at the end of the source, which owns all remaining trivia,
    /// and returns the finished buffer. The builder cannot be used afterwards.
    /// </summary>
    public TokenBuffer Complete(ushort endOfInputKind, byte mode = 0)
    {
        AddToken(endOfInputKind, _source.Length, 0, mode);
        _completed = true;
        return new TokenBuffer(_source, _kinds, _positions, _attributes, _count, _trivia, _triviaCount,
            _diagnostics?.ToArray() ?? Array.Empty<Diagnostic>());
    }

    private void EnsureNotCompleted()
    {
        if (_completed)
            throw new InvalidOperationException("The token buffer has already been completed.");
    }
}
