using System.Text.RegularExpressions;
using Alegria;
using TokenAttribute = Alegria.TokenAttribute<Alegria.Benchmarks.MiniCToken>;

namespace Alegria.Benchmarks;

/// <summary>A C-like token set: the "MiniC" of section 16.</summary>
public enum MiniCToken : ushort
{
    [Literal("==")] EqEq, [Literal("!=")] NotEq, [Literal("<=")] LessEq, [Literal(">=")] GreaterEq,
    [Literal("&&")] AndAnd, [Literal("||")] OrOr, [Literal("++")] PlusPlus, [Literal("--")] MinusMinus,
    [Literal("+=")] PlusEq, [Literal("-=")] MinusEq,
    [Literal("+")] Plus, [Literal("-")] Minus, [Literal("*")] Star, [Literal("/")] Slash, [Literal("%")] Percent,
    [Literal("=")] Assign, [Literal("<")] Less, [Literal(">")] Greater, [Literal("!")] Bang,
    [Literal("&")] Amp, [Literal("|")] Pipe, [Literal(";")] Semi, [Literal(",")] Comma, [Literal(".")] Dot,
    [Literal("(")] LParen, [Literal(")")] RParen, [Literal("{")] LBrace, [Literal("}")] RBrace,
    [Literal("[")] LBracket, [Literal("]")] RBracket,
    [Keyword("int")] Int, [Keyword("char")] Char, [Keyword("void")] Void, [Keyword("if")] If, [Keyword("else")] Else,
    [Keyword("while")] While, [Keyword("for")] For, [Keyword("return")] Return, [Keyword("break")] Break,
    [Keyword("struct")] Struct,
    [Pattern(Keywords = true)] Ident,
    [Pattern] Number,
    [Pattern] String,
    [Pattern] CharLit,
    [Trivia] Whitespace,
    [Trivia] LineComment,
    [Trivia] BlockComment,
    [EndOfInput] EndOfInput,
    [ErrorToken] Error,
}

[Lexer<MiniCToken>]
public partial class MiniCLexer
{
    [Token(MiniCToken.Ident)]        [GeneratedRegex(@"\G[A-Za-z_][A-Za-z0-9_]*")]       internal static partial Regex IdentRegex();
    [Token(MiniCToken.Number)]       [GeneratedRegex(@"\G[0-9]+(?:\.[0-9]+)?")]          internal static partial Regex NumberRegex();
    [Token(MiniCToken.String)]       [GeneratedRegex(@"\G""(?:[^""\\\n]|\\.)*""")]       internal static partial Regex StringRegex();
    [Token(MiniCToken.CharLit)]      [GeneratedRegex(@"\G'(?:[^'\\\n]|\\.)'")]           internal static partial Regex CharRegex();
    [Token(MiniCToken.Whitespace)]   [GeneratedRegex(@"\G[ \t\r\n]+")]                   internal static partial Regex WsRegex();
    [Token(MiniCToken.LineComment)]  [GeneratedRegex(@"\G//[^\n]*")]                     internal static partial Regex LineCommentRegex();
    [Token(MiniCToken.BlockComment)] [GeneratedRegex(@"\G/\*(?:[^*]|\*(?!/))*\*/")]      internal static partial Regex BlockCommentRegex();
}

/// <summary>Only here so the interpreter can load the lexer; the benchmarks never parse.</summary>
[Parser<MiniCLexer>]
public partial class MiniCParser : Grammar<MiniCToken>
{
    private MiniCParser() : base(null!, null!) { }

    static Rule Program => Define(() => EndOfInput);
}

/// <summary>Deterministic C-like source of a requested size.</summary>
public static class MiniCSource
{
    private static readonly string[] Snippets =
    [
        "int {0}(int a, int b) {{\n    // add two numbers\n    return a + b * {1};\n}}\n",
        "struct {0} {{ int x; int y; char name[{1}]; }};\n",
        "void {0}(void) {{\n    int i = 0;\n    while (i <= {1} && !done) {{ i += 2; if (i % 3 == 0) break; }}\n}}\n",
        "/* block comment\n   over two lines */\nchar {0} = 'x';\n",
        "int {0} = {1}.5 >= 3 || x != y;\n",
        "for (int i = 0; i < {1}; i++) {{ printf(\"value %d\\n\", {0}[i]); }}\n",
    ];

    public static string Create(int bytes)
    {
        var sb = new System.Text.StringBuilder(bytes + 256);
        var random = new Random(42);
        int n = 0;
        while (sb.Length < bytes)
        {
            string name = "name" + (n++ % 997);
            sb.AppendFormat(Snippets[random.Next(Snippets.Length)], name, random.Next(1, 10_000));
        }
        return sb.ToString();
    }
}
