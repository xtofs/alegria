using System;
using System.Linq;
using Demo.Json;
using Alegria.Interpreter;
using Xunit;

namespace Alegria.Tests.Json;

/// <summary>M2 acceptance: the interpreter parses the Json samples (written only in the DSL).</summary>
public class JsonInterpreterTests
{
    private static readonly GrammarInterpreter Json = GrammarInterpreter.Create<JsonParser>();

    public static TheoryData<string> ValidInputs() => new(SampleInputs.Names("Json", "valid", "json"));
    public static TheoryData<string> BrokenInputs() => new(SampleInputs.Names("Json", "broken", "json"));

    [Theory]
    [MemberData(nameof(ValidInputs))]
    public void Valid_inputs_parse_without_diagnostics(string name)
    {
        string source = SampleInputs.Read("Json", "valid", name, "json");
        SyntaxTree tree = Json.Parse(source);
        Assert.Empty(tree.Diagnostics);
        ParseInvariants.AssertHold(source, tree);
        Snapshot.Match(Describe.Tree(tree), "Json." + name);
    }

    [Theory]
    [MemberData(nameof(BrokenInputs))]
    public void Broken_inputs_recover_with_diagnostics(string name)
    {
        string source = SampleInputs.Read("Json", "broken", name, "json");
        SyntaxTree tree = Json.Parse(source);
        Assert.NotEmpty(tree.Diagnostics);
        ParseInvariants.AssertHold(source, tree);
        Snapshot.Match(Describe.Tree(tree), "Json." + name);
    }

    [Fact]
    public void Mutations_and_random_text_keep_the_invariants()
    {
        var random = new Random(2026);
        string[] vocabulary = ["{", "}", "[", "]", ":", ",", "true", "null", "\"s\"", "1", "-0.5e2", "x"];
        foreach (string name in SampleInputs.Names("Json", "valid", "json"))
        {
            string source = SampleInputs.Read("Json", "valid", name, "json");
            foreach (string mutated in Mutations.Of(source, Json.Lex(source), vocabulary, 300, random))
                ParseInvariants.AssertHold(mutated, Json.Parse(mutated));
        }
        for (int i = 0; i < 2000; i++)
        {
            string text = Mutations.RandomText(random, "{}[]:,\"\\ab01-.eE truefalsn\n", 40);
            ParseInvariants.AssertHold(text, Json.Parse(text));
        }
    }

    [Fact]
    public void Separated_lists_report_a_missing_element_once()
    {
        SyntaxTree tree = Json.Parse("[1, , 2]");
        Diagnostic d = Assert.Single(tree.Diagnostics);
        Assert.Equal("expected value, found ','", d.Message);
    }
}
