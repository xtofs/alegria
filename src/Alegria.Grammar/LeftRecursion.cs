using System.Collections.Generic;
using System.Linq;

namespace Alegria.Grammar;

/// <summary>
/// Section 7, pass 2: rewrites direct left recursion <c>A => A + x | y</c> into
/// <see cref="LeftRecursive"/>(seed: <c>y</c>, tail: <c>x</c>). Left recursion it cannot rewrite is
/// reported as AL0308 (direct) here, or as AL0303 by <see cref="GrammarChecks"/> (indirect, or
/// behind a nullable prefix).
/// </summary>
internal static class LeftRecursion
{
    public static GrammarModel Rewrite(GrammarAnalysis analysis, GrammarModel grammar)
    {
        var rules = new List<RuleModel>(grammar.Rules.Count);
        bool changed = false;
        foreach (RuleModel rule in grammar.Rules)
        {
            RuleModel rewritten = RewriteRule(analysis, rule);
            changed |= !ReferenceEquals(rewritten, rule);
            rules.Add(rewritten);
        }
        return changed ? grammar with { Rules = rules.ToEquatableArray() } : grammar;
    }

    private static RuleModel RewriteRule(GrammarAnalysis analysis, RuleModel rule)
    {
        EquatableArray<Expr> alternatives = rule.Body is Choice c ? c.Alternatives : EquatableArray.Create(rule.Body);
        var seeds = new List<Expr>();
        var tails = new List<Expr>();
        bool bare = false;
        foreach (Expr alternative in alternatives)
        {
            Expr inner = GrammarAnalysis.Unlabel(alternative);
            if (IsSelf(inner, rule.Name))
            {
                bare = true;
            }
            else if (inner is Seq s && s.Items.Count > 0 && IsSelf(GrammarAnalysis.Unlabel(s.Items[0]), rule.Name))
            {
                tails.Add(s.Items.Count == 2 ? s.Items[1] : new Seq(s.Items.Skip(1).ToEquatableArray(), s.Loc));
            }
            else
            {
                seeds.Add(alternative);
            }
        }
        if (tails.Count == 0 && !bare)
            return rule;

        string? problem =
            (rule.Flags & RuleFlags.Hidden) != 0 ? "it is Hidden, so there is no node to wrap each repetition in" :
            bare ? $"an alternative is just '{rule.Name}', which matches nothing new" :
            seeds.Count == 0 ? $"every alternative starts with '{rule.Name}', so the rule can never start" :
            null;
        if (problem != null)
        {
            analysis.Report(GrammarDiagnosticIds.DirectLeftRecursion, GrammarSeverity.Error, rule.Name, rule.Loc,
                $"Rule '{rule.Name}' is directly left-recursive and cannot be rewritten: {problem}.");
            return rule;
        }

        Expr seed = seeds.Count == 1 ? seeds[0] : new Choice(seeds.ToEquatableArray(), rule.Body.Loc);
        Expr tail = tails.Count == 1 ? tails[0] : new Choice(tails.ToEquatableArray(), rule.Body.Loc);
        return rule with { Body = new LeftRecursive(seed, tail, rule.Body.Loc) };
    }

    private static bool IsSelf(Expr e, string rule) => e is RuleRef r && r.Name == rule;
}
