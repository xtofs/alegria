using System;
using System.Collections.Generic;
using System.Linq;
using Alegria.Grammar;
using IR = Alegria.Grammar;

namespace Alegria.Interpreter;

/// <summary>
/// Walks the IR with the same <see cref="ParserBase"/> API, decision sets and recovery sets the
/// generated parser uses (sections 9 and 10). The lowering rules implemented here are the
/// contract the generator must follow:
/// <list type="bullet">
/// <item>Rule: <c>Start</c>, body, <c>Complete</c> (no node for hidden and Pratt rules).</item>
/// <item>Rule call: recovery = caller recovery ∪ SyncAt(rule); the caller's recovery already
/// holds what follows the call (local follow, see architecture section 10).</item>
/// <item>Left recursion (rewritten): seed in the rule's node, then a <c>Precede</c> loop over the tail.</item>
/// <item>Seq: element i gets recovery ∪ FIRST of every later element.</item>
/// <item>Choice: first alternative whose FIRST contains the current token; else a nullable
/// alternative; else report “expected …” and skip to the recovery set.</item>
/// <item>Repeat: loop while at FIRST(body); stop at end of input or a recovery token; otherwise
/// report once and skip to FIRST(body) ∪ recovery, consuming at least one token.</item>
/// <item>Pratt: prefix/primary dispatch, then a loop over infix and postfix operators with
/// <c>Precede</c>; left infix binds (p, p+1), right infix (p, p).</item>
/// </list>
/// </summary>
internal sealed class InterpretedParser : ParserBase
{
    private readonly CompiledGrammar _grammar;
    private readonly List<string?> _labels = new();

    public InterpretedParser(TokenBuffer tokens, CompiledGrammar grammar) : base(tokens, grammar.Info)
    {
        _grammar = grammar;
    }

    public SyntaxTree Run()
    {
        ParseRule(_grammar.StartRule, TokenSet.Empty);
        return BuildTree();
    }

    private void ParseRule(CompiledRule rule, in TokenSet recovery)
    {
        _labels.Add(rule.Model.Label);
        if (rule.Model.Body is Pratt)
        {
            ParsePratt(rule, 0, recovery);
        }
        else if (rule.Model.Body is LeftRecursive lr)
        {
            ParseLeftRecursive(rule, lr, recovery);
        }
        else if (rule.Model.ProducesNoNode)
        {
            Parse(rule.Model.Body, recovery);
        }
        else
        {
            Marker m = Start();
            Parse(rule.Model.Body, recovery);
            Complete(m, rule.Kind);
        }
        _labels.RemoveAt(_labels.Count - 1);
    }

    private void Parse(Expr e, in TokenSet recovery)
    {
        switch (e)
        {
            case TokenRef t:
                Expect(_grammar.TokenKind(t.Name), recovery);
                break;
            case IR.EndOfInput:
                Expect(Info.EndOfInputKind, recovery);
                break;
            case RuleRef r:
            {
                CompiledRule rule = _grammar.Rules[r.Name];
                ParseRule(rule, recovery | rule.CallRecovery);
                break;
            }
            case Seq s:
            {
                TokenSet[] rest = _grammar.RestFirst(s);
                for (int i = 0; i < s.Items.Count; i++)
                {
                    // A token knows what comes right after it, so Expect can tell a missing token
                    // from an extra one (section 10, step 2).
                    if (GrammarAnalysis.Unlabel(s.Items[i]) is TokenRef t)
                        Expect(_grammar.TokenKind(t.Name), recovery | rest[i], rest[i]);
                    else
                        Parse(s.Items[i], recovery | rest[i]);
                }
                break;
            }
            case Choice c:
                ParseChoice(c, recovery);
                break;
            case Repeat r:
                ParseRepeat(r, recovery);
                break;
            case IR.Optional o:
                if (AtAny(_grammar.First(o.Body)))
                    Parse(o.Body, recovery);
                break;
            case Separated s:
                ParseSeparated(s, recovery);
                break;
            case Labeled l:
                Parse(l.Body, recovery);
                break;
            case InlineNode n:
            {
                Marker m = Start();
                Parse(n.Body, recovery);
                Complete(m, _grammar.NodeKind(n.Kind));
                break;
            }
            case Try t:
            {
                if (!TrySpeculate(t.Body, recovery))
                    Parse(t.Body, recovery);
                break;
            }
            case Predicate p:
                // A failed Lookahead expects its body; a failed Not found something it rules out.
                if (!EvaluatePredicate(p, recovery))
                {
                    if (p.Negated) Report(DiagnosticIds.UnexpectedToken, DescribeCurrent());
                    else ReportExpected(_grammar.First(p.Body), CurrentLabel());
                }
                break;
            case Contextual c:
                ExpectContextual(_grammar.KeywordsTokenKind, c.Text, recovery);
                break;
            case Pratt:
                throw new InvalidOperationException("A Pratt expression must be the whole body of a rule.");
            case LeftRecursive:
                throw new InvalidOperationException("A rewritten left recursion must be the whole body of a rule.");
            case IR.External:
                throw new NotSupportedException("The interpreter does not run External(...) rules yet.");
            default:
                throw new NotSupportedException(e.GetType().Name);
        }
    }

