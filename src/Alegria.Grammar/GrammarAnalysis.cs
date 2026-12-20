using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Alegria.Grammar;

/// <summary>
/// The analysis passes of section 7: resolution, the left-recursion rewrite, nullable, FIRST and
/// FOLLOW, decision sets (conflicts), recovery sets, Pratt checks and label types. Problems are
/// collected in <see cref="Diagnostics"/>, never thrown. When <see cref="HasErrors"/> is true after
/// resolution, the later passes are skipped and the sets are not usable.
/// </summary>
public sealed class GrammarAnalysis
{
    private readonly Dictionary<string, RuleModel> _rules = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TokenModel> _tokens = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _ruleNullable = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TokenBitSet> _ruleFirst = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TokenBitSet> _ruleFollow = new(StringComparer.Ordinal);
    private readonly Dictionary<Expr, TokenBitSet> _firstCache = new(ReferenceComparer.Instance);
    private readonly Dictionary<Expr, TokenBitSet> _exprFollow = new(ReferenceComparer.Instance);
    private readonly List<string> _nodeKinds = new();
    private readonly List<GrammarDiagnostic> _diagnostics = new();
    private bool _fixpointDone;

    /// <summary>Analyses <paramref name="grammar"/>.</summary>
    public GrammarAnalysis(GrammarModel grammar)
    {
        Source = grammar ?? throw new ArgumentNullException(nameof(grammar));
        Grammar = grammar;
        foreach (TokenModel t in grammar.Lexer.Tokens)
        {
            _tokens[t.Name] = t;
            if (t.Kind == TokenKind.EndOfInput) EndOfInputToken = t;
            if (t.Kind == TokenKind.Error) ErrorToken = t;
            if (t.Keywords) KeywordsToken = t;
        }
        if (EndOfInputToken is null || ErrorToken is null)
        {
            Report(GrammarDiagnosticIds.MissingSpecialToken, GrammarSeverity.Error, null, SourceLocation.None,
                $"The token enum '{grammar.Lexer.EnumName}' needs one [EndOfInput] and one [ErrorToken] member.");
            return;
        }
        foreach (RuleModel r in grammar.Rules)
            _rules[r.Name] = r;
        if (!_rules.ContainsKey(grammar.StartRule))
            Report(GrammarDiagnosticIds.UnknownReference, GrammarSeverity.Error, null, SourceLocation.None,
                $"Unknown start rule '{grammar.StartRule}'.");
        foreach (RuleModel r in grammar.Rules)
            Resolve(r.Body, r.Name);
        if (HasErrors)
            return;

        Grammar = LeftRecursion.Rewrite(this, grammar);
        foreach (RuleModel r in Grammar.Rules)
            _rules[r.Name] = r;

        ComputeNullableAndFirst();
        ComputeFollow();
        ComputeNodeKinds();
        GrammarChecks.Run(this);
        _diagnostics.Sort((a, b) => a.Severity != b.Severity ? b.Severity.CompareTo(a.Severity) : string.CompareOrdinal(a.Id, b.Id));
    }

    /// <summary>All diagnostics, errors first, then by id.</summary>
    public IReadOnlyList<GrammarDiagnostic> Diagnostics => _diagnostics;

    /// <summary>True when <see cref="Diagnostics"/> contains an error.</summary>
    public bool HasErrors => _diagnostics.Exists(d => d.Severity == GrammarSeverity.Error);

    /// <summary>The grammar as lowered, before the left-recursion rewrite.</summary>
    public GrammarModel Source { get; }

    internal void Report(string id, GrammarSeverity severity, string? rule, SourceLocation loc, string message)
    {
        var d = new GrammarDiagnostic(id, severity, message, rule, loc);
        if (!_diagnostics.Contains(d)) _diagnostics.Add(d);
    }

    internal IEnumerable<string> RuleNames => _rules.Keys;

    internal bool HasRule(string name) => _rules.ContainsKey(name);

