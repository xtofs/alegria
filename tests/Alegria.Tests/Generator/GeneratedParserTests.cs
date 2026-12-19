using System;
using System.Linq;
using Demo.Calc;
using Demo.Json;
using Alegria.Interpreter;
using Xunit;

namespace Alegria.Tests.Generator;

/// <summary>
/// M6 acceptance: the generated Calc and Json parsers produce event streams, trees and
/// diagnostics identical to the interpreter (and, for Calc, to the hand-written M1 parser).
/// </summary>
public class GeneratedParserTests
{
    private static readonly GrammarInterpreter Calc = GrammarInterpreter.Create<CalcParser>();
    private static readonly GrammarInterpreter Json = GrammarInterpreter.Create<JsonParser>();

    private static readonly string[] CalcVocabulary =
        ["+", "-", "*", "/", "(", ")", "=", ";", "let", "print", "7", "2.5", "v", "// c", "$", "@@"];

    private static readonly string[] JsonVocabulary =
        ["{", "}", "[", "]", ":", ",", "\"k\"", "1", "-2.5e3", "true", "false", "null", "x", "@"];

    public static TheoryData<string> CalcInputs() => new(SampleInputs.All("Calc", "calc").Select(x => x.Name));

    public static TheoryData<string> JsonInputs() => new(SampleInputs.All("Json", "json").Select(x => x.Name));

    [Theory]
    [MemberData(nameof(CalcInputs))]
    public void Calc_sample_inputs_match(string name) =>
        AssertCalc(SampleInputs.All("Calc", "calc").Single(x => x.Name == name).Text);

    [Theory]
    [MemberData(nameof(JsonInputs))]
    public void Json_sample_inputs_match(string name) =>
        AssertJson(SampleInputs.All("Json", "json").Single(x => x.Name == name).Text);

    [Fact]
    public void Mutated_and_random_inputs_match()
    {
        var random = new Random(612);
        int cases = 0;
        foreach (var (_, text) in SampleInputs.All("Calc", "calc"))
            foreach (string mutated in Mutations.Of(text, CalcLexer.Lex(text), CalcVocabulary, 200, random))
            {
                AssertCalc(mutated);
                cases++;
            }
        foreach (var (_, text) in SampleInputs.All("Json", "json"))
            foreach (string mutated in Mutations.Of(text, JsonLexer.Lex(text), JsonVocabulary, 200, random))
            {
                AssertJson(mutated);
                cases++;
            }
        for (int i = 0; i < 2000; i++)
        {
            AssertCalc(Mutations.RandomText(random, "letprint xyz_0123456789.+-*/()=;$@# \n\t ٣//", 50));
            AssertJson(Mutations.RandomText(random, "{}[]:,\"\\ab01-.eE truefalsn\n", 40));
            cases += 2;
        }
        Assert.True(cases >= 6000, $"only {cases} cases");
    }

    [Fact]
    public void Generated_IR_dump_matches_the_interpreter()
    {
        var generated = new System.IO.StringWriter { NewLine = "\n" };
        CalcParser.DumpGrammar(generated);
        var interpreted = new System.IO.StringWriter { NewLine = "\n" };
        Calc.DumpGrammar(interpreted);
        Assert.Equal(interpreted.ToString(), generated.ToString());
    }

    [Fact]
    public void Generated_node_kinds_match_the_analysis()
    {
        Assert.Equal(Calc.Analysis.NodeKinds, Enum.GetNames<CalcParser.SyntaxKind>().Skip(1));
        Assert.Equal(Json.Analysis.NodeKinds, Enum.GetNames<JsonParser.SyntaxKind>().Skip(1));
    }

    private static void AssertCalc(string source)
    {
        TokenBuffer tokens = CalcLexer.Lex(source);
        SyntaxTree generated = CalcParser.Parse(tokens, out EventBuffer generatedEvents);
        SyntaxTree interpreted = Calc.Parse(tokens, out EventBuffer interpretedEvents);
        SyntaxTree handWritten = HandWrittenCalcParser.Parse(tokens, out _);
        Assert.Equal(Describe.Events(interpretedEvents), Describe.Events(generatedEvents));
        Assert.Equal(Describe.Tree(interpreted), Describe.Tree(generated));
        Assert.Equal(Describe.Tree(handWritten), Describe.Tree(generated));
        ParseInvariants.AssertHold(source, generated);
    }

    private static void AssertJson(string source)
    {
        TokenBuffer tokens = JsonLexer.Lex(source);
        SyntaxTree generated = JsonParser.Parse(tokens, out EventBuffer generatedEvents);
        SyntaxTree interpreted = Json.Parse(tokens, out EventBuffer interpretedEvents);
        Assert.Equal(Describe.Events(interpretedEvents), Describe.Events(generatedEvents));
        Assert.Equal(Describe.Tree(interpreted), Describe.Tree(generated));
        ParseInvariants.AssertHold(source, generated);
    }
}
