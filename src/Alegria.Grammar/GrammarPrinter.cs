using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Alegria.Grammar;

/// <summary>
/// Prints a grammar IR as a listing in the <c>.grammar</c> syntax of section 13: the tokens, then
/// one line per rule, then the node kinds. Grammar keywords are lowercase (<c>tokens</c>,
/// <c>hidden</c>, <c>pratt</c>, <c>separated</c>); names are as declared. The analysis (token
/// values, first-character sets, FIRST, FOLLOW, nullable, node kinds) is printed in <c>//</c>
/// comments, so it is never part of the grammar text.
/// </summary>
/// <remarks>
/// Literal and keyword tokens are written as their quoted text (<c>'let'</c>), other tokens by
/// name. Patterns are written between slashes without their leading <c>\G</c>. A choice that does
/// not fit on one line is written one alternative per line, each starting with <c>|</c>. Direct
/// left recursion is printed in its original form (<c>A = A x | y</c>), not as the rewritten IR.
/// </remarks>
public static class GrammarPrinter
{
    private const int LineWidth = 100;
    private const string Indent = "    ";

    // Binding strength of printed expressions, loosest first. A context asks for a minimum; an
    // expression weaker than that is put in parentheses.
    private const int ChoiceLevel = 0, SeqLevel = 1, LabelLevel = 2, PostfixLevel = 3, AtomLevel = 4;

    /// <summary>Writes the IR of <paramref name="analysis"/>'s grammar to <paramref name="writer"/>.</summary>
    public static void Print(GrammarAnalysis analysis, TextWriter writer)
    {
        if (analysis == null)
        {
            throw new ArgumentNullException(nameof(analysis));
        }
        if (writer == null)
        {
            throw new ArgumentNullException(nameof(writer));
        }
        new Printer(analysis, writer).Print();
    }

    /// <summary>Returns the IR listing as a string.</summary>
    public static string Print(GrammarAnalysis analysis)
    {
        var writer = new StringWriter { NewLine = "\n" };
        Print(analysis, writer);
        return writer.ToString();
    }

    private sealed class Printer
    {
        private readonly GrammarAnalysis _analysis;
        private readonly GrammarModel _grammar;
        private readonly TextWriter _w;
        private readonly Dictionary<string, TokenModel> _tokens = new(StringComparer.Ordinal);
        private readonly HashSet<string> _sharedTexts = new(StringComparer.Ordinal);
        private readonly int _nameWidth;
        private const int KindWidth = 10; // "contextual"

        public Printer(GrammarAnalysis analysis, TextWriter writer)
        {
            _analysis = analysis;
            _grammar = analysis.Grammar;
            _w = writer;
            var texts = new HashSet<string>(StringComparer.Ordinal);
            foreach (TokenModel t in _grammar.Lexer.Tokens)
            {
                _tokens[t.Name] = t;
                if (t.Text != null && !texts.Add(t.Text))
                {
                    _sharedTexts.Add(t.Text); // two tokens spell the same text (in different modes)
                }
            }
            _nameWidth = _grammar.Lexer.Tokens.Count == 0 ? 0 : _grammar.Lexer.Tokens.Max(t => t.Name.Length);
        }

        public void Print()
        {
            string ns = _grammar.Namespace.Length == 0 ? "" : " namespace " + _grammar.Namespace;
            _w.WriteLine($"grammar {_grammar.ParserName}{ns} ;");
            _w.WriteLine("// The grammar IR as the generator sees it. Lines starting with // are analysis, not grammar.");
            foreach (GrammarDiagnostic d in _analysis.Diagnostics)
            {
                _w.WriteLine("// " + d);
            }
            _w.WriteLine();
            PrintTokens();
            bool analysed = !_analysis.HasErrors;
            foreach (RuleModel rule in _grammar.Rules)
            {
                _w.WriteLine();
                PrintRule(rule, analysed);
            }
            if (analysed)
            {
                _w.WriteLine();
                PrintNodeKinds();
            }
        }

        // ---- tokens