    /// <summary>
    /// What can follow <paramref name="e"/> where it occurs (union over all occurrences): the
    /// decision context of loops, options and nullable alternatives.
    /// </summary>
    public TokenBitSet FollowOf(Expr e) => _exprFollow.TryGetValue(e, out TokenBitSet? set) ? set : TokenBitSet.Empty;

    /// <summary>The kinds of <paramref name="set"/> as display names, for messages.</summary>
    public string Describe(TokenBitSet set)
    {
        var names = new List<string>();
        foreach (ushort k in set.ToArray())
        {
            string name = k.ToString();
            foreach (TokenModel t in Grammar.Lexer.Tokens)
                if (t.Value == k) { name = t.DisplayName; break; }
            names.Add(name);
        }
        return string.Join(", ", names);
    }

    /// <summary>The analysed grammar, after the left-recursion rewrite.</summary>
    public GrammarModel Grammar { get; }

    /// <summary>The end-of-input token.</summary>
    public TokenModel EndOfInputToken { get; } = null!;

    /// <summary>The error token.</summary>
    public TokenModel ErrorToken { get; } = null!;

    /// <summary>The token keywords are reclassified from, if any.</summary>
    public TokenModel? KeywordsToken { get; }

    /// <summary>
    /// Node kind names; kind <c>i + 1</c> is <c>NodeKinds[i]</c> and kind 0 is the error node.
    /// Order: rules in declaration order, each followed by the inline nodes of its body; a Pratt
    /// rule contributes its inline nodes, then _Rule_Prefix, _Rule_Postfix, _Rule_Binary, _Rule_Primary
    /// as far as it uses them. Duplicate names share one kind.
    /// </summary>
    public IReadOnlyList<string> NodeKinds => _nodeKinds;

    /// <summary>The rule named <paramref name="name"/>.</summary>
    public RuleModel Rule(string name) => _rules[name];

    /// <summary>The token named <paramref name="name"/>.</summary>
    public TokenModel Token(string name) => _tokens[name];

    /// <summary>The node kind of <paramref name="name"/> (1-based; 0 is the error node).</summary>
    public ushort NodeKind(string name)
    {
        int index = _nodeKinds.IndexOf(name);
        return index < 0 ? throw new KeyNotFoundException($"No node kind '{name}'.") : (ushort)(index + 1);
    }

    /// <summary>True when rule <paramref name="name"/> can match nothing.</summary>
    public bool IsRuleNullable(string name) => _ruleNullable[name];

    /// <summary>FIRST set of rule <paramref name="name"/>.</summary>
    public TokenBitSet RuleFirst(string name) => _ruleFirst[name];

    /// <summary>FOLLOW set of rule <paramref name="name"/>.</summary>
    public TokenBitSet RuleFollow(string name) =>
        _rules[name].Body is LeftRecursive lr ? _ruleFollow[name].Union(First(lr.Tail)) : _ruleFollow[name];

    /// <summary>
    /// What follows calls to rule <paramref name="name"/> from other places: FOLLOW without the
    /// tail of its own rewritten left recursion. Equal to <see cref="RuleFollow"/> otherwise.
    /// </summary>
    public TokenBitSet CallerFollow(string name) => _ruleFollow[name];

    /// <summary>
    /// The recovery anchors a call to rule <paramref name="name"/> adds: its <c>SyncAt</c> tokens.
    /// What can follow the call comes from the call site (the FIRST sets of the rest of the
    /// enclosing sequence, plus the caller's own recovery), not from the global FOLLOW set: global
    /// FOLLOW mixes in tokens that only follow the rule elsewhere (Calc: ')' after Expr inside
    /// parentheses), which makes recovery stop early in contexts where they cannot follow.
    /// </summary>
    public TokenBitSet CallRecovery(string name)
    {
        TokenBitSet set = TokenBitSet.Empty;
        foreach (string sync in _rules[name].SyncTokens)
            set = set.Union(TokenBitSet.Of(_tokens[sync].Value));
        return set;
    }