    // A => A + tail | seed: the seed inside A's node, then, while at FIRST(tail), wrap what was
    // parsed so far in a new A node (Precede) and parse the tail into it.
    private void ParseLeftRecursive(CompiledRule rule, LeftRecursive lr, in TokenSet recovery)
    {
        TokenSet tailFirst = _grammar.First(lr.Tail);
        TokenSet loop = recovery | tailFirst;
        Marker start = Start();
        Parse(lr.Seed, loop);
        CompletedMarker done = Complete(start, rule.Kind);
        while (AtAny(tailFirst))
        {
            int before = Position;
            Marker outer = Precede(done);
            Parse(lr.Tail, loop);
            done = Complete(outer, rule.Kind);
            if (Position == before) break; // no progress: guard against looping on errors
        }
    }

    private void ParseChoice(Choice c, in TokenSet recovery)
    {
        foreach (Expr alternative in c.Alternatives)
        {
            if (!AtAny(_grammar.First(alternative)))
                continue;
            if (GuardedBySpeculation(alternative, recovery, out bool parsed))
            {
                if (parsed) return;
                continue;
            }
            Parse(alternative, recovery);
            return;
        }
        foreach (Expr alternative in c.Alternatives)
        {
            if (_grammar.Analysis.IsNullable(alternative))
            {
                Parse(alternative, recovery);
                return;
            }
        }
        ReportExpectedFor(c);
        SkipUntil(recovery);
    }

    // Alternatives wrapped in Try, or starting with a predicate, are decided by speculation.
    private bool GuardedBySpeculation(Expr alternative, in TokenSet recovery, out bool parsed)
    {
        parsed = false;
        Expr inner = GrammarAnalysis.Unlabel(alternative);
        if (inner is Try t)
        {
            parsed = TrySpeculate(t.Body, recovery);
            return true;
        }
        Expr first = inner is Seq s && s.Items.Count > 0 ? s.Items[0] : inner;
        if (first is Predicate p)
        {
            if (EvaluatePredicate(p, recovery))
            {
                Parse(alternative, recovery);
                parsed = true;
            }
            return true;
        }
        return false;
    }

    private bool TrySpeculate(Expr body, in TokenSet recovery)
    {
        TokenSet rec = recovery;
        return Speculate<InterpretedParser>(p => p.Parse(body, rec));
    }

    private bool EvaluatePredicate(Predicate p, in TokenSet recovery)
    {
        TokenSet rec = recovery;
        bool matched = Speculate<InterpretedParser>(parser => parser.Parse(p.Body, rec), rewindOnSuccess: true);
        return matched != p.Negated;
    }

    private void ParseRepeat(Repeat r, in TokenSet recovery)
    {
        TokenSet first = _grammar.First(r.Body);
        TokenSet bodyRecovery = recovery | first;
        if (r.Minimum > 0)
            Parse(r.Body, bodyRecovery);
        while (true)
        {
            if (AtAny(first))
            {
                int before = Position;
                Parse(r.Body, bodyRecovery);
                if (Position == before) break; // no progress: guard against looping on errors
                continue;
            }
            if (AtEnd || AtAny(recovery))
                break;
            ReportExpectedFor(r.Body);
            SkipUntil(bodyRecovery, forceProgress: true);
        }
    }

