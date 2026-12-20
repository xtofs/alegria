extern alias Generator;

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Alegria.Interpreter;
using Xunit;

#pragma warning disable xUnit1051

namespace Alegria.Tests.Generator;

/// <summary>
/// Every DSL construct (Try, Lookahead, Not, Contextual, Optional, OneOrMore, SeparatedBy with a
/// trailing separator, Node, left recursion, prefix, postfix, left and right infix, labels and
/// SyncAt) compiled through the generator, loaded, and compared with the interpreter running the
/// same grammar.
/// </summary>
public class FeatureGrammarTests
{
    private const string Source = """
        using System.Text.RegularExpressions;
        using Alegria;
        using static Feature.Tok;

        namespace Feature;

        public enum Tok
        {
            [Literal("(")] LParen, [Literal(")")] RParen, [Literal("[")] LBr, [Literal("]")] RBr,
            [Literal(",")] Comma, [Literal(";")] Semi, [Literal(".")] Dot, [Literal("!")] Bang,
            [Literal("^")] Caret, [Literal("+")] Plus, [Literal("-")] Minus, [Literal("=")] Eq,
            [Keyword("var")] Var,
            [Pattern(Keywords = true)] Ident,
            [Pattern] Num,
            [Trivia] Ws,
            [EndOfInput] Eof,
            [ErrorToken] Error,
        }

        [Lexer<Tok>]
        [Brackets("(", ")")]
        public partial class FeatureLexer
        {
            // Plain methods stand in for [GeneratedRegex]; the regex generator does not run here.
            [Token<Tok>(Tok.Ident)] [GeneratedRegex(@"\G[a-z]+")] private static Regex IdentRe() => s_ident;
            [Token<Tok>(Tok.Num)] [GeneratedRegex(@"\G[0-9]+")] private static Regex NumRe() => s_num;
            [Token<Tok>(Tok.Ws)] [GeneratedRegex(@"\G\s+")] private static Regex WsRe() => s_ws;
            private static readonly Regex s_ident = new(@"\G[a-z]+");
            private static readonly Regex s_num = new(@"\G[0-9]+");
            private static readonly Regex s_ws = new(@"\G\s+");
        }

        [Parser<FeatureLexer>]
        public partial class FeatureParser : Grammar<Tok>
        {
            static Rule Program => Many(Stmt) + EndOfInput;

            static Rule Stmt => Hidden(VarDecl
                                     | Lookahead(Contextual("get")) + Getter
                                     | Try(Assign)
                                     | ExprStmt).Label("statement").SyncAt(Semi);

            static Rule VarDecl => Token(Var) + Not(Token(Semi)) + Token(Ident, "Name")
                                 + Optional(Token(Eq) + Expr.As("Value")) + Token(Semi);
            static Rule Getter => Contextual("get") + OneOrMore(Token(Ident)) + Token(Semi);
            static Rule Assign => Token(Ident) + Token(Eq) + Expr + Token(Semi);
            static Rule ExprStmt => Expr + Token(Semi);

            static Rule Expr => Pratt(
                primary: Token(Num) | Access | Node("ListExpr", Token(LBr) + SeparatedBy(Expr, Token(Comma), allowTrailing: true) + Token(RBr))
                         | Node("ParenExpr", Token(LParen) + Expr + Token(RParen)),
                Prefix(Minus, power: 40),
                Postfix(Bang, power: 50),
                InfixRight(power: 30, Caret),
                InfixLeft(power: 10, Plus, Minus)).Label("expression");

            static Rule Access => Access + Token(Dot) + Token(Ident, "Member")
                                | Access + Token(LParen) + Args + Token(RParen)
                                | Token(Ident);
            static Rule Args => Optional(SeparatedBy(Expr, Token(Comma)));
        }
        """;

    private static readonly Lazy<Type> Parser = new(Compile);

    private static Type Compile()
    {
        CSharpCompilation compilation = GeneratorHarness.Compile(new[] { ("/src/Feature.cs", Source) });
        GeneratorDriver driver = GeneratorHarness.Driver().RunGeneratorsAndUpdateCompilation(compilation, out Compilation output, out var generatorDiagnostics);
        Assert.Empty(generatorDiagnostics.Select(d => d.ToString()));
        using var stream = new MemoryStream();
        var result = output.Emit(stream);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        Assembly assembly = Assembly.Load(stream.ToArray());
        return assembly.GetType("Feature.FeatureParser", throwOnError: true)!;
    }

