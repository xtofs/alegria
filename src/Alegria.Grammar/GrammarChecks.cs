using System.Collections.Generic;
using System.Linq;

namespace Alegria.Grammar;

/// <summary>
/// The AL03xx checks of section 7 that run after nullable, FIRST and FOLLOW: unreachable rules
/// (pass 1), remaining left recursion (pass 2), decision-set conflicts (pass 4), nullable loop
/// bodies, Pratt checks (pass 6) and label types (pass 7).
/// </summary>
internal static class GrammarChecks
{
    public static void Run(GrammarAnalysis a)
    {
        Unreachable(a);
        var notRewritten = new HashSet<string>(a.Diagnostics
            .Where(d => d.Id == GrammarDiagnosticIds.DirectLeftRecursion && d.Rule != null).Select(d => d.Rule!));
        bool leftRecursive = LeftRecursionCycles(a, notRewritten) || notRewritten.Count > 0;
        // Decision sets of a left-recursive grammar only repeat the left-recursion error, so
        // conflicts are checked once it is fixed.
        bool checkConflicts = !leftRecursive;
        foreach (RuleModel rule in a.Grammar.Rules)
        {
            if (rule.Body is LeftRecursive { } nullableTail && a.IsNullable(nullableTail.Tail))
                Walk(a, rule, nullableTail.Seed, checkConflicts);
            else
                Walk(a, rule, rule.Body, checkConflicts);
            if (rule.Body is LeftRecursive lr)
                CheckLeftRecursiveLoop(a, rule, lr, checkConflicts);
            if (rule.Body is Pratt p)
                CheckPratt(a, rule, p);
            CheckLabels(a, rule);
            CheckReservedNames(a, rule);
        }
    }

    // AL0310: names starting with '_' are kept for generated node kinds such as _Expr_Binary.
    private static void CheckReservedNames(GrammarAnalysis a, RuleModel rule)
    {
        if (rule.Name.StartsWith("_", System.StringComparison.Ordinal))
        {
            a.Report(GrammarDiagnosticIds.ReservedName, GrammarSeverity.Error, rule.Name, rule.Loc,
                $"Rule name '{rule.Name}' starts with '_'; such names are kept for the node kinds of Pratt rules (_Expr_Binary).");
        }
        foreach (InlineNode n in Descendants(rule.Body).OfType<InlineNode>())
        {
            if (n.Kind.StartsWith("_", System.StringComparison.Ordinal))
            {
                a.Report(GrammarDiagnosticIds.ReservedName, GrammarSeverity.Error, rule.Name, n.Loc,
                    $"Node kind '{n.Kind}' starts with '_'; such names are kept for the node kinds of Pratt rules (_Expr_Binary).");
            }
        }
    }

    private static IEnumerable<Expr> Descendants(Expr e)
    {
        yield return e;
        foreach (Expr child in GrammarAnalysis.Children(e))
        {
            foreach (Expr d in Descendants(child))
            {
                yield return d;
            }
        }
    }

    // ---- pass 1: reachability

    private static void Unreachable(GrammarAnalysis a)
    {
        var reached = new HashSet<string> { a.Grammar.StartRule };
        var work = new Stack<string>();
        work.Push(a.Grammar.StartRule);
        while (work.Count > 0)
        {
            foreach (string callee in Calls(a.Rule(work.Pop()).Body))
                if (reached.Add(callee)) work.Push(callee);
        }
        foreach (RuleModel r in a.Grammar.Rules)
        {
            if (!reached.Contains(r.Name))
                a.Report(GrammarDiagnosticIds.UnreachableRule, GrammarSeverity.Warning, r.Name, r.Loc,
                    $"Rule '{r.Name}' is not reachable from the start rule '{a.Grammar.StartRule}'.");
        }
    }

    private static IEnumerable<string> Calls(Expr e)
    {
        if (e is RuleRef r) yield return r.Name;
        foreach (Expr child in GrammarAnalysis.Children(e))
            foreach (string name in Calls(child))
                yield return name;
    }

    // ---- pass 2: left recursion the rewrite did not remove

