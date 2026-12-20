extern alias Generator;

using System.Linq;
using Xunit;

namespace Alegria.Tests.Generator;

/// <summary>AL01xx (lexer) and AL02xx (DSL) diagnostics, each with a source location.</summary>
public class GeneratorDiagnosticTests
{
    private const string Usings = "using System; using System.Text.RegularExpressions; using Alegria; namespace T;\n";

    // A small valid grammar; each test changes one piece of it.
    private static string Lexer(string members = "", string methods = "", string lexerModifiers = "public partial") => Usings + $$"""
        public enum Tok
        {
            [Literal("+")] Plus,
            [Literal("(")] LParen,
            [Literal(")")] RParen,
            [Keyword("let")] Let,
            [Pattern(Keywords = true)] Ident,
            [Trivia] Ws,
            {{members}}
            [EndOfInput] Eof,
            [ErrorToken] Error,
        }

        [Lexer<Tok>]
        {{lexerModifiers}} class Lx
        {
            [Token<Tok>(Tok.Ident)] [GeneratedRegex(@"\G[a-z]+")] private static partial Regex IdentRe();
            [Token<Tok>(Tok.Ws)] [GeneratedRegex(@"\G\s+")] private static partial Regex WsRe();
            {{methods}}
        }
        """;

    private static string Parser(string rules) => Usings + $$"""
        using static T.Tok;
        [Parser<Lx>]
        public partial class Px : Grammar<Tok>
        {
            private Px(TokenBuffer t, GrammarInfo i) : base(t, i) { }
            {{rules}}
        }
        """;

    private const string GoodRules = "static Rule Start => Many(Token(Ident) | Token(Let)) + EndOfInput;";

    private static string[] Ids(string lexer, string rules = GoodRules) => GeneratorHarness.DiagnosticIds(lexer, Parser(rules));

    [Fact]
    public void Valid_grammar_has_no_diagnostics() => Assert.Empty(Ids(Lexer()));

    [Fact]
    public void Diagnostics_carry_source_locations()
    {
        var d = GeneratorHarness.Diagnostics(Lexer(members: "[Pattern] Num,"), Parser(GoodRules)).Single();
        Assert.Equal("AL0101", d.Id);
        // Pipeline models hold no Location (section 17), so diagnostics point at path and span.
        Assert.EndsWith(".cs", d.Location.GetLineSpan().Path);
        Assert.Equal("Num", GeneratorHarness.TextAt(d));
    }

    [Theory]
    [InlineData("AL0101", "[Pattern] Num,", "")]
    [InlineData("AL0102", "", "[Token<Tok>(Tok.Plus)] [GeneratedRegex(@\"\\G\\+\")] private static partial Regex PlusRe();")]
    [InlineData("AL0103", "", "[Token<Other>(Other.A)] [GeneratedRegex(@\"\\Ga\")] private static partial Regex ARe(); } public enum Other { A } partial class Lx {")]
    [InlineData("AL0104", "[Literal(\"-\")] [Trivia] Both,", "")]
    [InlineData("AL0105", "[Literal(\"-\")] Big = 600,", "")]
    [InlineData("AL0106", "[Pattern] Num,", "[Token<Tok>(Tok.Num)] [GeneratedRegex(@\"\\d+\")] private static partial Regex NumRe();")]
    [InlineData("AL0107", "[Literal(\"+\")] Plus2,", "")]
    [InlineData("AL0108", "[Keyword(\"x1\")] X1,", "")]
    [InlineData("AL0110", "[Pattern] Num,", "[Token<Tok>(Tok.Num)] [GeneratedRegex(@\"\\G(?i)abc\")] private static partial Regex NumRe();")]
    [InlineData("AL0113", "[External] Raw,", "")]
    public void Lexer_diagnostics(string id, string members, string methods) =>
        Assert.Contains(id, Ids(Lexer(members, methods)));

