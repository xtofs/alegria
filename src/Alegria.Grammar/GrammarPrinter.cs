using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Alegria.Grammar;

/// <summary>
/// Prints a grammar IR as an ASCII-art tree, in the same style as the syntax tree dump: the
/// lexer's tokens, each rule with its analysis (nullable, FIRST, FOLLOW, recovery anchors) and
/// its body expression, and the node kinds.
/// </summary>
public static class GrammarPrinter
{
    private const string Branch = "├─ ";     // "├─ "
    private const string LastBranch = "└─ "; // "└─ "
    private const string Pipe = "│  ";            // "│  "
    private const string Space = "   ";

    private sealed class Line
    {
        public Line(string text, params Line[] children)
        {
            Text = text;
            Children = new List<Line>(children);
        }

        public string Text { get; }
        public List<Line> Children { get; }
    }

    /// <summary>Writes the IR of <paramref name="analysis"/>'s grammar to <paramref name="writer"/>.</summary>
    public static void Dump(GrammarAnalysis analysis, TextWriter writer)
    {
        if (analysis == null) throw new ArgumentNullException(nameof(analysis));
        if (writer == null) throw new ArgumentNullException(nameof(writer));
        GrammarModel g = analysis.Grammar;
        string ns = g.Namespace.Length == 0 ? "" : g.Namespace + ".";
        var root = new Line($"Grammar {ns}{g.ParserName}  start: {g.StartRule}");
        if (analysis.Diagnostics.Count > 0)
            root.Children.Add(new Line("Diagnostics", analysis.Diagnostics.Select(d => new Line(d.ToString())).ToArray()));
        root.Children.Add(LexerLine(g.Lexer));
        if (!analysis.HasErrors)
        {
            root.Children.Add(RulesLine(analysis));
            root.Children.Add(NodeKindsLine(analysis));
        }
        writer.WriteLine(root.Text);
        WriteChildren(root, "", writer);
    }

    /// <summary>Returns the IR dump as a string.</summary>
    public static string Dump(GrammarAnalysis analysis)
    {
        var writer = new StringWriter { NewLine = "\n" };
        Dump(analysis, writer);
        return writer.ToString();
    }

    private static void WriteChildren(Line line, string indent, TextWriter writer)
    {
        for (int i = 0; i < line.Children.Count; i++)
        {
            bool last = i == line.Children.Count - 1;
            Line child = line.Children[i];
            writer.Write(indent);
            writer.Write(last ? LastBranch : Branch);
            writer.WriteLine(child.Text);
            WriteChildren(child, indent + (last ? Space : Pipe), writer);
        }
    }

    // ---- lexer

    private static Line LexerLine(LexerModel lexer)
    {
        var line = new Line($"Lexer {lexer.LexerName}  tokens: {lexer.EnumName}");
        foreach (TokenModel t in lexer.Tokens)
            line.Children.Add(new Line(TokenText(t)));
        if (lexer.Modes.Count > 1)
            line.Children.Add(new Line("Modes " + string.Join(", ", lexer.Modes.Select(m => m.Length == 0 ? "(default)" : m))));
        if (lexer.Brackets.Count > 0)
            line.Children.Add(new Line("Brackets " + string.Join(", ", lexer.Brackets.Select(b => b.Open + " " + b.Close))));
        return line;
    }

    private static string TokenText(TokenModel t)
    {
        string text = t.Kind switch
        {
            TokenKind.Literal => $"literal '{t.Text}'",
            TokenKind.Keyword => $"keyword '{t.Text}'",
            TokenKind.ContextualKeyword => $"contextual keyword '{t.Text}'",
            TokenKind.Pattern => $"pattern `{t.Pattern}`",
            TokenKind.Trivia => $"trivia `{t.Pattern}`",
            TokenKind.External => "external",
            TokenKind.EndOfInput => "end of input",
            TokenKind.Error => "error token",
            _ => t.Kind.ToString(),
        };
        string extra = "";
        if (t.Kind is TokenKind.Pattern or TokenKind.Trivia)
            extra += $"  first: {t.First}";
        if (t.Keywords) extra += "  keywords";
        if (t.Mode.Length > 0) extra += "  mode: " + t.Mode;
        if (t.PushMode != null) extra += "  push: " + t.PushMode;
        if (t.PopMode) extra += "  pop";
        return $"{t.Name} = {t.Value}  {text}{extra}";
    }

    // ---- rules