    private static bool LeftRecursionCycles(GrammarAnalysis a, HashSet<string> alreadyReported)
    {
        var edges = new Dictionary<string, List<string>>();
        foreach (RuleModel r in a.Grammar.Rules)
            edges[r.Name] = LeftCalls(a, r.Body).Distinct().ToList();

        var reported = new HashSet<string>(alreadyReported);
        bool any = false;
        foreach (RuleModel r in a.Grammar.Rules)
        {
            if (reported.Contains(r.Name)) continue;
            List<string>? cycle = FindCycle(edges, r.Name);
            if (cycle == null) continue;
            foreach (string name in cycle) reported.Add(name);
            string path = string.Join(" -> ", cycle) + " -> " + r.Name;
            string hint = cycle.Count == 1
                ? "The rule can call itself before consuming a token (behind a part that can match nothing)."
                : "Restructure the rules so one of them is directly left-recursive, or use Pratt(...) for expressions.";
            a.Report(GrammarDiagnosticIds.LeftRecursion, GrammarSeverity.Error, r.Name, r.Loc,
                $"Left recursion: {path}. {hint}");
            any = true;
        }
        return any;
    }

    // Breadth-first search for the shortest path from start back to start.
    private static List<string>? FindCycle(Dictionary<string, List<string>> edges, string start)
    {
        var previous = new Dictionary<string, string>();
        var queue = new Queue<string>();
        queue.Enqueue(start);
        var seen = new HashSet<string>();
        while (queue.Count > 0)
        {
            string node = queue.Dequeue();
            foreach (string next in edges[node])
            {
                if (next == start)
                {
                    var path = new List<string> { node };
                    while (path[0] != start) path.Insert(0, previous[path[0]]);
                    return path;
                }
                if (seen.Add(next))
                {
                    previous[next] = node;
                    queue.Enqueue(next);
                }
            }
        }
        return null;
    }

    // Rules that e can call before it consumes a token.
    private static IEnumerable<string> LeftCalls(GrammarAnalysis a, Expr e)
    {
        switch (e)
        {
            case RuleRef r:
                yield return r.Name;
                break;
            case Seq s:
                foreach (Expr item in s.Items)
                {
                    foreach (string name in LeftCalls(a, item)) yield return name;
                    if (!a.IsNullable(item)) break;
                }
                break;
            case Separated s:
                foreach (string name in LeftCalls(a, s.Element)) yield return name;
                break;
            case Pratt p:
                foreach (string name in LeftCalls(a, p.Primary)) yield return name;
                break;
            case LeftRecursive lr:
                foreach (string name in LeftCalls(a, lr.Seed)) yield return name;
                break;
            default:
                foreach (Expr child in GrammarAnalysis.Children(e))
                    foreach (string name in LeftCalls(a, child)) yield return name;
                break;
        }
    }

    // ---- pass 4: decision sets, and nullable loop bodies

    private static void Walk(GrammarAnalysis a, RuleModel rule, Expr e, bool checkConflicts)
    {
        if (e is Repeat loop && a.IsNullable(loop.Body))
        {
            // The loop itself is the error; conflicts inside its body would only repeat it.
            a.Report(GrammarDiagnosticIds.NullableLoop, GrammarSeverity.Error, rule.Name, loop.Loc,
                $"In rule '{rule.Name}', the body of {(loop.Minimum == 0 ? "Many" : "OneOrMore")}({Describe(loop.Body)}) can match nothing, so the loop would never end.");
            return;
        }
        if (checkConflicts)
            CheckDecisions(a, rule, e);
        foreach (Expr child in GrammarAnalysis.Children(e))
            Walk(a, rule, child, checkConflicts);
    }

    private static void CheckDecisions(GrammarAnalysis a, RuleModel rule, Expr e)
    {
        switch (e)
        {
            case Choice c:
                CheckChoice(a, rule, c);
                break;
            case Optional o when !IsGuarded(o.Body):
                Overlap(a, rule, a.First(o.Body), a.FollowOf(o),
                    $"Optional({Describe(o.Body)}) can start with {{0}}, which can also follow it. Wrap the body in Try(...) or restructure");
                break;
            case Repeat r when !IsGuarded(r.Body):
                    Overlap(a, rule, a.First(r.Body), a.FollowOf(r),
                        $"{(r.Minimum == 0 ? "Many" : "OneOrMore")}({Describe(r.Body)}) can start with {{0}}, which can also follow the loop. Wrap the body in Try(...) or restructure");
                break;
            case Separated s:
                Overlap(a, rule, a.First(s.Separator), a.FollowOf(s),
                    $"The separator of SeparatedBy({Describe(s.Element)}, {Describe(s.Separator)}) can start with {{0}}, which can also follow the list");
                if (s.AllowTrailing)
                    Overlap(a, rule, a.First(s.Element), a.FollowOf(s),
                        $"With a trailing separator allowed, the element of SeparatedBy({Describe(s.Element)}, {Describe(s.Separator)}) can start with {{0}}, which can also follow the list");
                break;
        }
    }

