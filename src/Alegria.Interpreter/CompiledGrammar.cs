using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Alegria.Grammar;

namespace Alegria.Interpreter;

/// <summary>The analysed grammar with every set converted to runtime <see cref="TokenSet"/>s, built once.</summary>
internal sealed class CompiledGrammar
{
    private readonly Dictionary<string, ushort> _tokenKinds = new(StringComparer.Ordinal);
    private readonly Dictionary<Expr, TokenSet> _first = new(ReferenceComparer.Instance);
    private readonly Dictionary<Expr, TokenSet> _follow = new(ReferenceComparer.Instance);
    private readonly Dictionary<Expr, TokenSet[]> _restFirst = new(ReferenceComparer.Instance);
    private readonly Dictionary<Expr, string> _bodyLabels = new(ReferenceComparer.Instance);

    public CompiledGrammar(GrammarAnalysis analysis)
    {
        Analysis = analysis;
        foreach (TokenModel t in analysis.Grammar.Lexer.Tokens)
            _tokenKinds[t.Name] = t.Value;
        Info = new InterpretedGrammarInfo(analysis);
        KeywordsTokenKind = analysis.KeywordsToken?.Value ?? 0;

        foreach (RuleModel r in analysis.Grammar.Rules)
        {
            ushort kind = r.ProducesNoNode ? (ushort)0 : analysis.NodeKind(r.Name);
            CompiledPratt? pratt = r.Body is Pratt p ? new CompiledPratt(r.Name, p, this) : null;
            Rules[r.Name] = new CompiledRule(r, kind, ToTokenSet(analysis.CallRecovery(r.Name)), pratt);
            if (r.Label != null)
                _bodyLabels[r.Body] = r.Label;
        }
        StartRule = Rules[analysis.Grammar.StartRule];
    }

    public GrammarAnalysis Analysis { get; }

    public GrammarInfo Info { get; }

    public Dictionary<string, CompiledRule> Rules { get; } = new(StringComparer.Ordinal);

    public CompiledRule StartRule { get; }

    public ushort KeywordsTokenKind { get; }

    public ushort TokenKind(string name) => _tokenKinds[name];

    public ushort NodeKind(string name) => Analysis.NodeKind(name);

    public TokenSet First(Expr e)
    {
        if (!_first.TryGetValue(e, out TokenSet set))
            _first[e] = set = ToTokenSet(Analysis.First(e));
        return set;
    }

    /// <summary>The tokens that can follow <paramref name="e"/> in the grammar (its FOLLOW set).</summary>
    public TokenSet Follow(Expr e)
    {
        if (!_follow.TryGetValue(e, out TokenSet set))
            _follow[e] = set = ToTokenSet(Analysis.FollowOf(e));
        return set;
    }

    /// <summary>For each element i of <paramref name="seq"/>: the union of FIRST of every later element.</summary>
    public TokenSet[] RestFirst(Seq seq)
    {
        if (_restFirst.TryGetValue(seq, out TokenSet[]? rest))
            return rest;
        rest = new TokenSet[seq.Items.Count];
        TokenSet acc = TokenSet.Empty;
        for (int i = seq.Items.Count - 1; i >= 0; i--)
        {
            rest[i] = acc;
            acc |= First(seq.Items[i]);
        }
        _restFirst[seq] = rest;
        return rest;
    }

    /// <summary>The label used in “expected …” for <paramref name="e"/>: a called rule's label, or the label of the rule whose body it is.</summary>
    public string? LabelOf(Expr e, string? innermost)
    {
        while (true)
        {
            if (_bodyLabels.TryGetValue(e, out string? label)) return label;
            switch (e)
            {
                case RuleRef r: return Rules[r.Name].Model.Label;
                case Labeled l: e = l.Body; continue;
                default: return null;
            }
        }
    }

    public static TokenSet ToTokenSet(TokenBitSet set) => TokenSet.Of(set.ToArray());

    private sealed class ReferenceComparer : IEqualityComparer<Expr>
    {
        public static readonly ReferenceComparer Instance = new();
        public bool Equals(Expr? x, Expr? y) => ReferenceEquals(x, y);
        public int GetHashCode(Expr obj) => RuntimeHelpers.GetHashCode(obj);
    }
}

