using System.Text.RegularExpressions;
using ParserGen;
// M1 check from section 5: an alias to the closed generic attribute keeps [Token(...)] short.
using TokenAttribute = ParserGen.TokenAttribute<Demo.Calc.CalcToken>;

namespace Demo.Calc;

/// <summary>The Calc token enum, exactly as a user would declare it (section 5).</summary>
public enum CalcToken : ushort
{
    [Literal("+")] Plus, [Literal("-")] Minus, [Literal("*")] Star, [Literal("/")] Slash,
    [Literal("(")] LParen, [Literal(")")] RParen, [Literal("=")] Assign, [Literal(";")] Semi,
    [Keyword("let")] Let, [Keyword("print")] Print,
    [Pattern] Number,
    [Pattern(Keywords = true)] Ident,
    [Trivia] Whitespace,
    [Trivia] Comment,
    [EndOfInput] EndOfInput,
    [ErrorToken] Error,
}

/// <summary>
/// The Calc lexer declaration (section 5). The regex methods are compiled by the .NET Regex
/// generator. Until the source generator exists (M5), <c>CalcLexer.HandWritten.cs</c> supplies
/// the dispatch the generator will emit.
/// </summary>
[Lexer<CalcToken>]
[Brackets("(", ")")]
public partial class CalcLexer
{
    [Token(CalcToken.Number)]     [GeneratedRegex(@"\G\d+(\.\d+)?")] private static partial Regex Number();
    [Token(CalcToken.Ident)]      [GeneratedRegex(@"\G[A-Za-z_]\w*")] private static partial Regex Ident();
    [Token(CalcToken.Whitespace)] [GeneratedRegex(@"\G\s+")]          private static partial Regex Ws();
    [Token(CalcToken.Comment)]    [GeneratedRegex(@"\G//[^\n]*")]     private static partial Regex LineComment();
}