    private static Line RulesLine(GrammarAnalysis analysis)
    {
        var line = new Line("Rules");
        foreach (RuleModel r in analysis.Grammar.Rules)
            line.Children.Add(RuleLine(analysis, r));
        return line;
    }

    private static Line RuleLine(GrammarAnalysis analysis, RuleModel r)
    {
        var attributes = new List<string>();
        if ((r.Flags & RuleFlags.Hidden) != 0) attributes.Add("hidden");
        else if (r.Body is Pratt) attributes.Add("Pratt: operator nodes only");
        if (r.Label != null) attributes.Add($"label \"{r.Label}\"");
        if (r.SyncTokens.Count > 0) attributes.Add("sync " + string.Join(" ", r.SyncTokens.Select(s => Display(analysis, s))));
        if (analysis.IsRuleNullable(r.Name)) attributes.Add("nullable");
        string header = attributes.Count == 0 ? r.Name : r.Name + "  (" + string.Join(", ", attributes) + ")";
        return new Line(header,
            new Line("FIRST  " + Set(analysis, analysis.RuleFirst(r.Name))),
            new Line("FOLLOW " + Set(analysis, analysis.RuleFollow(r.Name))),
            ExprLine(analysis, r.Body));
    }

    private static Line ExprLine(GrammarAnalysis analysis, Expr e)
    {
        switch (e)
        {
            case Seq s:
                return new Line("Seq", s.Items.Select(i => ExprLine(analysis, i)).ToArray());
            case Choice c:
                return new Line("Choice", c.Alternatives.Select(a => ExprLine(analysis, a)).ToArray());
            case TokenRef t:
                return new Line("Token " + Display(analysis, t.Name));
            case RuleRef r:
                return new Line("Rule " + r.Name);
            case Repeat r:
                return new Line(r.Minimum == 0 ? "Many" : "OneOrMore", ExprLine(analysis, r.Body));
            case Optional o:
                return new Line("Optional", ExprLine(analysis, o.Body));
            case Separated s:
                return new Line(s.AllowTrailing ? "SeparatedBy  (trailing allowed)" : "SeparatedBy",
                    new Line("element", ExprLine(analysis, s.Element)),
                    new Line("separator", ExprLine(analysis, s.Separator)));
            case Labeled l:
                return new Line($"As \"{l.Name}\"", ExprLine(analysis, l.Body));
            case Try t:
                return new Line("Try", ExprLine(analysis, t.Body));
            case Predicate p:
                return new Line(p.Negated ? "Not" : "Lookahead", ExprLine(analysis, p.Body));
            case InlineNode n:
                return new Line("Node " + n.Kind, ExprLine(analysis, n.Body));
            case LeftRecursive lr:
                return new Line("LeftRecursive  (rewritten from direct left recursion)",
                    new Line("seed", ExprLine(analysis, lr.Seed)),
                    new Line("tail, repeated", ExprLine(analysis, lr.Tail)));
            case Contextual c:
                return new Line($"Contextual '{c.Text}'");
            case EndOfInput:
                return new Line("EndOfInput");
            case External x:
                return new Line("External  first: " + string.Join(" ", x.First.Select(f => Display(analysis, f))));
            case Pratt p:
                {
                    var line = new Line("Pratt", new Line("primary", ExprLine(analysis, p.Primary)));
                    foreach (PrattOperator op in p.Operators.OrderBy(o => o.Power))
                        line.Children.Add(new Line($"{op.Kind} {op.Power}  " + string.Join(" ", op.Tokens.Select(t => Display(analysis, t)))));
                    return line;
                }
            default:
                return new Line(e.GetType().Name);
        }
    }

    private static Line NodeKindsLine(GrammarAnalysis analysis)
    {
        var line = new Line("Node kinds", new Line("0 Error"));
        IReadOnlyList<string> kinds = analysis.NodeKinds;
        for (int i = 0; i < kinds.Count; i++)
            line.Children.Add(new Line($"{i + 1} {kinds[i]}"));
        return line;
    }

    // ---- helpers

    private static string Display(GrammarAnalysis analysis, string tokenName) => analysis.Token(tokenName).DisplayName;

    private static string Set(GrammarAnalysis analysis, TokenBitSet set)
    {
        var names = new Dictionary<ushort, string>();
        foreach (TokenModel t in analysis.Grammar.Lexer.Tokens)
            names[t.Value] = t.DisplayName;
        ushort[] kinds = set.ToArray();
        if (kinds.Length == 0) return "{ }";
        return "{ " + string.Join(", ", kinds.Select(k => names.TryGetValue(k, out string? n) ? n : k.ToString())) + " }";
    }
}