internal sealed record CompiledRule(RuleModel Model, ushort Kind, TokenSet CallRecovery, CompiledPratt? Pratt);

internal sealed class CompiledPratt
{
    public CompiledPratt(string rule, Pratt pratt, CompiledGrammar grammar)
    {
        Alternatives = GrammarAnalysis.PrattAlternatives(pratt);
        foreach (PrattOperator op in pratt.Operators)
        {
            foreach (string token in op.Tokens)
            {
                ushort kind = grammar.TokenKind(token);
                switch (op.Kind)
                {
                    case PrattOperatorKind.Prefix:
                        Prefix.TryAdd(kind, op.Power);
                        break;
                    case PrattOperatorKind.Postfix:
                        Operators.TryAdd(kind, (op.Power, -1, true));
                        break;
                    case PrattOperatorKind.InfixLeft:
                        Operators.TryAdd(kind, (op.Power, op.Power + 1, false));
                        break;
                    case PrattOperatorKind.InfixRight:
                        Operators.TryAdd(kind, (op.Power, op.Power, false));
                        break;
                }
            }
        }
        PrefixKind = KindOrZero(grammar, PrattNodeKinds.Prefix(rule));
        PostfixKind = KindOrZero(grammar, PrattNodeKinds.Postfix(rule));
        BinaryKind = KindOrZero(grammar, PrattNodeKinds.Binary(rule));
        PrimaryKind = KindOrZero(grammar, PrattNodeKinds.Primary(rule));
    }

    public EquatableArray<Expr> Alternatives { get; }

    public Dictionary<ushort, int> Prefix { get; } = new();

    public Dictionary<ushort, (int LeftPower, int RightPower, bool IsPostfix)> Operators { get; } = new();

    public ushort PrefixKind { get; }

    public ushort PostfixKind { get; }

    public ushort BinaryKind { get; }

    public ushort PrimaryKind { get; }

    private static ushort KindOrZero(CompiledGrammar grammar, string name)
    {
        int index = -1;
        for (int i = 0; i < grammar.Analysis.NodeKinds.Count; i++)
            if (grammar.Analysis.NodeKinds[i] == name) { index = i; break; }
        return index < 0 ? (ushort)0 : (ushort)(index + 1);
    }
}

/// <summary>Kind names and display names taken from the IR.</summary>
internal sealed class InterpretedGrammarInfo : GrammarInfo
{
    private readonly Dictionary<ushort, TokenModel> _tokens = new();
    private readonly IReadOnlyList<string> _nodeKinds;
    private readonly (ushort Open, ushort Close)[] _brackets;

    public InterpretedGrammarInfo(GrammarAnalysis analysis)
    {
        foreach (TokenModel t in analysis.Grammar.Lexer.Tokens)
            _tokens[t.Value] = t;
        _nodeKinds = analysis.NodeKinds;
        EndOfInputKind = analysis.EndOfInputToken.Value;
        ErrorTokenKind = analysis.ErrorToken.Value;
        var brackets = new List<(ushort, ushort)>();
        foreach (BracketModel b in analysis.Grammar.Lexer.Brackets)
            brackets.Add((analysis.Token(b.Open).Value, analysis.Token(b.Close).Value));
        _brackets = brackets.ToArray();
    }

    public override ushort EndOfInputKind { get; }

    public override ushort ErrorTokenKind { get; }

    public override string TokenKindName(ushort kind) => _tokens.TryGetValue(kind, out TokenModel? t) ? t.Name : kind.ToString();

    public override string TokenDisplayName(ushort kind) => _tokens.TryGetValue(kind, out TokenModel? t) ? t.DisplayName : kind.ToString();

    public override string NodeKindName(ushort kind) =>
        kind == ErrorNodeKind ? "Error" : kind <= _nodeKinds.Count ? _nodeKinds[kind - 1] : kind.ToString();

    public override ReadOnlySpan<(ushort Open, ushort Close)> BracketPairs => _brackets;
}