    private static readonly string[] Inputs =
    [
        "var x = 1 + 2 ^ 3 ^ 4;",
        "var y;",
        "get a b c;",
        "get;",
        "a = -b.c(1, 2)!.d;",
        "a.b(1)(2)!!;",
        "[1, 2, 3,];",
        "[];",
        "(1 + 2) ^ -3;",
        "var ;",
        "var = 3;",
        "a = ;",
        "a.(1);",
        "[1 2];",
        "f(1,;",
        "get 1;",
        "1 + + 2; var z = (3;",
        "x = y = 2;",
        ")))(((;",
        "",
    ];

    private static readonly string[] Vocabulary =
        ["var", "get", "a", "1", "=", ";", "(", ")", "[", "]", ",", ".", "!", "^", "+", "-", "@"];

    [Fact]
    public void Grammar_compiles_without_diagnostics() => Assert.NotNull(Parser.Value);

    [Fact]
    public void Ir_listing_spells_every_construct()
    {
        var writer = new StringWriter { NewLine = "\n" };
        Parser.Value.GetMethod("DumpGrammar")!.Invoke(null, [writer]);
        Snapshot.Match(writer.ToString(), "FeatureGrammar.ir");
    }

    [Fact]
    public void Trees_of_the_sample_inputs()
    {
        var parse = Parser.Value.GetMethod("Parse", [typeof(string)])!;
        var all = new System.Text.StringBuilder();
        foreach (string input in Inputs)
            all.Append("=== ").Append(input).Append('\n').Append(Describe.Tree((SyntaxTree)parse.Invoke(null, [input])!)).Append('\n');
        Snapshot.Match(all.ToString(), "FeatureGrammar.trees");
    }

    [Fact]
    public void Typed_view_of_the_sample_inputs()
    {
        var parse = Parser.Value.GetMethod("Parse", [typeof(string)])!;
        var wrapMethod = Parser.Value.GetMethod("Wrap", [typeof(SyntaxNode)])!;
        SyntaxWrapper? Wrap(SyntaxNode node) => (SyntaxWrapper?)wrapMethod.Invoke(null, [node]);
        var all = new System.Text.StringBuilder();
        var random = new Random(9);
        foreach (string input in Inputs)
        {
            var tree = (SyntaxTree)parse.Invoke(null, [input])!;
            all.Append("=== ").Append(input).Append('\n').Append(Syntax.TypedDump.Of(Wrap(tree.Root)!, tree.Info, Wrap));
            foreach (string mutated in Mutations.Of(input, ((SyntaxTree)parse.Invoke(null, [input])!).Tokens, Vocabulary, 50, random))
                Syntax.TypedDump.TouchAll(((SyntaxTree)parse.Invoke(null, [mutated])!).Root, Wrap);
        }
        Snapshot.Match(all.ToString(), "FeatureGrammar.typed");
    }

    [Fact]
    public void Generated_parser_matches_the_interpreter()
    {
        Type parser = Parser.Value;
        var interpreter = GrammarInterpreter.Create(parser);
        Assert.DoesNotContain(interpreter.Diagnostics, d => d.Severity == Alegria.Grammar.GrammarSeverity.Error);
        var parse = parser.GetMethod("Parse", [typeof(TokenBuffer), typeof(EventBuffer).MakeByRefType()])!;
        var lex = parser.Assembly.GetType("Feature.FeatureLexer")!.GetMethod("Lex", [typeof(string)])!;

        var random = new Random(66);
        int cases = 0;
        foreach (string input in Inputs)
        {
            Check(input);
            TokenBuffer tokens = interpreter.Lex(input);
            foreach (string mutated in Mutations.Of(input, tokens, Vocabulary, 150, random))
                Check(mutated);
        }
        for (int i = 0; i < 2000; i++)
            Check(Mutations.RandomText(random, "var get ab 12 =;()[],.!^+-@ ", 40));
        Assert.True(cases > 4000, $"only {cases} cases");

        void Check(string source)
        {
            cases++;
            TokenBuffer generatedTokens = (TokenBuffer)lex.Invoke(null, [source])!;
            TokenBuffer tokens = interpreter.Lex(source);
            Assert.Equal(Describe.Tokens(tokens), Describe.Tokens(generatedTokens));
            object?[] args = [tokens, null];
            var generated = (SyntaxTree)parse.Invoke(null, args)!;
            SyntaxTree interpreted = interpreter.Parse(tokens, out EventBuffer interpretedEvents);
            Assert.Equal(Describe.Events(interpretedEvents), Describe.Events((EventBuffer)args[1]!));
            Assert.Equal(Describe.Tree(interpreted), Describe.Tree(generated));
            ParseInvariants.AssertHold(source, generated);
        }
    }
}
