using System;
using System.Collections.Generic;
using System.Linq;
using Demo.Calc;
using Alegria.Interpreter;
using Xunit;

namespace Alegria.Tests.Interpreter;

/// <summary>
/// M2 acceptance: the interpreter running the Calc DSL grammar produces token buffers, event
/// streams, diagnostics and trees identical to the hand-written M1 parser.
/// </summary>
public class CalcDifferentialTests
{
    private static readonly GrammarInterpreter Calc = GrammarInterpreter.Create<CalcParser>();

    private static readonly string[] Vocabulary =
        ["+", "-", "*", "/", "(", ")", "=", ";", "let", "print", "7", "2.5", "v", "// c", "$", "@@"];

    public static TheoryData<string> AllInputs() => new(SampleInputs.All("Calc", "calc").Select(x => x.Name));

    [Theory]
    [MemberData(nameof(AllInputs))]
    public void Sample_inputs_match_the_hand_written_parser(string name)
    {
        string source = SampleInputs.All("Calc", "calc").Single(x => x.Name == name).Text;
        AssertIdentical(source);
    }

    [Fact]
    public void Mutated_inputs_match_the_hand_written_parser()
    {
        var random = new Random(1219);
        int cases = 0;
        foreach (var (_, text) in SampleInputs.All("Calc", "calc"))
        {
            foreach (string mutated in Mutations.Of(text, CalcLexer.Lex(text), Vocabulary, 200, random))
            {
                AssertIdentical(mutated);
                cases++;
            }
        }
        Assert.True(cases >= 2000, $"only {cases} cases");
    }

    [Fact]
    public void Random_text_matches_the_hand_written_parser()
    {
        var random = new Random(7);
        for (int i = 0; i < 3000; i++)
            AssertIdentical(Mutations.RandomText(random, "letprint xyz_0123456789.+-*/()=;$@# \n\t ٣//", 50));
    }

    [Fact]
    public void Node_kinds_match_the_hand_written_syntax_kinds()
    {
        string[] expected = Enum.GetNames<CalcSyntaxKind>().Skip(1).ToArray();
        Assert.Equal(expected, Calc.Analysis.NodeKinds);
    }

    private static void AssertIdentical(string source)
    {
        TokenBuffer expectedTokens = CalcLexer.Lex(source);
        TokenBuffer actualTokens = Calc.Lex(source);
        Assert.Equal(Describe.Tokens(expectedTokens), Describe.Tokens(actualTokens));

        SyntaxTree expected = HandWrittenCalcParser.Parse(expectedTokens, out EventBuffer expectedEvents);
        SyntaxTree actual = Calc.Parse(actualTokens, out EventBuffer actualEvents);
        Assert.Equal(Describe.Events(expectedEvents), Describe.Events(actualEvents));
        Assert.Equal(Describe.Tree(expected), Describe.Tree(actual));
        ParseInvariants.AssertHold(source, actual);
    }
}