    /// <summary>True when <paramref name="e"/> can match nothing.</summary>
    public bool IsNullable(Expr e) => e switch
    {
        Seq s => AllNullable(s.Items, 0),
        Choice c => AnyNullable(c.Alternatives),
        TokenRef or Contextual or EndOfInput or External or Pratt => false,
        RuleRef r => _ruleNullable[r.Name],
        Repeat r => r.Minimum == 0 || IsNullable(r.Body),
        Optional or Separated or Predicate => true,
        Labeled l => IsNullable(l.Body),
        Try t => IsNullable(t.Body),
        InlineNode n => IsNullable(n.Body),
        LeftRecursive lr => IsNullable(lr.Seed),
        _ => throw new NotSupportedException(e.GetType().Name),
    };

    /// <summary>FIRST set of <paramref name="e"/>.</summary>
    public TokenBitSet First(Expr e)
    {
        if (!_fixpointDone)
            return ComputeFirst(e);
        if (!_firstCache.TryGetValue(e, out TokenBitSet? set))
            _firstCache[e] = set = ComputeFirst(e);
        return set;
    }

    /// <summary>FIRST of <c>items[start..]</c>: the union up to and including the first non-nullable item.</summary>
    public TokenBitSet FirstOfRest(EquatableArray<Expr> items, int start)
    {
        TokenBitSet set = TokenBitSet.Empty;
        for (int i = start; i < items.Count; i++)
        {
            set = set.Union(First(items[i]));
            if (!IsNullable(items[i])) break;
        }
        return set;
    }

    /// <summary>True when <c>items[start..]</c> can all match nothing.</summary>
    public bool AllNullable(EquatableArray<Expr> items, int start)
    {
        for (int i = start; i < items.Count; i++)
            if (!IsNullable(items[i])) return false;
        return true;
    }

    private bool AnyNullable(EquatableArray<Expr> items)
    {
        foreach (Expr e in items) if (IsNullable(e)) return true;
        return false;
    }

    private TokenBitSet ComputeFirst(Expr e)
    {
        switch (e)
        {
            case Seq s:
                return FirstOfRest(s.Items, 0);
            case Choice c:
            {
                TokenBitSet set = TokenBitSet.Empty;
                foreach (Expr a in c.Alternatives) set = set.Union(First(a));
                return set;
            }
            case TokenRef t:
                return TokenBitSet.Of(_tokens[t.Name].Value);
            case RuleRef r:
                return _ruleFirst[r.Name];
            case Repeat r:
                return First(r.Body);
            case Optional o:
                return First(o.Body);
            case Separated s:
                return First(s.Element);
            case Labeled l:
                return First(l.Body);
            case Try t:
                return First(t.Body);
            case Predicate:
                return TokenBitSet.Empty;
            case Pratt p:
            {
                TokenBitSet set = First(p.Primary);
                foreach (PrattOperator op in p.Operators)
                    if (op.Kind == PrattOperatorKind.Prefix)
                        foreach (string tok in op.Tokens) set = set.Union(TokenBitSet.Of(_tokens[tok].Value));
                return set;
            }
            case InlineNode n:
                return First(n.Body);
            case LeftRecursive lr:
                return First(lr.Seed);
            case Contextual:
                return KeywordsToken is null ? TokenBitSet.Empty : TokenBitSet.Of(KeywordsToken.Value);
            case EndOfInput:
                return TokenBitSet.Of(EndOfInputToken.Value);
            case External x:
            {
                TokenBitSet set = TokenBitSet.Empty;
                foreach (string tok in x.First) set = set.Union(TokenBitSet.Of(_tokens[tok].Value));
                return set;
            }
            default:
                throw new NotSupportedException(e.GetType().Name);
        }
    }

