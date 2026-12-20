using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Demo.Calc;
using Demo.Json;
using MC = Demo.MiniC;
using Alegria.Interpreter;
using Xunit;

namespace Alegria.Tests.Syntax;

/// <summary>
/// M8 (section 11): typed wrappers, visitor, walker and rewriter generated for the samples.
/// Acceptance: the Calc evaluator is a visitor, and a rewriter shares unchanged subtrees.
/// </summary>
public class TypedSyntaxTests
{
    // ---- Calc evaluator (a visitor)

    [Fact]
    public void Calc_evaluator_runs_the_basic_sample()
    {
        var output = new StringWriter { NewLine = "\n" };
        CalcEvaluator evaluator = CalcEvaluator.Run(SampleInputs.Read("Calc", "valid", "basic", "calc"), output);
        Assert.Equal("3\n", output.ToString());
        Assert.Equal(new Dictionary<string, double> { ["x"] = 1, ["y"] = 3 }, evaluator.Variables);
        Assert.Empty(evaluator.Errors);
    }

    [Theory]
    [InlineData("print 1 + 2 * 3;", "7")]
    [InlineData("print 1 - 2 - 3;", "-4")]
    [InlineData("print 8 / 2 / 2;", "2")]
    [InlineData("print -(2 - 5) * 2;", "6")]
    [InlineData("print --4;", "4")]
    [InlineData("let a = 2; let b = a * a; print (a + b) / 3;", "2")]
    public void Calc_evaluator_follows_precedence_and_associativity(string source, string expected)
    {
        var output = new StringWriter { NewLine = "\n" };
        CalcEvaluator evaluator = CalcEvaluator.Run(source, output);
        Assert.Equal(expected + "\n", output.ToString());
        Assert.Empty(evaluator.Errors);
    }

    [Fact]
    public void Calc_evaluator_reports_unknown_variables_and_survives_broken_trees()
    {
        var output = new StringWriter { NewLine = "\n" };
        CalcEvaluator evaluator = CalcEvaluator.Run("print y + 1;", output);
        Assert.Equal("NaN\n", output.ToString());
        Assert.Equal(["[6..7): unknown variable 'y'"], evaluator.Errors);

        foreach ((string _, string text) in SampleInputs.All("Calc", "calc"))
            CalcEvaluator.Run(text, TextWriter.Null);
        CalcEvaluator.Run("let = ; print 1 +; let x 2", TextWriter.Null);
    }

    // ---- typed wrappers

    [Fact]
    public void Wrappers_expose_labels_as_properties()
    {
        SyntaxTree tree = CalcParser.Parse("let x = 1 + 2;");
        ProgramSyntax program = tree.Root.As<ProgramSyntax>()!;
        LetStmtSyntax let = program.Syntax.ChildNodes().First().As<LetStmtSyntax>()!;
        Assert.Equal("x", let.Name.Text);
        _Expr_BinarySyntax sum = Assert.IsType<_Expr_BinarySyntax>(let.Value);
        Assert.Equal("+", sum.Operator.Text);
        Assert.Equal("1", Assert.IsType<_Expr_PrimarySyntax>(sum.Left).Value.Text);
        Assert.Equal("2", Assert.IsType<_Expr_PrimarySyntax>(sum.Right).Value.Text);
        Assert.IsAssignableFrom<IStatementSyntax>(let);
        Assert.IsAssignableFrom<IExprSyntax>(sum);
    }

    [Fact]
    public void As_returns_the_cached_wrapper_or_null_for_another_kind()
    {
        SyntaxTree tree = CalcParser.Parse("print 1;");
        SyntaxNode print = tree.Root.ChildNodes().First();
        Assert.Same(print.As<PrintStmtSyntax>(), print.As<PrintStmtSyntax>());
        Assert.Same(print.As<PrintStmtSyntax>(), CalcParser.Wrap(print));
        Assert.Null(print.As<LetStmtSyntax>());
        Assert.Null(CalcParser.Wrap(null));

        string kind = CalcParser.Wrap(print) switch
        {
            LetStmtSyntax => "let",
            PrintStmtSyntax p when p.Value is _Expr_PrimarySyntax => "print of a primary",
            _ => "other",
        };
        Assert.Equal("print of a primary", kind);
    }

