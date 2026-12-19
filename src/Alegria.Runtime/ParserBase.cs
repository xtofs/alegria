using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;

namespace Alegria;

/// <summary>
/// Base class of every generated parser, hand-written parser and the interpreter. Its protected
/// API is the only thing parse methods call. It tracks the token position, writes events,
/// collects diagnostics and implements the recovery primitives of section 10.
/// </summary>
public abstract class ParserBase
{
    /// <summary>Tokens that must be consumed after a reported diagnostic before the next one is reported.</summary>
    public const int CascadeSuppressionTokens = 3;

    private readonly TokenBuffer _tokens;
    private readonly GrammarInfo _info;
    private readonly ushort _endOfInput;
    private readonly EventBuffer _events = new();
    private readonly List<Diagnostic> _diagnostics = new();
    private int _position;
    private int _consumedSinceDiagnostic = CascadeSuppressionTokens;
    private int _speculationDepth;
    private int _speculationFailures;

    /// <summary>Creates a parser over <paramref name="tokens"/>.</summary>
    protected ParserBase(TokenBuffer tokens, GrammarInfo info)
    {
        _tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
        _info = info ?? throw new ArgumentNullException(nameof(info));
        _endOfInput = info.EndOfInputKind;
        if (tokens.Count == 0 || tokens.KindOf(tokens.Count - 1) != _endOfInput)
            throw new ArgumentException("The token buffer must end with the end-of-input token.", nameof(tokens));
        _diagnostics.AddRange(tokens.Diagnostics);
    }

    /// <summary>The token buffer being parsed.</summary>
    protected TokenBuffer Tokens => _tokens;

    /// <summary>The grammar's names and kinds.</summary>
    protected GrammarInfo Info => _info;

    /// <summary>The event log written so far.</summary>
    public EventBuffer Events => _events;

    /// <summary>Lexer and parser diagnostics reported so far.</summary>
    public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics;

    /// <summary>Index of the current token.</summary>
    protected int Position => _position;

