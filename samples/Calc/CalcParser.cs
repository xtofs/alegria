using ParserGen;
using static Demo.Calc.CalcToken;

namespace Demo.Calc;

/// <summary>
/// The Calc grammar in the internal DSL, exactly as in section 6. In M1 this only proves the
/// DSL compiles; the generator (M5/M6) will emit the parse methods into this partial class.
/// </summary>
/// <remarks>
/// Do not execute these properties yet: rule properties reference each other recursively
/// (<c>Expr</c> contains <c>Expr</c>), so evaluating one recurses without end. See the open
/// question for M2 in docs/m1-notes.md.
/// </remarks>
[Parser<CalcLexer>]
public partial class CalcParser : Grammar<CalcToken>
{
    // The generator will emit this constructor.
    private CalcParser(TokenBuffer tokens) : base(tokens, CalcInfo.Instance) { }

    static Rule Program   => Many(Statement) + EndOfInput;
    static Rule Statement => Hidden(LetStmt | PrintStmt).Label("statement").SyncAt(Semi);
    static Rule LetStmt   => Let + Ident.As("Name") + Assign + Expr.As("Value") + Semi;
    static Rule PrintStmt => Print + Expr.As("Value") + Semi;

    static Rule Expr => Pratt(
        primary: Token(Number) | Ident | Node("ParenExpr", LParen + Expr + RParen),
        Prefix(Minus, power: 30),
        InfixLeft(power: 20, Star, Slash),
        InfixLeft(power: 10, Plus, Minus));
}