    private static void CheckChoice(GrammarAnalysis a, RuleModel rule, Choice c)
    {
        TokenBitSet follow = a.FollowOf(c);
        int n = c.Alternatives.Count;
        for (int i = 0; i < n; i++)
        {
            Expr first = c.Alternatives[i];
            if (IsGuarded(first)) continue; // decided by speculation before the others are tried
            for (int j = i + 1; j < n; j++)
            {
                Expr second = c.Alternatives[j];
                bool nullableFirst = a.IsNullable(first), nullableSecond = a.IsNullable(second);
                if (nullableFirst && nullableSecond)
                {
                    a.Report(GrammarDiagnosticIds.Conflict, GrammarSeverity.Error, rule.Name, c.Loc,
                        $"LL(1) conflict in rule '{rule.Name}': alternatives {i + 1} ({Describe(first)}) and {j + 1} ({Describe(second)}) can both match nothing.");
                    continue;
                }
                TokenBitSet x = Decision(a, first, follow), y = Decision(a, second, follow);
                TokenBitSet overlap = x.Intersect(y);
                if (!overlap.IsEmpty)
                    a.Report(GrammarDiagnosticIds.Conflict, GrammarSeverity.Error, rule.Name, c.Loc,
                        $"LL(1) conflict in rule '{rule.Name}': alternatives {i + 1} ({Describe(first)}) and {j + 1} ({Describe(second)}) can both start with {a.Describe(overlap)}. " +
                        "The first always wins; left-factor the common start, reorder, or wrap the first in Try(...).");
            }
        }
    }

    // The tokens that select an alternative: its FIRST, plus what follows the choice when it can match nothing.
    private static TokenBitSet Decision(GrammarAnalysis a, Expr alternative, TokenBitSet follow) =>
        a.IsNullable(alternative) ? a.First(alternative).Union(follow) : a.First(alternative);

    private static void CheckLeftRecursiveLoop(GrammarAnalysis a, RuleModel rule, LeftRecursive lr, bool checkConflicts)
    {
        if (a.IsNullable(lr.Tail))
        {
            a.Report(GrammarDiagnosticIds.NullableLoop, GrammarSeverity.Error, rule.Name, lr.Loc,
                $"In rule '{rule.Name}', what follows '{rule.Name}' in a left-recursive alternative ({Describe(lr.Tail)}) can match nothing, so the repetition would never end.");
            return;
        }
        if (checkConflicts)
            Overlap(a, rule, a.First(lr.Tail), a.CallerFollow(rule.Name),
            $"The left-recursive part of '{rule.Name}' ({Describe(lr.Tail)}) can start with {{0}}, which can also follow '{rule.Name}' where it is used");
    }

    private static void Overlap(GrammarAnalysis a, RuleModel rule, TokenBitSet start, TokenBitSet follow, string what)
    {
        TokenBitSet overlap = start.Intersect(follow);
        if (overlap.IsEmpty) return;
        a.Report(GrammarDiagnosticIds.Conflict, GrammarSeverity.Error, rule.Name, rule.Loc,
            $"LL(1) conflict in rule '{rule.Name}': " + string.Format(what, a.Describe(overlap)) + ". The parser always continues.");
    }

    private static bool IsGuarded(Expr e)
    {
        Expr inner = GrammarAnalysis.Unlabel(e);
        if (inner is Try or Predicate) return true;
        return inner is Seq s && s.Items.Count > 0 && GrammarAnalysis.Unlabel(s.Items[0]) is Predicate;
    }

    // ---- pass 6: Pratt checks

