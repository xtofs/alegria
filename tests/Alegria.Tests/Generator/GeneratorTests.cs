extern alias Generator;

// Generator driver calls run synchronously in a test; cancellation tokens add nothing here.
#pragma warning disable xUnit1051

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Demo.Calc;
using Demo.Json;
using Microsoft.CodeAnalysis;
using Alegria.Grammar;
using RoslynTree = Microsoft.CodeAnalysis.SyntaxTree;
using Microsoft.CodeAnalysis.CSharp;
using Alegria.Interpreter;
using Xunit;
using G = Generator::Alegria.Grammar;
using Gen = Generator::Alegria.Generator;

namespace Alegria.Tests.Generator;

/// <summary>The generated lexers produce exactly the tokens of the interpreter and of the hand-written lexer.</summary>
public class GeneratedLexerTests
{
    private static readonly GrammarInterpreter Calc = GrammarInterpreter.Create<CalcParser>();
    private static readonly GrammarInterpreter Json = GrammarInterpreter.Create<JsonParser>();

    public static IEnumerable<object[]> CalcInputs() => SampleInputs.All("Calc", "calc").Select(x => new object[] { x.Name });

    public static IEnumerable<object[]> JsonInputs() => SampleInputs.All("Json", "json").Select(x => new object[] { x.Name });

    [Theory]
    [MemberData(nameof(CalcInputs))]
    public void Generated_Calc_lexer_matches_hand_written_and_interpreter(string name)
    {
        string text = SampleInputs.All("Calc", "calc").Single(x => x.Name == name).Text;
        string generated = Describe.Tokens(CalcLexer.Lex(text));
        Assert.Equal(Describe.Tokens(HandWrittenCalcLexer.Lex(text)), generated);
        Assert.Equal(Describe.Tokens(Calc.Lex(text)), generated);
    }

    [Theory]
    [MemberData(nameof(JsonInputs))]
    public void Generated_Json_lexer_matches_interpreter(string name)
    {
        string text = SampleInputs.All("Json", "json").Single(x => x.Name == name).Text;
        Assert.Equal(Describe.Tokens(Json.Lex(text)), Describe.Tokens(JsonLexer.Lex(text)));
    }

    [Fact]
    public void Generated_lexers_match_on_random_text()
    {
        var random = new Random(5);
        for (int i = 0; i < 2000; i++)
        {
            string calc = Mutations.RandomText(random, "let print x1 = ( ) + - * / ; // 3.5 \n\t é ٣ $ # _", 40);
            Assert.Equal(Describe.Tokens(Calc.Lex(calc)), Describe.Tokens(CalcLexer.Lex(calc)));
            Assert.Equal(Describe.Tokens(HandWrittenCalcLexer.Lex(calc)), Describe.Tokens(CalcLexer.Lex(calc)));
            string json = Mutations.RandomText(random, "{ } [ ] : , \"a\\\"b\" true false null -1.5e3 0 \n x é", 40);
            Assert.Equal(Describe.Tokens(Json.Lex(json)), Describe.Tokens(JsonLexer.Lex(json)));
        }
    }

    [Fact]
    public void Generated_Calc_lexer_source_snapshot()
    {
        GeneratorRunResult run = GeneratorHarness.Run(GeneratorHarness.Compile(GeneratorHarness.SampleSources("Calc")));
        Snapshot.Match(run.GeneratedSources.Single(s => s.HintName == "Demo.Calc.CalcLexer.Lexer.g.cs").SourceText.ToString(), "CalcLexer.g");
        Snapshot.Match(run.GeneratedSources.Single(s => s.HintName == "Demo.Calc.CalcParser.Rules.g.cs").SourceText.ToString(), "CalcParser.Rules.g");
        Snapshot.Match(run.GeneratedSources.Single(s => s.HintName == "Demo.Calc.CalcParser.Parser.g.cs").SourceText.ToString(), "CalcParser.Parser.g");
        Snapshot.Match(run.GeneratedSources.Single(s => s.HintName == "Demo.Calc.CalcParser.Syntax.g.cs").SourceText.ToString(), "CalcParser.Syntax.g");
    }

    [Fact]
    public void Generated_Json_parser_source_snapshot()
    {
        GeneratorRunResult run = GeneratorHarness.Run(GeneratorHarness.Compile(GeneratorHarness.SampleSources("Json")));
        Snapshot.Match(run.GeneratedSources.Single(s => s.HintName == "Demo.Json.JsonParser.Parser.g.cs").SourceText.ToString(), "JsonParser.Parser.g");
    }
}

