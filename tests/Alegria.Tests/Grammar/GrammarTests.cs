using System;
using System.Linq;
using Demo.Calc;
using Demo.Json;
using Alegria.Grammar;
using Alegria.Interpreter;
using Xunit;

namespace Alegria.Tests.Grammar;

public class FirstCharsTests
{
    [Theory]
    [InlineData(@"\G\d+(?:\.\d+)?", @"\d", false)]
    [InlineData(@"\G[A-Za-z_]\w*", "[A-Z_a-z]", false)]
    [InlineData(@"\G//[^\n]*", "[/]", false)]
    [InlineData(@"\G-?(?:0|[1-9][0-9]*)", @"[\-0-9]", false)]
    [InlineData(@"\Ga?b*c", "[a-c]", false)]
    [InlineData(@"\G(?<n>x|y)z", "[xy]", false)]
    [InlineData(@"\G[^a]", "[^a]", false)]
    [InlineData(@"\G(?=a)a", "[a]", false)]
    [InlineData(@"\G/\*(?:[^*]|\*(?!/))*\*/", "[/]", false)]
    [InlineData(@"\G(?<!x)(?!b)[a-c]", "[a-c]", false)]
    [InlineData(@"\G\p{L}+", @"[\s\S]", true)]
    [InlineData(@"\G(?i)abc", @"[\s\S]", true)]
    [InlineData(@"\G[a-c-]", @"[\-a-c]", false)]
    [InlineData(@"\G\x41B", "[A]", false)]
    [InlineData(@"\G[ \t\r\n]+", @"[\t\n\r ]", false)]
    [InlineData(@"\G[^""\\$\r\n]", @"[^\n\r""$\\]", false)]
    [InlineData(@"\G\s+", @"\s", false)]
    [InlineData(@"\G[\w$]", @"[\w$]", false)]
    public void Computes_first_characters_from_the_regex_subset(string pattern, string expected, bool fellBack)
    {
        FirstCharsResult result = FirstChars.Compute(pattern);
        Assert.Equal(expected, result.Set.ToString());
        Assert.Equal(fellBack, result.FellBack);
    }

    [Fact]
    public void Whitespace_class_includes_non_ascii_whitespace()
    {
        CharSet ws = FirstChars.Compute(@"\G\s+").Set;
        Assert.True(ws.Contains(' '));
        Assert.True(ws.Contains(' '));
        Assert.False(ws.Contains('a'));
        Assert.False(ws.Contains('é'));
    }
}

public class AnalysisTests
{
    private static readonly GrammarAnalysis Calc = GrammarInterpreter.Create<CalcParser>().Analysis;

    private static ushort[] Kinds(params CalcToken[] tokens) => tokens.Select(t => (ushort)t).OrderBy(k => k).ToArray();

    [Fact]
    public void First_sets_of_calc_rules()
    {
        Assert.Equal(Kinds(CalcToken.Let, CalcToken.Print), Calc.RuleFirst("Statement").ToArray());
        Assert.Equal(Kinds(CalcToken.Minus, CalcToken.LParen, CalcToken.Number, CalcToken.Ident), Calc.RuleFirst("Expr").ToArray());
        Assert.Equal(Kinds(CalcToken.Let, CalcToken.Print, CalcToken.EndOfInput), Calc.RuleFirst("Program").ToArray());
        Assert.False(Calc.IsRuleNullable("Program"));
    }

    [Fact]
    public void Follow_sets_of_calc_rules()
    {
        Assert.Equal(Kinds(CalcToken.Let, CalcToken.Print, CalcToken.EndOfInput), Calc.RuleFollow("Statement").ToArray());
        Assert.Equal(Kinds(CalcToken.RParen, CalcToken.Semi), Calc.RuleFollow("Expr").ToArray());
        Assert.Equal(Kinds(CalcToken.Semi), Calc.CallRecovery("Statement").ToArray());
    }

    [Fact]
    public void Lowering_lifts_rule_modifiers_and_keeps_rule_references()
    {
        RuleModel statement = Calc.Rule("Statement");
        Assert.True(statement.ProducesNoNode);
        Assert.Equal("statement", statement.Label);
        Assert.Equal(new[] { "Semi" }, statement.SyncTokens);
        var choice = Assert.IsType<Choice>(statement.Body);
        Assert.Equal(new[] { "LetStmt", "PrintStmt" }, choice.Alternatives.Select(a => Assert.IsType<RuleRef>(a).Name));
        Assert.Equal("expression", Calc.Rule("Expr").Label);
    }

    [Fact]
    public void Lexer_model_reads_attributes_and_regexes()
    {
        LexerModel lexer = Calc.Grammar.Lexer;
        TokenModel number = lexer.Tokens.Single(t => t.Name == "Number");
        Assert.Equal(TokenKind.Pattern, number.Kind);
        Assert.Equal(@"\G\d+(?:\.\d+)?", number.Pattern);
        Assert.Equal("Number", number.RegexMethod);
        Assert.True(lexer.Tokens.Single(t => t.Name == "Ident").Keywords);
        Assert.Equal("'let'", lexer.Tokens.Single(t => t.Name == "Let").DisplayName);
        Assert.Equal(new BracketModel("LParen", "RParen"), Assert.Single(lexer.Brackets));
    }

    [Fact]
    public void Lowering_is_deterministic_and_has_value_equality()
    {
        GrammarModel a = RuntimeLowering.Lower(typeof(CalcParser)).Model;
        GrammarModel b = RuntimeLowering.Lower(typeof(CalcParser)).Model;
        Assert.NotSame(a, b);
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, RuntimeLowering.Lower(typeof(JsonParser)).Model);
    }

    private sealed class WithoutDefine : Alegria.Grammar<CalcToken>
    {
        private WithoutDefine() : base(null!, null!) { }
        static Rule Program => Token(CalcToken.Let) + Token(CalcToken.Semi);
    }

    [Fact]
    public void Rules_without_define_are_rejected_with_a_clear_message()
    {
        var e = Assert.Throws<ArgumentException>(() => RuntimeLowering.Lower(typeof(WithoutDefine)));
        Assert.Contains("has no [Parser<TLexer>] attribute", e.Message);
    }

    [Parser<CalcLexer>]
    private sealed class PlainRule : Alegria.Grammar<CalcToken>
    {
        private PlainRule() : base(null!, null!) { }
        static Rule Program => Token(CalcToken.Let) + Token(CalcToken.Semi);
    }

    [Fact]
    public void Plain_rule_properties_are_rejected_until_m5()
    {
        var e = Assert.Throws<ArgumentException>(() => RuntimeLowering.Lower(typeof(PlainRule)));
        Assert.Contains("Define(() => ...)", e.Message);
    }
}

public class GrammarPrinterTests
{
    [Fact]
    public void Calc_ir_dump() =>
        Snapshot.Match(GrammarPrinter.Dump(GrammarInterpreter.Create<CalcParser>().Analysis), "Ir.Calc");

    [Fact]
    public void Json_ir_dump() =>
        Snapshot.Match(GrammarPrinter.Dump(GrammarInterpreter.Create<JsonParser>().Analysis), "Ir.Json");

    [Fact]
    public void Interpreter_dumps_the_ir()
    {
        GrammarInterpreter json = GrammarInterpreter.Create<JsonParser>();
        var stdout = new System.IO.StringWriter { NewLine = "\n" };
        json.DumpGrammar(stdout);
        Assert.StartsWith("grammar JsonParser namespace Demo.Json ;\n", stdout.ToString());
    }
}