    private void Resolve(Expr e, string rule)
    {
        switch (e)
        {
            case TokenRef t:
                ResolveToken(t.Name, rule, e.Loc);
                break;
            case RuleRef r when !_rules.ContainsKey(r.Name):
                Report(GrammarDiagnosticIds.UnknownReference, GrammarSeverity.Error, rule, e.Loc,
                    $"Rule '{rule}' references unknown rule '{r.Name}'.");
                break;
            case Contextual when KeywordsToken is null:
                Report(GrammarDiagnosticIds.KeywordsToken, GrammarSeverity.Error, rule, e.Loc,
                    $"Rule '{rule}' uses Contextual(...), but no token has Keywords = true.");
                break;
            case Pratt p:
                foreach (PrattOperator op in p.Operators)
                    foreach (string tok in op.Tokens)
                        ResolveToken(tok, rule, e.Loc);
                break;
            case External x:
                foreach (string tok in x.First)
                    ResolveToken(tok, rule, e.Loc);
                break;
        }
        foreach (Expr child in Children(e))
            Resolve(child, rule);
    }

    private void ResolveToken(string name, string rule, SourceLocation loc)
    {
        if (!_tokens.ContainsKey(name))
            Report(GrammarDiagnosticIds.UnknownReference, GrammarSeverity.Error, rule, loc,
                $"Rule '{rule}' references unknown token '{name}'.");
    }

