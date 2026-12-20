using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Demo.Calc;
using Xunit;

namespace Alegria.Tests.Calc;

public class CalcParserTests
{
    private static readonly string InputDir = Path.Combine(AppContext.BaseDirectory, "inputs", "Calc");

    public static TheoryData<string> ValidInputs() => Inputs("valid");
    public static TheoryData<string> BrokenInputs() => Inputs("broken");

    private static TheoryData<string> Inputs(string folder) => new(InputNames(folder));

    private static string[] InputNames(string folder) =>
        Directory.GetFiles(Path.Combine(InputDir, folder), "*.calc")
            .Select(f => Path.GetFileNameWithoutExtension(f))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

    private static string Read(string folder, string name) => File.ReadAllText(Path.Combine(InputDir, folder, name + ".calc"));

    [Theory]
    [MemberData(nameof(ValidInputs))]
    public void Valid_inputs_parse_without_diagnostics(string name)
    {
        string source = Read("valid", name);
        SyntaxTree tree = HandWrittenCalcParser.Parse(source);
        Assert.Empty(tree.Diagnostics);
        ParseInvariants.AssertHold(source, tree);
        Snapshot.Match(Describe(tree), "Calc." + name);
    }

    [Theory]
    [MemberData(nameof(BrokenInputs))]
    public void Broken_inputs_recover_with_diagnostics(string name)
    {
        string source = Read("broken", name);
        SyntaxTree tree = HandWrittenCalcParser.Parse(source);
        Assert.NotEmpty(tree.Diagnostics);
        ParseInvariants.AssertHold(source, tree);
        Snapshot.Match(Describe(tree), "Calc." + name);
    }

    [Theory]
    [InlineData("print 1 + 2 * 3;", "(1 + (2 * 3))")]
    [InlineData("print 1 - 2 - 3;", "((1 - 2) - 3)")]
    [InlineData("print -a * b;", "((-a) * b)")]
    [InlineData("print (1 + 2) * 3;", "(((1 + 2)) * 3)")]
    [InlineData("print --4 / 2;", "((-(-4)) / 2)")]
    public void Pratt_loop_follows_binding_powers(string source, string expected)
    {
        SyntaxTree tree = HandWrittenCalcParser.Parse(source);
        Assert.Empty(tree.Diagnostics);
        SyntaxNode print = tree.Root.ChildNodes().Single();
        Assert.Equal(expected, Bracket(print.ChildNodes().Single()));
    }

    [Fact]
    public void Missing_semicolon_inserts_a_zero_width_token()
    {
        SyntaxTree tree = HandWrittenCalcParser.Parse("let x = 1\nprint x;");
        Diagnostic d = Assert.Single(tree.Diagnostics);
        Assert.Equal("AL1002", d.Id);
        Assert.Equal("expected ';', found 'print'", d.Message);
        SyntaxToken semi = tree.Root.DescendantTokens().First(t => t.Kind == (ushort)CalcToken.Semi);
        Assert.True(semi.IsMissing);
        Assert.Equal(0, semi.Span.Length);
    }

    [Fact]
    public void Single_unexpected_token_is_deleted()
    {
        SyntaxTree tree = HandWrittenCalcParser.Parse("let x x = 1;");
        Diagnostic d = Assert.Single(tree.Diagnostics);
        Assert.Equal("AL1003", d.Id);
        Assert.Equal("unexpected Ident 'x'", d.Message);
        SyntaxNode let = tree.Root.ChildNodes().Single();
        Assert.Contains(let.ChildNodes(), n => n.IsError);
    }

    [Fact]
    public void Lexer_errors_are_not_reported_twice_by_the_parser()
    {
        SyntaxTree tree = HandWrittenCalcParser.Parse("let x = 1 $ ;");
        Assert.Equal("AL1001", Assert.Single(tree.Diagnostics).Id);
    }

    [Fact]
    public void Event_log_is_readable()
    {
        SyntaxTree tree = HandWrittenCalcParser.Parse(CalcLexer.Lex("print 1+2;"), out EventBuffer events);
        string dump = events.WithNames(CalcParser.SyntaxInfo).ToDisplayString();
        Assert.Equal(
            """
            0: Start Program
            1: Start PrintStmt
            2: Token Print #0
            3: Start _Expr_Primary forward-parent=6
            4: Token Number #1
            5: Finish
            6: Start _Expr_Binary
            7: Token Plus #2
            8: Start _Expr_Primary
            9: Token Number #3
            10: Finish
            11: Finish
            12: Token Semi #4
            13: Finish
            14: Token EndOfInput #5
            15: Finish

            """.Replace("\r\n", "\n"), dump);
        Assert.Equal("print 1+2;", tree.Root.ToFullString());
    }

