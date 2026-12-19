using System;
using System.Linq;
using System.Text;
using Demo.MiniC;
using Alegria.Interpreter;
using Xunit;

namespace Alegria.Tests.MiniC;

/// <summary>
/// M7 acceptance (section 10): a corpus of broken MiniC inputs. On every input the generated and
/// the interpreted parser agree exactly, the invariants hold, and the diagnostics match a reviewed
/// snapshot that shows each message under the source line it points at.
/// </summary>
public class MiniCRecoveryTests
{
    private static readonly GrammarInterpreter MiniC = GrammarInterpreter.Create<MiniCParser>();

    private static readonly string[] Vocabulary =
    [
        "fn", "let", "if", "else", "while", "return", "struct", "x", "f", "1", "\"s\"", "\"a ${b} c\"",
        "(", ")", "{", "}", ",", ";", ":", ".", "->", "=", "+", "*", "==", "&&", "!", "-", "@",
    ];

    public static TheoryData<string> Valid() => new(SampleInputs.Names("MiniC", "valid", "mc"));

    public static TheoryData<string> Broken() => new(SampleInputs.Names("MiniC", "broken", "mc"));

    [Fact]
    public void Corpus_has_at_least_50_broken_inputs() => Assert.True(Broken().Count >= 50);

    [Fact]
    public void Grammar_has_no_analysis_diagnostics() => Assert.Empty(MiniC.Diagnostics.Select(d => d.ToString()));

    [Theory]
    [MemberData(nameof(Valid))]
    public void Valid_inputs_parse_without_diagnostics(string name)
    {
        string source = SampleInputs.Read("MiniC", "valid", name, "mc");
        SyntaxTree tree = AssertAgree(source);
        Assert.Empty(tree.Diagnostics.Select(d => d.ToString()));
        Snapshot.Match(Describe.Tree(tree), "valid." + name);
    }

    [Theory]
    [MemberData(nameof(Broken))]
    public void Broken_inputs_recover(string name)
    {
        string source = SampleInputs.Read("MiniC", "broken", name, "mc");
        SyntaxTree tree = AssertAgree(source);
        Assert.NotEmpty(tree.Diagnostics);
        Snapshot.Match(Annotate(source, tree), "broken." + name);
    }

    [Fact]
    public void Mutations_and_random_text_agree_and_keep_the_invariants()
    {
        var random = new Random(77);
        int cases = 0;
        foreach (var (_, text) in SampleInputs.All("MiniC", "mc"))
        {
            foreach (string mutated in Mutations.Of(text, MiniCLexer.Lex(text), Vocabulary, 120, random))
            {
                AssertAgree(mutated);
                cases++;
            }
        }
        for (int i = 0; i < 2000; i++, cases++)
            AssertAgree(Mutations.RandomText(random, "fn let if while return x f 1 \"${}\\ (){},;:.->=+*!&|@\n", 60));
        Assert.True(cases >= 8000, $"only {cases} cases");
    }

    private static SyntaxTree AssertAgree(string source)
    {
        TokenBuffer tokens = MiniCLexer.Lex(source);
        Assert.Equal(Describe.Tokens(MiniC.Lex(source)), Describe.Tokens(tokens));
        SyntaxTree generated = MiniCParser.Parse(tokens, out EventBuffer generatedEvents);
        SyntaxTree interpreted = MiniC.Parse(tokens, out EventBuffer interpretedEvents);
        Assert.Equal(Describe.Events(interpretedEvents), Describe.Events(generatedEvents));
        Assert.Equal(Describe.Tree(interpreted), Describe.Tree(generated));
        ParseInvariants.AssertHold(source, generated);
        return generated;
    }

    // The source with each diagnostic printed under the line it points at, then a summary of the
    // error nodes and missing tokens of the tree.
    private static string Annotate(string source, SyntaxTree tree)
    {
        var sb = new StringBuilder();
        var printed = new System.Collections.Generic.HashSet<Diagnostic>();
        string[] lines = source.Split('\n');
        int lineStart = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            int lineEnd = lineStart + lines[i].Length;
            bool last = i == lines.Length - 1;
            if (!(last && lines[i].Length == 0))
                sb.Append($"{i + 1,3} | ").Append(lines[i]).Append('\n');
            foreach (Diagnostic d in tree.Diagnostics)
            {
                int start = d.Span.Start;
                if (printed.Contains(d) || start < lineStart || (start > lineEnd && !last)) continue;
                printed.Add(d);
                int col = Math.Min(start, lineEnd) - lineStart;
                int width = Math.Max(1, Math.Min(d.Span.Length, lineEnd - start));
                sb.Append("    | ").Append(' ', col).Append('^', width).Append(' ').Append(d.Id).Append(": ").Append(d.Message).Append('\n');
            }
            lineStart = lineEnd + 1;
        }
        sb.Append("--- recovery\n");
        foreach (SyntaxNode n in tree.Root.DescendantNodesAndSelf().Where(n => n.IsError))
            sb.Append($"error node {n.Span}: \"{Escape(n.ToFullString())}\"\n");
        foreach (SyntaxToken t in tree.Root.DescendantTokens().Where(t => t.IsMissing))
            sb.Append($"missing {tree.Info.TokenKindName(t.Kind)} at {t.Span.Start} in {tree.Info.NodeKindName(t.Parent.Kind)}\n");
        return sb.ToString();
    }

    private static string Escape(string s) => s.Replace("\n", "\\n").Replace("\r", "\\r");
}