        private void PrintTokens()
        {
            LexerModel lexer = _grammar.Lexer;
            _w.WriteLine($"tokens {lexer.EnumName} lexer {lexer.LexerName} {{");
            var lines = new List<(string Declaration, string Analysis)>();
            foreach (TokenModel t in lexer.Tokens)
            {
                lines.Add((TokenDeclaration(t), TokenAnalysis(t)));
            }
            int width = lines.Count == 0 ? 0 : lines.Max(l => l.Declaration.Length);
            int valueWidth = lexer.Tokens.Count == 0 ? 1 : lexer.Tokens.Max(t => t.Value).ToString().Length;
            for (int i = 0; i < lines.Count; i++)
            {
                string value = lexer.Tokens[i].Value.ToString().PadLeft(valueWidth);
                string analysis = lines[i].Analysis.Length == 0 ? "" : "  " + lines[i].Analysis;
                _w.WriteLine($"{Indent}{lines[i].Declaration.PadRight(width)}  // {value}{analysis}");
            }
            if (lexer.Brackets.Count > 0)
            {
                string pairs = string.Join(", ", lexer.Brackets.Select(b => $"{TokenText(b.Open)} {TokenText(b.Close)}"));
                _w.WriteLine($"{Indent}brackets {pairs} ;");
            }
            _w.WriteLine("}");
        }

        private string TokenDeclaration(TokenModel t)
        {
            string kind = t.Kind switch
            {
                TokenKind.ContextualKeyword => "contextual",
                TokenKind.EndOfInput => "end",
                _ => t.Kind.ToString().ToLowerInvariant(),
            };
            var sb = new StringBuilder();
            sb.Append(kind.PadRight(KindWidth)).Append(' ').Append(t.Name.PadRight(_nameWidth));
            switch (t.Kind)
            {
                case TokenKind.Literal or TokenKind.Keyword or TokenKind.ContextualKeyword:
                    sb.Append(' ').Append(Quote(t.Text));
                    break;
                case TokenKind.Pattern or TokenKind.Trivia:
                    sb.Append(' ').Append(Slashes(t.Pattern));
                    break;
            }
            if (t.Keywords)
            {
                sb.Append(" keywords");
            }
            if (t.Mode.Length > 0)
            {
                sb.Append(" mode ").Append(t.Mode);
            }
            if (t.PushMode != null)
            {
                sb.Append(" push ").Append(t.PushMode.Length == 0 ? "default" : t.PushMode);
            }
            if (t.PopMode)
            {
                sb.Append(" pop");
            }
            return sb.ToString().TrimEnd() + " ;";
        }

        private static string TokenAnalysis(TokenModel t) =>
            t.Kind is TokenKind.Pattern or TokenKind.Trivia ? "first: " + t.First : "";

        // ---- rules

        private void PrintRule(RuleModel rule, bool analysed)
        {
            bool hidden = (rule.Flags & RuleFlags.Hidden) != 0;
            var modifiers = new StringBuilder();
            if (rule.Label != null)
            {
                modifiers.Append(" label ").Append(DoubleQuote(rule.Label));
            }
            if (rule.SyncTokens.Count > 0)
            {
                modifiers.Append(" sync ").Append(string.Join(" ", rule.SyncTokens.Select(TokenText)));
            }

            if (rule.Body is Pratt pratt)
            {
                PrintPratt(rule.Name, pratt, modifiers.ToString());
            }
            else
            {
                string body = Render(rule.Body, ChoiceLevel, rule.Name);
                string line = hidden
                    ? $"{rule.Name} = hidden({body}){modifiers} ;"
                    : $"{rule.Name} = {body}{modifiers} ;";
                List<string>? alternatives = Alternatives(rule.Body, rule.Name);
                if (line.Length <= LineWidth || alternatives == null)
                {
                    _w.WriteLine(line);
                }
                else if (hidden)
                {
                    _w.WriteLine($"{rule.Name} = hidden(");
                    WriteAlternatives(alternatives, Indent);
                    _w.WriteLine($"){modifiers} ;");
                }
                else
                {
                    _w.WriteLine($"{rule.Name} =");
                    WriteAlternatives(alternatives, Indent);
                    string trailer = modifiers.Length == 0 ? ";" : modifiers.ToString().TrimStart() + " ;";
                    _w.WriteLine(Indent + trailer);
                }
            }

            if (analysed)
            {
                string first = "first " + Set(_analysis.RuleFirst(rule.Name));
                string follow = "follow " + Set(_analysis.RuleFollow(rule.Name));
                string notes = (_analysis.IsRuleNullable(rule.Name) ? "  nullable" : "")
                             + (rule.Body is LeftRecursive ? "  left recursive" : "");
                string oneLine = $"  // {first}  {follow}{notes}";
                if (oneLine.Length <= LineWidth)
                {
                    _w.WriteLine(oneLine);
                }
                else
                {
                    _w.WriteLine($"  // {first}{notes}");
                    _w.WriteLine($"  // {follow}");
                }
            }
        }