    [Fact]
    public void Missing_children_are_null_or_missing_tokens()
    {
        SyntaxTree tree = CalcParser.Parse("let = ;");
        LetStmtSyntax let = tree.Root.ChildNodes().First().As<LetStmtSyntax>()!;
        Assert.True(let.Name.IsMissing);
        Assert.Equal((ushort)CalcToken.Ident, let.Name.Kind);
        Assert.Null(let.Value);
    }

    [Fact]
    public void Json_lists_and_mixed_values()
    {
        SyntaxTree tree = JsonParser.Parse("""{ "a": [1, true, {}], "b": null }""");
        DocumentSyntax document = tree.Root.As<DocumentSyntax>()!;
        ObjectSyntax obj = document.Syntax.ChildNodes().First().As<ObjectSyntax>()!;
        Assert.Equal(2, obj.Members.Count);
        Assert.Single(obj.Members.Separators);
        Assert.Equal(["\"a\"", "\"b\""], obj.Members.Select(m => m!.Key.Text));
        ArraySyntax array = Assert.IsType<ArraySyntax>(Wrapped(obj.Members[0]!.Value!.Value));
        Assert.Equal(3, array.Items.Count);
        Assert.Equal("1", array.Items[0].AsToken.Text);
        Assert.True(array.Items[2].IsNode);
        Assert.Equal("null", obj.Members[1]!.Value!.Value.AsToken.Text);

        static SyntaxWrapper? Wrapped(SyntaxElement e) => JsonParser.Wrap(e.AsNode);
    }

    [Fact]
    public void Left_recursive_rules_label_the_right_level()
    {
        // Access => Access . Ident("Member") | Access ( ArgList("Args") ) | Ident("Name")
        SyntaxTree tree = MC.MiniCParser.Parse("fn f() { a.b(1, 2); }");
        MC.AccessSyntax call = tree.Root.DescendantNodesAndSelf().Select(n => n.As<MC.AccessSyntax>()).First(a => a != null)!;
        Assert.Null(call.Member);
        Assert.Null(call.Name);
        Assert.Equal(2, call.Args!.Items.Count);
        MC.AccessSyntax member = call.Syntax.ChildNodes().First().As<MC.AccessSyntax>()!;
        Assert.Equal("b", member.Member!.Value.Text);
        Assert.Null(member.Name);
        MC.AccessSyntax name = member.Syntax.ChildNodes().First().As<MC.AccessSyntax>()!;
        Assert.Equal("a", name.Name!.Value.Text);
        Assert.Null(name.Member);
    }

    public static TheoryData<string> Samples() => new("Calc", "Json", "MiniC");