    [Fact]
    public void AL0109_needs_end_and_error_tokens()
    {
        string lexer = Lexer().Replace("[EndOfInput] Eof,", "");
        Assert.Contains("AL0109", Ids(lexer, "static Rule Start => Many(Token(Ident));"));
    }

    [Fact]
    public void AL0111_lexer_must_be_partial() => Assert.Contains("AL0111", Ids(Lexer(lexerModifiers: "public"), GoodRules));

    [Fact]
    public void AL0112_brackets_must_name_literals() =>
        Assert.Contains("AL0112", Ids(Lexer().Replace("[Lexer<Tok>]", "[Lexer<Tok>] [Brackets(\"[\", \"]\")]")));

    [Theory]
    [InlineData("AL0201", "static Rule Start => Many(Token(Ident)) + Helper(); static Rule Helper() => Token(Ident);")]
    [InlineData("AL0201", "static Rule Start => Many(Token(Ident)) + (DateTime.Now.Second > 3 ? Token(Ident) : Token(Let));")]
    [InlineData("AL0202", "Rule Start => Many(Token(Ident));")]
    [InlineData("AL0202", "static Rule Start { get { return Many(Token(Ident)); } }")]
    [InlineData("AL0203", "static Rule Start => Many(Inner); static Rule Inner => External(first: [Ident]);")]
    [InlineData("AL0203", "static Rule Start => Many(Token(Ident)); void ParseStart(in TokenSet recovery) { }")]
    [InlineData("AL0204", "static Rule Start => Many(Token(Ident | Let));")]
    public void Dsl_diagnostics(string id, string rules)
    {
        var all = GeneratorHarness.Diagnostics(Lexer(), Parser(rules));
        Assert.True(all.Any(d => d.Id == id), string.Join("\n", all.Select(d => d.ToString())));
    }

    [Fact]
    public void AL0205_parser_token_enum_must_match_lexer()
    {
        string parser = Parser(GoodRules).Replace("Grammar<Tok>", "Grammar<Other>").Replace("using static T.Tok;", "using static T.Other;")
                        + "\npublic enum Other { [EndOfInput] E, [ErrorToken] X }";
        Assert.Contains("AL0205", GeneratorHarness.DiagnosticIds(Lexer(), parser));
    }

    [Fact]
    public void Analysis_diagnostics_are_reported_with_the_rule_location()
    {
        var d = GeneratorHarness.Diagnostics(Lexer(), Parser("static Rule Start => Many(Token(Ident)) + EndOfInput; static Rule Unused => Token(Let);"))
            .Single(x => x.Id == "AL0302");
        Assert.Equal("Unused", GeneratorHarness.TextAt(d));
    }

    [Fact]
    public void Define_is_optional_and_still_accepted()
    {
        Assert.Empty(Ids(Lexer(), "static Rule Start => Define(() => Many(Item) + EndOfInput); static Rule Item => Token(Ident) | Token(Let);"));
    }

    [Fact]
    public void Named_token_and_As_give_the_same_IR()
    {
        string Ir(string rules)
        {
            var compilation = GeneratorHarness.Compile(Lexer(), Parser(rules));
            var target = Generator::Alegria.Generator.ParserFrontEnd.Build(GeneratorHarness.Type(compilation, "T.Px"), compilation, TestContext.Current.CancellationToken);
            return Generator::Alegria.Grammar.GrammarPrinter.Print(new Generator::Alegria.Grammar.GrammarAnalysis(target.Model!));
        }
        Assert.Equal(Ir("static Rule Start => Many(Token(Ident).As(\"N\")) + EndOfInput;"),
                     Ir("static Rule Start => Many(Token(Ident, \"N\")) + EndOfInput;"));
    }

    [Fact]
    public void Named_token_needs_a_constant_name() =>
        Assert.Contains("AL0201", Ids(Lexer(), "static Rule Start => Many(Token(Ident, System.Environment.MachineName)) + EndOfInput;"));
}