    private void ParseSeparated(Separated s, in TokenSet recovery)
    {
        TokenSet elementFirst = _grammar.First(s.Element);
        TokenSet separatorFirst = _grammar.First(s.Separator);
        TokenSet listRecovery = recovery | elementFirst | separatorFirst;
        if (!AtAny(elementFirst))
        {
            // Garbage where the list starts (Json: '{ a: 1 }'): skip it, as Repeat does, unless
            // what follows the list is already here.
            if (AtEnd || AtAny(recovery) || AtAny(separatorFirst))
                return;
            ReportExpectedFor(s.Element);
            SkipUntil(listRecovery, forceProgress: true);
            if (!AtAny(elementFirst))
                return;
        }
        Parse(s.Element, recovery | separatorFirst);
        while (true)
        {
            int before = Position;
            if (AtAny(separatorFirst))
            {
                Parse(s.Separator, recovery | elementFirst);
                if (s.AllowTrailing && !AtAny(elementFirst))
                    break;
            }
            else if (AtAny(elementFirst) && !AtAny(_grammar.Follow(s)))
            {
                // An element where the list could not end (it is not in the list's FOLLOW set):
                // the separator is missing. The wider recovery set is not consulted, so "f(1 2)"
                // inserts a comma even though a number could also start a statement.
                Parse(s.Separator, recovery | elementFirst);
            }
            else
            {
                break;
            }
            Parse(s.Element, recovery | separatorFirst);
            if (Position == before) break; // no progress: guard against looping on errors
        }
    }

    private void ParsePratt(CompiledRule rule, int minPower, in TokenSet recovery)
    {
        CompiledPratt pratt = rule.Pratt!;
        Marker start = Start();
        CompletedMarker lhs;
        TokenSet operandFirst = _grammar.First(rule.Model.Body);
        while (true)
        {
        if (pratt.Prefix.TryGetValue(Current, out int prefixPower))
        {
            Bump();
            ParsePratt(rule, prefixPower, recovery);
            lhs = Complete(start, pratt.PrefixKind);
        }
        else
        {
            Expr? alternative = null;
            foreach (Expr alt in pratt.Alternatives)
            {
                if (AtAny(_grammar.First(alt))) { alternative = alt; break; }
            }
            if (alternative == null)
            {
                Abandon(start);
                ReportExpected(operandFirst, rule.Model.Label ?? CurrentLabel(), preferLabel: rule.Model.Label != null);
                // Skip the garbage; if an operand follows it ("1 + * 2"), parse that operand.
                if (SkipUntil(recovery | operandFirst) && AtAny(operandFirst))
                {
                    start = Start();
                    continue;
                }
                return;
            }
            Expr inner = GrammarAnalysis.Unlabel(alternative);
            if (inner is InlineNode node)
            {
                Parse(node.Body, recovery);
                lhs = Complete(start, _grammar.NodeKind(node.Kind));
            }
            else
            {
                Parse(inner, recovery);
                lhs = Complete(start, pratt.PrimaryKind);
            }
        }
        break;
        }

        while (pratt.Operators.TryGetValue(Current, out var op) && op.LeftPower >= minPower)
        {
            Marker parent = Precede(lhs);
            Bump();
            if (op.IsPostfix)
            {
                lhs = Complete(parent, pratt.PostfixKind);
            }
            else
            {
                ParsePratt(rule, op.RightPower, recovery);
                lhs = Complete(parent, pratt.BinaryKind);
            }
        }
    }

    private void ReportExpectedFor(Expr e)
    {
        string? label = _grammar.LabelOf(e, CurrentLabel());
        if (label != null)
            ReportExpected(label);
        else
            ReportExpected(_grammar.First(e), CurrentLabel());
    }

    private bool ReportExpected(in TokenSet expected, string? label, bool preferLabel)
    {
        if (preferLabel && label != null)
            return ReportExpected(label);
        return ReportExpected(expected, label);
    }

    private string? CurrentLabel()
    {
        for (int i = _labels.Count - 1; i >= 0; i--)
            if (_labels[i] != null) return _labels[i];
        return null;
    }
}
