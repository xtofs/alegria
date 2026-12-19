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
    [InlineData(@"\G\d+(?:\.\d+)?", "[0-9 +Digit]", false)]
    [InlineData(@"\G[A-Za-z_]\w*", "[A-Z_a-z]", false)]
    [InlineData(@"\G//[^\n]*", "[/]", false)]
    [InlineData(@"\G-?(?:0|[1-9][0-9]*)", "[-0-9]", false)]
    [InlineData(@"\Ga?b*c", "[a-c]", false)]
    [InlineData(@"\G(?<n>x|y)z", "[x-y]", false)]
    [InlineData(@"\G[^a]", @"[\x00-`b-\x7F +Any]", false)]
    [InlineData(@"\G(?=a)a", "[a]", false)]
    [InlineData(@"\G/\*(?:[^*]|\*(?!/))*\*/", "[/]", false)]
    [InlineData(@"\G(?<!x)(?!b)[a-c]", "[a-c]", false)]
    [InlineData(@"\G\p{L}+", "any", true)]
    [InlineData(@"\G(?i)abc", "any", true)]
    [InlineData(@"\G[a-c-]", "[-a-c]", false)]
    [InlineData(@"\G\x41B", "[A]", false)]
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
    public void Driver_prints_the_ir_for_dash_dash_ir()
    {
        GrammarInterpreter json = GrammarInterpreter.Create<JsonParser>();
        var stdout = new System.IO.StringWriter { NewLine = "\n" };
        int exit = ParserDriver.Run(json.Parse, ["--ir"], System.IO.TextReader.Null, stdout, System.IO.TextWriter.Null, json.DumpGrammar);
        Assert.Equal(0, exit);
        Assert.StartsWith("Grammar Demo.Json.JsonParser  start: Document\n", stdout.ToString());
    }

    [Fact]
    public void Driver_without_a_grammar_rejects_dash_dash_ir()
    {
        var stderr = new System.IO.StringWriter();
        int exit = ParserDriver.Run(HandWrittenCalcParser.Parse, ["--ir"], System.IO.TextReader.Null, System.IO.TextWriter.Null, stderr);
        Assert.Equal(2, exit);
        Assert.Contains("--ir needs a grammar", stderr.ToString());
    }
}

public class DriverEventsTests
{
    [Fact]
    public void Driver_prints_the_event_buffer_for_dash_dash_events()
    {
        var stdout = new System.IO.StringWriter { NewLine = "\n" };
        int exit = ParserDriver.Run(HandWrittenCalcParser.Parse, ["--text", "print 1;", "--events"], System.IO.TextReader.Null, stdout,
            System.IO.TextWriter.Null, dumpGrammar: null,
            (string source, out EventBuffer events) => HandWrittenCalcParser.Parse(CalcLexer.Lex(source), out events));
        Assert.Equal(0, exit);
        Assert.StartsWith("0: Start Program\n1: Start PrintStmt\n2: Token Print #0 \"print\"\n", stdout.ToString());
    }

    [Fact]
    public void Driver_without_an_event_parser_rejects_dash_dash_events()
    {
        var stderr = new System.IO.StringWriter();
        int exit = ParserDriver.Run(HandWrittenCalcParser.Parse, ["--text", "print 1;", "--events"], System.IO.TextReader.Null, System.IO.TextWriter.Null, stderr);
        Assert.Equal(2, exit);
        Assert.Contains("--events needs a parser", stderr.ToString());
    }
}