    private static void CheckPratt(GrammarAnalysis a, RuleModel rule, Pratt p)
    {
        if (a.IsNullable(p.Primary))
            a.Report(GrammarDiagnosticIds.PrattConflict, GrammarSeverity.Error, rule.Name, p.Loc,
                $"In rule '{rule.Name}', the Pratt primary ({Describe(p.Primary)}) can match nothing.");

        TokenBitSet primaryFirst = a.First(p.Primary);
        var prefix = new Dictionary<string, PrattOperator>();
        var afterOperand = new Dictionary<string, PrattOperator>(); // infix and postfix
        var powers = new Dictionary<int, PrattOperator>();
        foreach (PrattOperator op in p.Operators)
        {
            if (op.Power <= 0)
                ReportPratt(a, rule, p, $"operator {Tokens(a, op)} has binding power {op.Power}; powers must be positive");
            if (op.Kind is PrattOperatorKind.InfixLeft or PrattOperatorKind.InfixRight)
            {
                if (powers.TryGetValue(op.Power, out PrattOperator? other) && other.Kind != op.Kind)
                    ReportPratt(a, rule, p, $"{Tokens(a, other)} ({other.Kind}) and {Tokens(a, op)} ({op.Kind}) share binding power {op.Power}, so mixing them has no defined associativity");
                powers[op.Power] = op;
            }
            foreach (string token in op.Tokens)
            {
                string shown = a.Token(token).DisplayName;
                if (op.Kind == PrattOperatorKind.Prefix)
                {
                    if (primaryFirst.Contains(a.Token(token).Value))
                        ReportPratt(a, rule, p, $"{shown} is a prefix operator and can also start the primary");
                    if (prefix.ContainsKey(token))
                        ReportPratt(a, rule, p, $"{shown} is listed as a prefix operator twice");
                    prefix[token] = op;
                }
                else
                {
                    if (afterOperand.TryGetValue(token, out PrattOperator? other))
                        ReportPratt(a, rule, p, other.Kind == op.Kind
                            ? $"{shown} is listed as a {Name(op.Kind)} operator twice"
                            : $"{shown} is both a {Name(other.Kind)} and a {Name(op.Kind)} operator");
                    afterOperand[token] = op;
                }
            }
        }
    }

    private static void ReportPratt(GrammarAnalysis a, RuleModel rule, Pratt p, string message) =>
        a.Report(GrammarDiagnosticIds.PrattConflict, GrammarSeverity.Error, rule.Name, p.Loc,
            $"Pratt conflict in rule '{rule.Name}': {message}.");

    private static string Tokens(GrammarAnalysis a, PrattOperator op) =>
        string.Join(" ", op.Tokens.Select(t => a.Token(t).DisplayName));

    private static string Name(PrattOperatorKind kind) => kind switch
    {
        PrattOperatorKind.Prefix => "prefix",
        PrattOperatorKind.Postfix => "postfix",
        _ => "infix",
    };

    // ---- pass 7: label types

    private static void CheckLabels(GrammarAnalysis a, RuleModel rule)
    {
        CheckLabelScope(a, rule, rule.Name, rule.Body);
    }

    // One scope per node: the rule's own node, and each inline Node(...) inside it.
    private static void CheckLabelScope(GrammarAnalysis a, RuleModel rule, string node, Expr body)
    {
        var types = new Dictionary<string, List<string>>();
        var inner = new List<InlineNode>();
        Collect(a, rule.Name, body, inList: false, types, inner);
        foreach (KeyValuePair<string, List<string>> entry in types)
        {
            List<string> distinct = entry.Value.Distinct().ToList();
            if (distinct.Count > 1)
                a.Report(GrammarDiagnosticIds.LabelTypes, GrammarSeverity.Error, rule.Name, rule.Loc,
                    $"Label '{entry.Key}' in node '{node}' is used with different types: {string.Join(", ", distinct)}.");
        }
        foreach (InlineNode n in inner)
            CheckLabelScope(a, rule, n.Kind, n.Body);
    }

    private static void Collect(GrammarAnalysis a, string rule, Expr e, bool inList, Dictionary<string, List<string>> types, List<InlineNode> inner)
    {
        switch (e)
        {
            case InlineNode n:
                inner.Add(n);
                return;
            case Labeled l:
            {
                CheckLabelName(a, rule, l);
                string type = LabelType(a, l.Body);
                if (inList && !type.StartsWith("list", System.StringComparison.Ordinal)) type = "list of " + type;
                if (!types.TryGetValue(l.Name, out List<string>? list)) types[l.Name] = list = new List<string>();
                list.Add(type);
                break;
            }
        }
        bool childInList = inList || e is Repeat || e is Separated;
        foreach (Expr child in GrammarAnalysis.Children(e))
            Collect(a, rule, child, childInList, types, inner);
    }