    private void ComputeNullableAndFirst()
    {
        foreach (RuleModel r in Grammar.Rules)
        {
            _ruleNullable[r.Name] = false;
            _ruleFirst[r.Name] = TokenBitSet.Empty;
        }
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (RuleModel r in Grammar.Rules)
            {
                bool nullable = IsNullable(r.Body);
                TokenBitSet first = ComputeFirst(r.Body);
                if (nullable != _ruleNullable[r.Name] || !first.Equals(_ruleFirst[r.Name]))
                {
                    _ruleNullable[r.Name] = nullable;
                    _ruleFirst[r.Name] = first;
                    changed = true;
                }
            }
        }
        _fixpointDone = true;
    }

    private void ComputeFollow()
    {
        foreach (RuleModel r in Grammar.Rules)
            _ruleFollow[r.Name] = TokenBitSet.Empty;
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (RuleModel r in Grammar.Rules)
                changed |= Follow(r.Body, _ruleFollow[r.Name]);
        }
    }

    // Propagates "what can follow e" into the FOLLOW sets of the rules e calls. Returns true on change.
    private bool Follow(Expr e, TokenBitSet after)
    {
        _exprFollow[e] = _exprFollow.TryGetValue(e, out TokenBitSet? seen) ? seen.Union(after) : after;
        switch (e)
        {
            case RuleRef r:
            {
                TokenBitSet updated = _ruleFollow[r.Name].Union(after);
                if (updated.Equals(_ruleFollow[r.Name])) return false;
                _ruleFollow[r.Name] = updated;
                return true;
            }
            case Seq s:
            {
                bool changed = false;
                TokenBitSet next = after;
                for (int i = s.Items.Count - 1; i >= 0; i--)
                {
                    changed |= Follow(s.Items[i], next);
                    next = IsNullable(s.Items[i]) ? First(s.Items[i]).Union(next) : First(s.Items[i]);
                }
                return changed;
            }
            case Choice c:
            {
                bool changed = false;
                foreach (Expr a in c.Alternatives) changed |= Follow(a, after);
                return changed;
            }
            case Repeat r:
                return Follow(r.Body, after.Union(First(r.Body)));
            case Optional o:
                return Follow(o.Body, after);
            case Separated s:
            {
                TokenBitSet afterSeparator = First(s.Element);
                if (s.AllowTrailing) afterSeparator = afterSeparator.Union(after);
                bool changed = Follow(s.Element, after.Union(First(s.Separator)));
                changed |= Follow(s.Separator, afterSeparator);
                return changed;
            }
            case Labeled l:
                return Follow(l.Body, after);
            case Try t:
                return Follow(t.Body, after);
            case Predicate p:
                return Follow(p.Body, after);
            case InlineNode n:
                return Follow(n.Body, after);
            case LeftRecursive lr:
            {
                // The rule's own tail follows the seed and every tail; it is not added to the
                // rule's FOLLOW here, so CallerFollow keeps only what callers contribute.
                TokenBitSet loop = after.Union(First(lr.Tail));
                return Follow(lr.Seed, loop) | Follow(lr.Tail, loop);
            }
            case Pratt p:
            {
                TokenBitSet operators = TokenBitSet.Empty;
                foreach (PrattOperator op in p.Operators)
                    if (op.Kind != PrattOperatorKind.Prefix)
                        foreach (string tok in op.Tokens) operators = operators.Union(TokenBitSet.Of(_tokens[tok].Value));
                return Follow(p.Primary, after.Union(operators));
            }
            default:
                return false;
        }
    }

    private void ComputeNodeKinds()
    {
        foreach (RuleModel r in Grammar.Rules)
        {
            if (!r.ProducesNoNode) AddKind(r.Name);
            CollectInlineKinds(r.Body);
            if (r.Body is Pratt p)
            {
                bool prefix = false, postfix = false, infix = false;
                foreach (PrattOperator op in p.Operators)
                {
                    prefix |= op.Kind == PrattOperatorKind.Prefix;
                    postfix |= op.Kind == PrattOperatorKind.Postfix;
                    infix |= op.Kind is PrattOperatorKind.InfixLeft or PrattOperatorKind.InfixRight;
                }
                if (prefix) AddKind(PrattNodeKinds.Prefix(r.Name));
                if (postfix) AddKind(PrattNodeKinds.Postfix(r.Name));
                if (infix) AddKind(PrattNodeKinds.Binary(r.Name));
                bool primary = false;
                foreach (Expr alt in PrattAlternatives(p))
                    primary |= Unlabel(alt) is not InlineNode;
                if (primary) AddKind(PrattNodeKinds.Primary(r.Name));
            }
        }
    }

    /// <summary>The alternatives of a Pratt primary (one when it is not a choice).</summary>
    public static EquatableArray<Expr> PrattAlternatives(Pratt p) =>
        p.Primary is Choice c ? c.Alternatives : EquatableArray.Create(p.Primary);

    /// <summary>Strips <see cref="Labeled"/> wrappers.</summary>
    public static Expr Unlabel(Expr e)
    {
        while (e is Labeled l) e = l.Body;
        return e;
    }

    private void CollectInlineKinds(Expr e)
    {
        if (e is InlineNode n) AddKind(n.Kind);
        foreach (Expr child in Children(e)) CollectInlineKinds(child);
    }

    private void AddKind(string name)
    {
        if (!_nodeKinds.Contains(name)) _nodeKinds.Add(name);
    }

    /// <summary>The direct sub-expressions of <paramref name="e"/>.</summary>
    public static IEnumerable<Expr> Children(Expr e)
    {
        switch (e)
        {
            case Seq s: foreach (Expr x in s.Items) yield return x; break;
            case Choice c: foreach (Expr x in c.Alternatives) yield return x; break;
            case Repeat r: yield return r.Body; break;
            case Optional o: yield return o.Body; break;
            case Separated s: yield return s.Element; yield return s.Separator; break;
            case Labeled l: yield return l.Body; break;
            case Try t: yield return t.Body; break;
            case Predicate p: yield return p.Body; break;
            case Pratt p: yield return p.Primary; break;
            case LeftRecursive lr: yield return lr.Seed; yield return lr.Tail; break;
            case InlineNode n: yield return n.Body; break;
        }
    }

    /// <summary>Compares expressions by reference (IR records compare by value).</summary>
    public static IEqualityComparer<Expr> ByReference => ReferenceComparer.Instance;

    private sealed class ReferenceComparer : IEqualityComparer<Expr>
    {
        public static readonly ReferenceComparer Instance = new();
        public bool Equals(Expr? x, Expr? y) => ReferenceEquals(x, y);
        public int GetHashCode(Expr obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