    /// <summary>The kind of the current token (the end-of-input kind once everything is consumed).</summary>
    protected ushort Current
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _position < _tokens.Count ? _tokens.KindOf(_position) : _endOfInput;
    }

    /// <summary>Index of the current token, clamped to the end-of-input token.</summary>
    private int CurrentIndex => Math.Min(_position, _tokens.Count - 1);

    /// <summary>The current token, assembled from the token buffer.</summary>
    protected Token CurrentToken => _tokens[CurrentIndex];

    /// <summary>Flags of the current token.</summary>
    protected TokenFlags CurrentFlags => _tokens.FlagsOf(CurrentIndex);

    /// <summary>True once the end-of-input token is current or consumed.</summary>
    protected bool AtEnd => Current == _endOfInput;

    /// <summary>Kind of the token <paramref name="k"/> positions ahead; <c>Peek(0)</c> is <see cref="Current"/>.</summary>
    protected ushort Peek(int k)
    {
        int index = _position + k;
        return index < _tokens.Count ? _tokens.KindOf(index) : _endOfInput;
    }

    /// <summary>True when the current token is of <paramref name="kind"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected bool At(ushort kind) => Current == kind;

    /// <summary>True when the current token's kind is in <paramref name="set"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected bool AtAny(in TokenSet set) => set.Contains(Current);

    /// <summary>True when the current token is a contextual keyword with <paramref name="text"/>.</summary>
    protected bool AtContextual(ushort identifierKind, string text)
    {
        if (Current != identifierKind)
            return false;
        return _tokens.TextOf(CurrentIndex).SequenceEqual(text.AsSpan());
    }

    /// <summary>Emits a token event for the current token and advances. Does nothing once everything is consumed.</summary>
    protected void Bump()
    {
        if (_position >= _tokens.Count)
            return;
        _events.Token(_tokens.KindOf(_position), _position);
        _position++;
        if (_consumedSinceDiagnostic < CascadeSuppressionTokens)
            _consumedSinceDiagnostic++;
    }

    /// <summary>
    /// Consumes a token of <paramref name="kind"/>. Otherwise repairs (section 10): deletes one
    /// unexpected token when the next one is <paramref name="kind"/>, else reports and inserts a
    /// zero-width missing token without consuming anything.
    /// </summary>
    /// <param name="kind">The expected token kind.</param>
    /// <param name="recovery">Tokens that may follow; they are never skipped.</param>
    /// <returns>True when a real token of <paramref name="kind"/> was consumed.</returns>
    protected bool Expect(ushort kind, in TokenSet recovery) => Expect(kind, recovery, TokenSet.Empty);

    /// <summary>
    /// Like <see cref="Expect(ushort, in TokenSet)"/>, knowing <paramref name="next"/>: the tokens
    /// that can come right after <paramref name="kind"/> in the same rule. When the current token
    /// is one of them, <paramref name="kind"/> is missing rather than the current token being
    /// extra, so single-token deletion is skipped: <c>fn (a)</c> misses a name, it does not have
    /// a stray <c>(</c>.
    /// </summary>
    protected bool Expect(ushort kind, in TokenSet recovery, in TokenSet next)
    {
        if (Current == kind)
        {
            Bump();
            return true;
        }

        // 1. Single-token deletion: the token after the current one is the expected one. When the
        // current token could itself come right after the expected one, deleting it is only right
        // if the token after the expected one fits too: "let x x = 1" deletes the second x
        // ('1' fits after '='), "fn (a: int)" inserts the name (':' does not fit after it).
        // A closing bracket that an enclosing rule is waiting for is never deleted: in
        // "{ 1 };" the '}' closes the block, it is not an extra token before ';'.
        if (Peek(1) == kind && Current != _endOfInput
            && (!next.Contains(Current) || next.Contains(Peek(2)))
            && !(IsClosingBracket(Current) && recovery.Contains(Current)))
        {
            Marker error = Start();
            Report(DiagnosticIds.UnexpectedToken, DescribeCurrent());
            Bump();
            Complete(error, GrammarInfo.ErrorNodeKind);
            Bump();
            return true;
        }

        // End of input is never missing: everything left over is unexpected. Report once, put
        // the rest into one error node, and consume the end-of-input token.
        if (kind == _endOfInput)
        {
            ReportExpected(_info.TokenDisplayName(kind));
            Marker rest = Start();
            while (Current != _endOfInput)
                Bump();
            Complete(rest, GrammarInfo.ErrorNodeKind);
            Bump();
            return false;
        }

        // 2./3. Single-token insertion: report and emit a missing token. Whether or not the
        // current token can follow (it is in recovery), nothing is consumed here; the enclosing
        // rule's next Expect or loop resynchronises.
        ReportAt(MissingSpan(), DiagnosticIds.Expected, [_info.TokenDisplayName(kind), DescribeCurrent()]);
        _events.Missing(kind);
        return false;
    }

    /// <summary>Like <see cref="Expect(ushort, in TokenSet)"/> for a contextual keyword, which keeps the identifier kind.</summary>
    protected bool ExpectContextual(ushort identifierKind, string text, in TokenSet recovery)
    {
        if (AtContextual(identifierKind, text))
        {
            Bump();
            return true;
        }
        ReportExpected("'" + text + "'");
        _events.Missing(identifierKind);
        return false;
    }

    /// <summary>Opens a node.</summary>
    protected Marker Start() => _events.Start();

    /// <summary>Completes a node.</summary>
    protected CompletedMarker Complete(Marker marker, ushort kind) => _events.Complete(marker, kind);

    /// <summary>Opens a node that wraps an already completed one (Pratt left operands, left recursion).</summary>
    protected Marker Precede(CompletedMarker completed) => _events.Precede(completed);

    /// <summary>Abandons a node; its children attach to the enclosing node.</summary>
    protected void Abandon(Marker marker) => _events.Abandon(marker);

    /// <summary>
    /// Reports diagnostic <paramref name="id"/> at the current token, unless suppressed: during
    /// speculation, within <see cref="CascadeSuppressionTokens"/> tokens of the previous
    /// diagnostic, or at a token the lexer already reported as unrecognised.
    /// </summary>
    /// <returns>True when the diagnostic was recorded.</returns>
    protected bool Report(string id, params object?[] args) => ReportAt(null, id, args);

    private bool ReportAt(TextSpan? at, string id, object?[] args)
    {
        if (_speculationDepth > 0)
        {
            _speculationFailures++;
            return false;
        }
        if (_consumedSinceDiagnostic < CascadeSuppressionTokens)
            return false;
        _consumedSinceDiagnostic = 0;
        if ((CurrentFlags & TokenFlags.Error) != 0)
            return false; // already reported by the lexer

        _diagnostics.Add(DiagnosticMessages.Create(id, at ?? CurrentSpan(), args));
        _events.Error(_diagnostics.Count - 1);
        return true;
    }

    /// <summary>Reports “expected <paramref name="expected"/>, found …” (AL1002).</summary>
    protected bool ReportExpected(string expected) => Report(DiagnosticIds.Expected, expected, DescribeCurrent());

    // Where a missing token is reported: at the current token, or, when a line break separates
    // it from the previous token, right after the previous token. "let x = 1⏎let y" points at the
    // end of the first line, where the ';' belongs, not at the next line's 'let'.
    private TextSpan MissingSpan()
    {
        int index = CurrentIndex;
        if (index == 0)
            return CurrentSpan();
        int previousEnd = _tokens.StartOf(index - 1) + _tokens.LengthOf(index - 1);
        int start = _tokens.StartOf(index);
        if (_tokens.Source.AsSpan(previousEnd, start - previousEnd).IndexOf('\n') < 0)
            return CurrentSpan();
        return new TextSpan(previousEnd, 0);
    }

    /// <summary>
    /// Reports AL1002 listing the display names of <paramref name="expected"/>, collapsing to
    /// <paramref name="label"/> when there are more than five alternatives.
    /// </summary>
    protected bool ReportExpected(in TokenSet expected, string? label = null)
    {
        ushort[] kinds = expected.ToArray();
        if (kinds.Length == 0 || (kinds.Length > 5 && label != null))
            return ReportExpected(label ?? "something else");
        var names = new string[kinds.Length];
        for (int i = 0; i < kinds.Length; i++)
            names[i] = _info.TokenDisplayName(kinds[i]);
        return ReportExpected(JoinAlternatives(names));
    }

    /// <summary>
    /// Skips tokens into an error node until the current token is in <paramref name="recovery"/>
    /// or is the end of input. Bracket pairs from <see cref="GrammarInfo.BracketPairs"/> are
    /// skipped as units. With <paramref name="forceProgress"/>, at least one token is skipped
    /// even when the current token is already in the recovery set.
    /// </summary>
    /// <returns>True when at least one token was skipped.</returns>
    protected bool SkipUntil(in TokenSet recovery, bool forceProgress = false)
    {
        if (AtEnd || (!forceProgress && AtAny(recovery)))
            return false;
        Marker error = Start();
        do
        {
            SkipOneBalanced();
        }
        while (!AtEnd && !AtAny(recovery));
        Complete(error, GrammarInfo.ErrorNodeKind);
        return true;
    }

    /// <summary>
    /// Runs <paramref name="parse"/> speculatively with diagnostics disabled. Returns true when it
    /// reported no error. On failure, or when <paramref name="rewindOnSuccess"/> is set (predicates),
    /// the token position and event log are restored.
    /// </summary>
    protected bool Speculate<TParser>(Action<TParser> parse, bool rewindOnSuccess = false) where TParser : ParserBase
    {
        int position = _position;
        int checkpoint = _events.Checkpoint;
        int failures = _speculationFailures;
        int consumed = _consumedSinceDiagnostic;
        _speculationDepth++;
        try
        {
            parse((TParser)this);
        }
        finally
        {
            _speculationDepth--;
        }
        bool success = _speculationFailures == failures;
        _speculationFailures = failures;
        if (!success || rewindOnSuccess)
        {
            _position = position;
            _events.Rewind(checkpoint);
            _consumedSinceDiagnostic = consumed;
        }
        return success;
    }

    /// <summary>Builds the syntax tree from the events written so far.</summary>
    protected SyntaxTree BuildTree() =>
        new(TreeBuilder.Build(_events.Events, _tokens), _tokens, _diagnostics.ToArray(), _info);

    /// <summary>Describes the current token for messages: its display name and, for pattern tokens, its text.</summary>
    protected string DescribeCurrent()
    {
        ushort kind = Current;
        if (kind == _endOfInput)
            return "end of input";
        string name = _info.TokenDisplayName(kind);
        string text = _tokens.TextOf(CurrentIndex).ToString();
        return name == "'" + text + "'" ? name : $"{name} '{text}'";
    }

    private TextSpan CurrentSpan() => _tokens.SpanOf(CurrentIndex);

    private bool IsClosingBracket(ushort kind)
    {
        foreach (var (_, close) in _info.BracketPairs)
        {
            if (kind == close)
                return true;
        }
        return false;
    }

    private void SkipOneBalanced()
    {
        ReadOnlySpan<(ushort Open, ushort Close)> pairs = _info.BracketPairs;
        ushort kind = Current;
        foreach (var (open, close) in pairs)
        {
            if (kind != open)
                continue;
            int depth = 0;
            do
            {
                ushort k = Current;
                if (k == open) depth++;
                else if (k == close) depth--;
                Bump();
            }
            while (depth > 0 && !AtEnd);
            return;
        }
        Bump();
    }

    private static string JoinAlternatives(string[] names)
    {
        if (names.Length == 1)
            return names[0];
        var sb = new StringBuilder();
        for (int i = 0; i < names.Length; i++)
        {
            if (i > 0)
                sb.Append(i == names.Length - 1 ? " or " : ", ");
            sb.Append(names[i]);
        }
        return sb.ToString();
    }
}