        private void PrintPratt(string name, Pratt pratt, string modifiers)
        {
            _w.WriteLine($"{name} = pratt {{");
            string primary = Render(pratt.Primary, ChoiceLevel, name);
            List<string>? alternatives = Alternatives(pratt.Primary, name);
            if (Indent.Length + "primary ".Length + primary.Length + 2 <= LineWidth || alternatives == null)
            {
                _w.WriteLine($"{Indent}primary {primary} ;");
            }
            else
            {
                _w.WriteLine($"{Indent}primary");
                WriteAlternatives(alternatives, Indent + Indent);
                _w.WriteLine($"{Indent}{Indent};");
            }
            var operators = pratt.Operators.Select(op => ($"{Keyword(op.Kind)} {op.Power}", string.Join(" ", op.Tokens.Select(TokenText)))).ToList();
            int width = operators.Count == 0 ? 0 : operators.Max(o => o.Item1.Length);
            foreach (var (head, tokens) in operators)
            {
                _w.WriteLine($"{Indent}{head.PadRight(width)}  {tokens} ;");
            }
            _w.WriteLine($"}}{modifiers} ;");
        }

        private static string Keyword(PrattOperatorKind kind) => kind switch
        {
            PrattOperatorKind.Prefix => "prefix",
            PrattOperatorKind.Postfix => "postfix",
            PrattOperatorKind.InfixLeft => "left",
            PrattOperatorKind.InfixRight => "right",
            _ => kind.ToString().ToLowerInvariant(),
        };

        private void WriteAlternatives(List<string> alternatives, string indent)
        {
            foreach (string alternative in alternatives)
            {
                _w.WriteLine($"{indent}| {alternative}");
            }
        }

        // The alternatives of a top-level choice, for writing one per line; null for anything else.
        private List<string>? Alternatives(Expr e, string ruleName) => e switch
        {
            Choice c => c.Alternatives.Select(a => Render(a, SeqLevel, ruleName)).ToList(),
            LeftRecursive lr => LeftRecursiveAlternatives(lr, ruleName),
            _ => null,
        };

        // A = A x1 | A x2 | y1 | y2, the form the rule was written in before the rewrite.
        private List<string> LeftRecursiveAlternatives(LeftRecursive lr, string ruleName)
        {
            var result = new List<string>();
            IEnumerable<Expr> tails = lr.Tail is Choice tc ? tc.Alternatives : new[] { lr.Tail };
            foreach (Expr tail in tails)
            {
                IEnumerable<Expr> items = tail is Seq s ? s.Items : new[] { tail };
                result.Add(ruleName + " " + string.Join(" ", items.Select(i => Render(i, LabelLevel, ruleName))));
            }
            IEnumerable<Expr> seeds = lr.Seed is Choice sc ? sc.Alternatives : new[] { lr.Seed };
            result.AddRange(seeds.Select(s => Render(s, SeqLevel, ruleName)));
            return result;
        }

        // ---- expressions

        private string Render(Expr e, int minimum, string ruleName)
        {
            (string text, int level) = RenderWithLevel(e, ruleName);
            return level < minimum ? "(" + text + ")" : text;
        }