/// <summary>The generator reads the same IR from syntax that the runtime lowering builds from the executed DSL.</summary>
public class GeneratorIrTests
{
    [Theory]
    [InlineData("Calc", "Demo.Calc.CalcParser", typeof(CalcParser))]
    [InlineData("Json", "Demo.Json.JsonParser", typeof(JsonParser))]
    public void Generator_IR_equals_runtime_IR(string sample, string parserName, Type parserType)
    {
        CSharpCompilation compilation = GeneratorHarness.Compile(GeneratorHarness.SampleSources(sample));
        var target = Gen.ParserFrontEnd.Build(GeneratorHarness.Type(compilation, parserName), compilation, TestContext.Current.CancellationToken);
        Assert.Empty(target.Diagnostics.Where(d => d.Severity == G.GrammarSeverity.Error).Select(d => d.Id + " " + d.Message));
        string generated = G.GrammarPrinter.Print(new G.GrammarAnalysis(target.Model!));
        string runtime = GrammarPrinter.Print(new GrammarAnalysis(RuntimeLowering.Lower(parserType).Model));
        Assert.Equal(runtime, generated);
    }

    [Fact]
    public void Sample_compilations_have_no_generator_diagnostics()
    {
        foreach (string sample in new[] { "Calc", "Json" })
        {
            GeneratorRunResult run = GeneratorHarness.Run(GeneratorHarness.Compile(GeneratorHarness.SampleSources(sample)));
            Assert.Empty(run.Diagnostics.Select(d => d.ToString()));
        }
    }
}

/// <summary>Section 17 rule 2: an edit that does not touch the grammar leaves every pipeline step cached.</summary>
public class GeneratorCachingTests
{
    [Fact]
    public void Unrelated_edit_keeps_lexer_and_parser_steps_cached()
    {
        CSharpCompilation compilation = GeneratorHarness.Compile(GeneratorHarness.SampleSources("Calc"));
        GeneratorDriver driver = GeneratorHarness.Driver().RunGenerators(compilation);

        // Add a method to an unrelated file: the syntax trees change, the grammar does not.
        RoslynTree program = compilation.SyntaxTrees.Single(t => t.FilePath.EndsWith("Program.cs", StringComparison.Ordinal));
        RoslynTree edited = program.WithChangedText(program.GetText().Replace(program.GetText().Length - 1, 0, "\n// an unrelated edit\n"));
        driver = driver.RunGenerators(compilation.ReplaceSyntaxTree(program, edited));

        GeneratorRunResult run = driver.GetRunResult().Results.Single();
        foreach (string step in new[] { Gen.ParserGenerator.LexerStep, Gen.ParserGenerator.ParserStep })
        {
            var outputs = run.TrackedSteps[step].SelectMany(s => s.Outputs).ToList();
            Assert.NotEmpty(outputs);
            Assert.All(outputs, o => Assert.True(o.Reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged, $"{step}: {o.Reason}"));
        }
        Assert.All(run.TrackedOutputSteps.SelectMany(s => s.Value).SelectMany(s => s.Outputs),
            o => Assert.True(o.Reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged, o.Reason.ToString()));
    }

    [Fact]
    public void Grammar_edit_reruns_the_parser_step()
    {
        CSharpCompilation compilation = GeneratorHarness.Compile(GeneratorHarness.SampleSources("Calc"));
        GeneratorDriver driver = GeneratorHarness.Driver().RunGenerators(compilation);
        RoslynTree grammar = compilation.SyntaxTrees.Single(t => System.IO.Path.GetFileName(t.FilePath) == "CalcParser.cs");
        string text = grammar.GetText().ToString().Replace("Many(Statement) + EndOfInput", "OneOrMore(Statement) + EndOfInput");
        driver = driver.RunGenerators(compilation.ReplaceSyntaxTree(grammar, grammar.WithChangedText(Microsoft.CodeAnalysis.Text.SourceText.From(text))));
        GeneratorRunResult run = driver.GetRunResult().Results.Single();
        Assert.Contains(run.TrackedSteps[Gen.ParserGenerator.ParserStep].SelectMany(s => s.Outputs), o => o.Reason == IncrementalStepRunReason.Modified);
    }

    [Fact]
    public void Models_are_equatable()
    {
        CSharpCompilation a = GeneratorHarness.Compile(GeneratorHarness.SampleSources("Calc"));
        CSharpCompilation b = GeneratorHarness.Compile(GeneratorHarness.SampleSources("Calc"));
        var la = Gen.LexerFrontEnd.Build(GeneratorHarness.Type(a, "Demo.Calc.CalcLexer"), TestContext.Current.CancellationToken);
        var lb = Gen.LexerFrontEnd.Build(GeneratorHarness.Type(b, "Demo.Calc.CalcLexer"), TestContext.Current.CancellationToken);
        Assert.Equal(la, lb);
        var pa = Gen.ParserFrontEnd.Build(GeneratorHarness.Type(a, "Demo.Calc.CalcParser"), a, TestContext.Current.CancellationToken);
        var pb = Gen.ParserFrontEnd.Build(GeneratorHarness.Type(b, "Demo.Calc.CalcParser"), b, TestContext.Current.CancellationToken);
        Assert.Equal(pa, pb);
    }
}
