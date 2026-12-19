using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Alegria.Interpreter;
using Xunit;
using static Alegria.Tests.Analysis.ListToken;

namespace Alegria.Tests.Analysis;

public enum ListToken : ushort
{
    [Literal(",")] Comma, [Literal(".")] Dot, [Literal("(")] LParen, [Literal(")")] RParen,
    [Pattern] Name,
    [Trivia] Whitespace,
    [EndOfInput] EndOfInput,
    [ErrorToken] Error,
}

[Lexer<ListToken>]
public partial class ListLexer
{
    [Token<ListToken>(Name)] [GeneratedRegex(@"\G[a-z]+")] private static partial Regex NameRegex();
    [Token<ListToken>(Whitespace)] [GeneratedRegex(@"\G\s+")] private static partial Regex Ws();
}

/// <summary>Member access and calls written with direct left recursion, as a user would without Pratt.</summary>
[Parser<ListLexer>]
public partial class AccessParser : Grammar<ListToken>
{
    private AccessParser() : base(null!, null!) { }

    static Rule Program => Define(() => Access + EndOfInput);
    static Rule Access  => Define(() => Access + Token(Dot) + Token(Name, "Member")
                                      | Access + Token(LParen) + Token(RParen)
                                      | Token(Name));
}

/// <summary>Two alternatives that start with the same token: an LL(1) conflict.</summary>
[Parser<ListLexer>]
public partial class ConflictParser : Grammar<ListToken>
{
    private ConflictParser() : base(null!, null!) { }

    static Rule Program => Define(() => (Token(Name) + Token(Comma) | Token(Name) + Token(Dot)) + EndOfInput);
}

/// <summary>Indirect left recursion.</summary>
[Parser<ListLexer>]
public partial class IndirectParser : Grammar<ListToken>
{
    private IndirectParser() : base(null!, null!) { }

    static Rule Program => Define(() => A + EndOfInput);
    static Rule A => Define(() => B + Token(Dot) | Token(Name));
    static Rule B => Define(() => A + Token(Comma));
}

public class LeftRecursionInterpreterTests
{
    private static readonly GrammarInterpreter Access = GrammarInterpreter.Create<AccessParser>();

    [Fact]
    public void Left_recursive_rule_builds_a_left_associative_tree()
    {
        SyntaxTree tree = Access.Parse("a.b().c");
        Assert.Empty(tree.Diagnostics);
        Snapshot.Match(Describe.Tree(tree), "LeftRecursion.access");
    }

    [Fact]
    public void Left_recursive_rule_recovers_and_keeps_the_invariants()
    {
        foreach (string source in new[] { "a.", "a..b", "a.(", "(", "a b", ".a", "a.b(.c)" })
        {
            SyntaxTree tree = Access.Parse(source);
            Assert.NotEmpty(tree.Diagnostics);
            ParseInvariants.AssertHold(source, tree);
        }
    }

    [Fact]
    public void Ir_dump_shows_the_rewrite() =>
        Assert.Contains("LeftRecursive  (rewritten from direct left recursion)", GrammarPrinterOutput(Access));

    [Fact]
    public void Grammars_with_errors_are_refused()
    {
        var conflict = Assert.Throws<GrammarException>(() => GrammarInterpreter.Create<ConflictParser>());
        Assert.Equal("AL0304", Assert.Single(conflict.Diagnostics).Id);
        Assert.Contains("Grammar 'ConflictParser' has errors:", conflict.Message);

        var indirect = Assert.Throws<GrammarException>(() => GrammarInterpreter.Create<IndirectParser>());
        Assert.Equal("AL0303", Assert.Single(indirect.Diagnostics).Id);
    }

    private static string GrammarPrinterOutput(GrammarInterpreter g)
    {
        var writer = new StringWriter();
        g.DumpGrammar(writer);
        return writer.ToString();
    }
}