        private (string Text, int Level) RenderWithLevel(Expr e, string ruleName)
        {
            switch (e)
            {
                case Choice c:
                    return (string.Join(" | ", c.Alternatives.Select(a => Render(a, SeqLevel, ruleName))), ChoiceLevel);
                case LeftRecursive lr:
                    return (string.Join(" | ", LeftRecursiveAlternatives(lr, ruleName)), ChoiceLevel);
                case Seq s:
                    return s.Items.Count == 0
                        ? ("()", AtomLevel)
                        : (string.Join(" ", s.Items.Select(i => Render(i, LabelLevel, ruleName))), SeqLevel);
                case Labeled l:
                    return ($"{l.Name}:{Render(l.Body, PostfixLevel, ruleName)}", LabelLevel);
                case Repeat r:
                    return (Render(r.Body, AtomLevel, ruleName) + (r.Minimum == 0 ? "*" : "+"), PostfixLevel);
                case Optional o:
                    return (Render(o.Body, AtomLevel, ruleName) + "?", PostfixLevel);
                case TokenRef t:
                    return (TokenText(t.Name), AtomLevel);
                case RuleRef r:
                    return (r.Name, AtomLevel);
                case EndOfInput:
                    return ("EOF", AtomLevel);
                case Contextual c:
                    return ($"contextual({Quote(c.Text)})", AtomLevel);
                case Separated s:
                    {
                        string trailing = s.AllowTrailing ? ", trailing" : "";
                        return ($"separated({Render(s.Element, ChoiceLevel, ruleName)}, {Render(s.Separator, ChoiceLevel, ruleName)}{trailing})", AtomLevel);
                    }
                case Try t:
                    return ($"try({Render(t.Body, ChoiceLevel, ruleName)})", AtomLevel);
                case Predicate p:
                    return ($"{(p.Negated ? "not" : "lookahead")}({Render(p.Body, ChoiceLevel, ruleName)})", AtomLevel);
                case InlineNode n:
                    return ($"node {n.Kind}({Render(n.Body, ChoiceLevel, ruleName)})", AtomLevel);
                case External x:
                    return ($"external({string.Join(" ", x.First.Select(TokenText))})", AtomLevel);
                case Pratt:
                    return ("pratt { ... }", AtomLevel); // only ever a whole rule body, printed by PrintPratt
                default:
                    return (e.GetType().Name, AtomLevel);
            }
        }

        // ---- names and sets

        // A token as written in rules: the quoted text of literals and keywords, else the name.
        private string TokenText(string name)
        {
            if (!_tokens.TryGetValue(name, out TokenModel? t))
            {
                return name;
            }
            return t.Kind switch
            {
                TokenKind.Literal or TokenKind.Keyword or TokenKind.ContextualKeyword when !_sharedTexts.Contains(t.Text!) => Quote(t.Text),
                TokenKind.EndOfInput => "EOF",
                _ => t.Name,
            };
        }

        private string Set(TokenBitSet set)
        {
            var names = new Dictionary<ushort, string>();
            foreach (TokenModel t in _grammar.Lexer.Tokens)
            {
                names[t.Value] = TokenText(t.Name);
            }
            ushort[] kinds = set.ToArray();
            if (kinds.Length == 0)
            {
                return "{ }";
            }
            return "{ " + string.Join(" ", kinds.Select(k => names.TryGetValue(k, out string? n) ? n : k.ToString())) + " }";
        }

        private void PrintNodeKinds()
        {
            var kinds = new List<string> { "0 Error" };
            IReadOnlyList<string> names = _analysis.NodeKinds;
            for (int i = 0; i < names.Count; i++)
            {
                kinds.Add($"{i + 1} {names[i]}");
            }
            var line = new StringBuilder("// node kinds:");
            foreach (string kind in kinds)
            {
                if (line.Length + kind.Length + 2 > LineWidth)
                {
                    _w.WriteLine(line.ToString().TrimEnd(','));
                    line.Clear().Append("//  ");
                }
                line.Append(' ').Append(kind).Append(',');
            }
            _w.WriteLine(line.ToString().TrimEnd(','));
        }

        private static string Quote(string? text) => "'" + Escape(text ?? "", '\'') + "'";

        private static string DoubleQuote(string text) => "\"" + Escape(text, '"') + "\"";

        private static string Escape(string text, char quote)
        {
            var sb = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c == quote)
                        {
                            sb.Append('\\');
                        }
                        sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        // A pattern between slashes: the leading \G is implied, and a slash is escaped.
        private static string Slashes(string? pattern)
        {
            string p = pattern ?? "";
            if (p.StartsWith("\\G", StringComparison.Ordinal))
            {
                p = p.Substring(2);
            }
            var sb = new StringBuilder("/");
            for (int i = 0; i < p.Length; i++)
            {
                if (p[i] == '\\' && i + 1 < p.Length)
                {
                    sb.Append(p[i]).Append(p[i + 1]);
                    i++;
                }
                else if (p[i] == '/')
                {
                    sb.Append("\\/");
                }
                else
                {
                    sb.Append(p[i]);
                }
            }
            return sb.Append('/').ToString();
        }
    }
}