    // Members of Alegria.SyntaxWrapper and object that a label property would collide with.
    private static readonly HashSet<string> WrapperMembers = new()
    {
        "Syntax", "Kind", "Span", "FullSpan", "ShapeMatch", "Shape", "LabelCount",
        "GetToken", "GetOptionalToken", "GetNode", "GetElement", "GetList", "GetSeparatedList",
        "ToString", "Equals", "GetHashCode", "GetType", "MemberwiseClone", "Finalize",
    };

    private static readonly HashSet<string> CSharpKeywords = new()
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const",
        "continue", "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit",
        "extern", "false", "finally", "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int",
        "interface", "internal", "is", "lock", "long", "namespace", "new", "null", "object", "operator", "out",
        "override", "params", "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed",
        "short", "sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true", "try",
        "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void", "volatile", "while",
    };

    // AL0309: each label becomes a property of the generated typed wrapper (section 11).
    private static void CheckLabelName(GrammarAnalysis a, string rule, Labeled l)
    {
        string name = l.Name;
        bool identifier = name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_')
                          && name.All(c => char.IsLetterOrDigit(c) || c == '_')
                          && !CSharpKeywords.Contains(name);
        if (!identifier)
            a.Report(GrammarDiagnosticIds.LabelName, GrammarSeverity.Error, rule, l.Loc,
                $"Label '{name}' is not a C# identifier; it names a property of the typed wrapper.");
        else if (WrapperMembers.Contains(name))
            a.Report(GrammarDiagnosticIds.LabelName, GrammarSeverity.Error, rule, l.Loc,
                $"Label '{name}' collides with the member '{name}' that every typed wrapper has; choose another name.");
    }

    // token, node, list of token, list of node; Optional only makes the property nullable.
    private static string LabelType(GrammarAnalysis a, Expr e)
    {
        switch (e)
        {
            case TokenRef or Contextual or EndOfInput:
                return "token";
            case RuleRef or InlineNode or Pratt or LeftRecursive:
                return "node";
            case Optional o:
                return LabelType(a, o.Body);
            case Labeled l:
                return LabelType(a, l.Body);
            case Try t:
                return LabelType(a, t.Body);
            case Repeat r:
                return "list of " + LabelType(a, r.Body);
            case Separated s:
                return "list of " + LabelType(a, s.Element);
            case Choice c:
            {
                List<string> kinds = c.Alternatives.Select(x => LabelType(a, x)).Distinct().ToList();
                return kinds.Count == 1 ? kinds[0] : "token or node";
            }
            default:
                return "sequence";
        }
    }

    // ---- helpers

    /// <summary>A short description of an expression for messages.</summary>
    public static string Describe(Expr e)
    {
        switch (e)
        {
            case TokenRef t: return t.Name;
            case RuleRef r: return r.Name;
            case Labeled l: return Describe(l.Body);
            case InlineNode n: return "Node " + n.Kind;
            case Seq s: return s.Items.Count == 0 ? "empty" : string.Join(" + ", s.Items.Take(3).Select(Describe)) + (s.Items.Count > 3 ? " + ..." : "");
            case Choice c: return string.Join(" | ", c.Alternatives.Take(3).Select(Describe)) + (c.Alternatives.Count > 3 ? " | ..." : "");
            case Repeat r: return (r.Minimum == 0 ? "Many(" : "OneOrMore(") + Describe(r.Body) + ")";
            case Optional o: return "Optional(" + Describe(o.Body) + ")";
            case Separated s: return "SeparatedBy(" + Describe(s.Element) + ", " + Describe(s.Separator) + ")";
            case Try t: return "Try(" + Describe(t.Body) + ")";
            case Predicate p: return (p.Negated ? "Not(" : "Lookahead(") + Describe(p.Body) + ")";
            case Contextual c: return "Contextual(\"" + c.Text + "\")";
            case EndOfInput: return "EndOfInput";
            case Pratt: return "Pratt(...)";
            case External: return "External(...)";
            default: return e.GetType().Name;
        }
    }
}