    [Theory]
    [MemberData(nameof(Samples))]
    public void Every_child_of_a_valid_tree_is_accounted_for(string sample)
    {
        (string ext, Func<string, SyntaxTree> parse, Func<SyntaxNode, SyntaxWrapper?> wrap) = Sample(sample);
        foreach (string name in SampleInputs.Names(sample, "valid", ext))
        {
            SyntaxTree tree = parse(SampleInputs.Read(sample, "valid", name, ext));
            foreach (SyntaxNode node in tree.Root.DescendantNodesAndSelf())
            {
                SyntaxWrapper wrapper = wrap(node)!;
                Assert.True(wrapper.ShapeMatch.UnmatchedCount == 0,
                    $"{sample}/{name}: {wrapper.GetType().Name} at {node.FullSpan} leaves {wrapper.ShapeMatch.UnmatchedCount} children unmatched");
            }
        }
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void Typed_view_of_the_valid_inputs(string sample)
    {
        (string ext, Func<string, SyntaxTree> parse, Func<SyntaxNode, SyntaxWrapper?> wrap) = Sample(sample);
        var all = new StringBuilder();
        foreach (string name in SampleInputs.Names(sample, "valid", ext))
        {
            SyntaxTree tree = parse(SampleInputs.Read(sample, "valid", name, ext));
            all.Append("=== ").Append(name).Append('\n').Append(TypedDump.Of(wrap(tree.Root)!, tree.Info, wrap));
        }
        Snapshot.Match(all.ToString(), "Typed." + sample);
    }

    [Fact]
    public void Typed_view_of_broken_Calc_inputs()
    {
        var all = new StringBuilder();
        foreach (string name in SampleInputs.Names("Calc", "broken", "calc"))
        {
            SyntaxTree tree = CalcParser.Parse(SampleInputs.Read("Calc", "broken", name, "calc"));
            all.Append("=== ").Append(name).Append('\n').Append(TypedDump.Of(CalcParser.Wrap(tree.Root)!, tree.Info, CalcParser.Wrap));
        }
        Snapshot.Match(all.ToString(), "Typed.Calc.broken");
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void Wrappers_never_throw_on_broken_and_mutated_inputs(string sample)
    {
        (string ext, Func<string, SyntaxTree> parse, Func<SyntaxNode, SyntaxWrapper?> wrap) = Sample(sample);
        GrammarInterpreter interpreter = sample switch
        {
            "Calc" => GrammarInterpreter.Create<CalcParser>(),
            "Json" => GrammarInterpreter.Create<JsonParser>(),
            _ => GrammarInterpreter.Create<MC.MiniCParser>(),
        };
        string[] vocabulary = ["let", "print", "fn", "if", "x", "1", "\"s\"", "(", ")", "{", "}", "[", "]", ",", ";", ":", ".", "=", "+", "-", "*", "@"];
        var random = new Random(8);
        int values = 0;
        foreach ((string _, string text) in SampleInputs.All(sample, ext))
        {
            values += TypedDump.TouchAll(parse(text).Root, wrap);
            foreach (string mutated in Mutations.Of(text, interpreter.Lex(text), vocabulary, 30, random))
                values += TypedDump.TouchAll(parse(mutated).Root, wrap);
        }
        Assert.True(values > 300, $"only {values} property values read");
    }

    // ---- walker

    private sealed class CountingWalker : MC.MiniCSyntaxWalker
    {
        public int Tokens, Nodes, Functions;

        public override void Visit(ISyntaxWrapper? node)
        {
            if (node != null) Nodes++;
            base.Visit(node);
        }

        public override void VisitToken(SyntaxToken token) => Tokens++;

        public override void VisitFnDecl(MC.FnDeclSyntax node)
        {
            Functions++;
            base.VisitFnDecl(node);
        }
    }

    [Fact]
    public void Walker_visits_every_node_and_token()
    {
        foreach ((string name, string text) in SampleInputs.All("MiniC", "mc"))
        {
            SyntaxTree tree = MC.MiniCParser.Parse(text);
            var walker = new CountingWalker();
            walker.Visit(tree.Root);
            Assert.Equal(tree.Root.DescendantNodesAndSelf().Count(), walker.Nodes);
            Assert.Equal(tree.Root.DescendantTokens().Count(), walker.Tokens);
            Assert.Equal(tree.Root.DescendantNodesAndSelf().Count(n => n.As<MC.FnDeclSyntax>() != null), walker.Functions);
        }
    }

    // ---- visitor default and aggregation

    private sealed class NodeCounter : JsonSyntaxVisitor<int>
    {
        protected override int DefaultResult => 1;

        protected override int AggregateResult(int aggregate, int childResult) => aggregate + childResult;
    }

    [Fact]
    public void Visitor_default_visits_children_and_aggregates()
    {
        SyntaxTree tree = JsonParser.Parse("""{ "a": [1, {}, []], "b": {} }""");
        Assert.Equal(tree.Root.DescendantNodesAndSelf().Count(), new NodeCounter().Visit(tree.Root));
    }

    // ---- rewriter

    private sealed class Renamer(string from, string to) : CalcSyntaxRewriter
    {
        public override SyntaxToken? VisitToken(SyntaxToken token) =>
            token.Kind == (ushort)CalcToken.Ident && token.Text == from ? token.WithText(to) : token;
    }

    private sealed class PrintRemover : CalcSyntaxRewriter
    {
        public override ISyntaxWrapper? VisitPrintStmt(PrintStmtSyntax node) => null;
    }

    [Fact]
    public void Rewriter_shares_unchanged_subtrees()
    {
        const string source = "let x = 1;\nlet y = 2 * (3 + 4);\nprint x + y;\n";
        SyntaxTree tree = CalcParser.Parse(source);
        ProgramSyntax program = tree.Root.As<ProgramSyntax>()!;

        ISyntaxWrapper rewritten = new Renamer("x", "renamed").Visit(program)!;
        Assert.Equal("let renamed = 1;\nlet y = 2 * (3 + 4);\nprint renamed + y;\n", rewritten.Syntax.ToFullString());
        Assert.IsType<ProgramSyntax>(rewritten);

        GreenNode[] before = tree.Root.Green.Children.ToArray().OfType<GreenNode>().ToArray();
        GreenNode[] after = rewritten.Syntax.Green.Children.ToArray().OfType<GreenNode>().ToArray();
        Assert.NotSame(before[0], after[0]);  // let x: rewritten
        Assert.Same(before[1], after[1]);     // let y: untouched, shared
        Assert.NotSame(before[2], after[2]);  // print x + y: rewritten ...
        GreenNode sumBefore = (GreenNode)before[2].GetChild(1), sumAfter = (GreenNode)after[2].GetChild(1);
        Assert.Same(sumBefore.GetChild(1), sumAfter.GetChild(1)); // ... but its '+' token is shared
        Assert.Same(sumBefore.GetChild(2), sumAfter.GetChild(2)); // ... and so is the operand y
        Assert.Same(before[1].GetChild(3), after[1].GetChild(3)); // the whole 2 * (3 + 4) subtree

        // The rewritten tree is a normal tree for the typed layer and the evaluator.
        Assert.Equal("renamed", rewritten.Syntax.ChildNodes().First().As<LetStmtSyntax>()!.Name.Text);
        var output = new StringWriter { NewLine = "\n" };
        new CalcEvaluator(output).Visit(rewritten);
        Assert.Equal("15\n", output.ToString());
    }

    [Fact]
    public void Rewriter_without_changes_returns_the_same_node()
    {
        SyntaxTree tree = CalcParser.Parse("let x = 1; print -x;");
        ProgramSyntax program = tree.Root.As<ProgramSyntax>()!;
        Assert.Same(program, new CalcSyntaxRewriter().Visit(program));
        Assert.Same(program, new Renamer("nothing", "else").Visit(program));
    }

    [Fact]
    public void Rewriter_can_remove_nodes()
    {
        SyntaxTree tree = CalcParser.Parse("let x = 1; print x; let y = 2; print y;");
        ISyntaxWrapper rewritten = new PrintRemover().Visit(tree.Root)!;
        Assert.Equal("let x = 1; let y = 2;", rewritten.Syntax.ToFullString());
        Assert.Same(tree.Root.Green.GetChild(0), rewritten.Syntax.Green.GetChild(0));
        Assert.Same(tree.Root.Green.GetChild(2), rewritten.Syntax.Green.GetChild(1));
    }

    // ---- helpers

    private static (string Ext, Func<string, SyntaxTree> Parse, Func<SyntaxNode, SyntaxWrapper?> Wrap) Sample(string sample) => sample switch
    {
        "Calc" => ("calc", CalcParser.Parse, CalcParser.Wrap),
        "Json" => ("json", JsonParser.Parse, JsonParser.Wrap),
        _ => ("mc", MC.MiniCParser.Parse, MC.MiniCParser.Wrap),
    };
}