    [Fact]
    public void Random_token_mutations_never_break_the_invariants()
    {
        // Property test from section 16: delete, insert and swap tokens of every valid sample.
        var random = new Random(20261218);
        CalcToken[] vocabulary = Enum.GetValues<CalcToken>()
            .Where(k => k is not (CalcToken.Whitespace or CalcToken.Comment or CalcToken.EndOfInput or CalcToken.Error))
            .ToArray();
        int cases = 0;
        foreach (string name in InputNames("valid"))
        {
            string source = Read("valid", name);
            TokenBuffer tokens = CalcLexer.Lex(source);
            for (int i = 0; i < 300; i++)
            {
                string mutated = Mutate(source, tokens, vocabulary, random);
                SyntaxTree tree = HandWrittenCalcParser.Parse(mutated);
                ParseInvariants.AssertHold(mutated, tree);
                cases++;
            }
        }
        Assert.True(cases >= 1000);
    }

    [Fact]
    public void Random_text_never_throws()
    {
        var random = new Random(42);
        const string alphabet = "letprint xyz0123456789.+-*/()=;$@# \n//";
        for (int i = 0; i < 2000; i++)
        {
            var sb = new StringBuilder();
            int length = random.Next(0, 40);
            for (int j = 0; j < length; j++)
                sb.Append(alphabet[random.Next(alphabet.Length)]);
            string source = sb.ToString();
            ParseInvariants.AssertHold(source, HandWrittenCalcParser.Parse(source));
        }
    }

    private static string Mutate(string source, TokenBuffer tokens, CalcToken[] vocabulary, Random random)
    {
        int count = tokens.Count - 1; // without end of input
        var pieces = new List<string>();
        for (int i = 0; i < count; i++)
            pieces.Add(tokens.TextOf(i).ToString());
        int edits = random.Next(1, 4);
        for (int e = 0; e < edits; e++)
        {
            int at = pieces.Count == 0 ? 0 : random.Next(pieces.Count);
            switch (random.Next(3))
            {
                case 0 when pieces.Count > 0:
                    pieces.RemoveAt(at);
                    break;
                case 1:
                    pieces.Insert(at, SampleText(vocabulary[random.Next(vocabulary.Length)]));
                    break;
                default:
                    if (pieces.Count > 1)
                    {
                        int other = random.Next(pieces.Count);
                        (pieces[at], pieces[other]) = (pieces[other], pieces[at]);
                    }
                    break;
            }
        }
        return string.Join(" ", pieces);
    }

    private static string SampleText(CalcToken kind) => kind switch
    {
        CalcToken.Plus => "+",
        CalcToken.Minus => "-",
        CalcToken.Star => "*",
        CalcToken.Slash => "/",
        CalcToken.LParen => "(",
        CalcToken.RParen => ")",
        CalcToken.Assign => "=",
        CalcToken.Semi => ";",
        CalcToken.Let => "let",
        CalcToken.Print => "print",
        CalcToken.Number => "7",
        CalcToken.Ident => "v",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static string Bracket(SyntaxNode node) => (CalcSyntaxKind)node.Kind switch
    {
        CalcSyntaxKind._Expr_Primary => node.DescendantTokens().Single().Text,
        CalcSyntaxKind._Expr_Prefix => "(-" + Bracket(node.ChildNodes().Single()) + ")",
        CalcSyntaxKind.ParenExpr => "(" + Bracket(node.ChildNodes().Single()) + ")",
        CalcSyntaxKind._Expr_Binary => "(" + Bracket(node.ChildNodes().First()) + " " +
            node.ChildNodesAndTokens().First(e => e.IsToken).AsToken.Text + " " + Bracket(node.ChildNodes().Last()) + ")",
        var other => throw new InvalidOperationException(other.ToString()),
    };

    private static string Describe(SyntaxTree tree)
    {
        var writer = new StringWriter { NewLine = "\n" };
        writer.Write(tree.ToDisplayString());
        writer.Write("--- diagnostics\n");
        foreach (Diagnostic d in tree.Diagnostics)
            writer.Write(d + "\n");
        return writer.ToString();
    }
}
