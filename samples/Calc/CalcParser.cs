using Alegria;
using static Demo.Calc.CalcToken;

namespace Demo.Calc;

/// <summary>
/// The Calc grammar in the internal DSL, exactly as in section 6. The interpreter runs it
/// today; the generator (M5/M6) will emit the parse methods into this partial class.
/// </summary>
/// <remarks>
/// Each body is wrapped in <c>Define(() =&gt; ...)</c> so the recursive references stay lazy and
/// named. Since M5 that wrapper is optional (the Json sample leaves it out): the generator emits a
/// rule table that wraps the bodies for the interpreter. Calc keeps it to show both forms work.
/// </remarks>
[Parser<CalcLexer>]
public partial class CalcParser : Grammar<CalcToken>
{
    static Rule Program   => Define(() => Many(Statement) + EndOfInput);
    static Rule Statement => Define(() => Hidden(LetStmt | PrintStmt).Label("statement").SyncAt(Semi));
    static Rule LetStmt   => Define(() => Token(Let) + Token(Ident, "Name") + Token(Assign) + Expr.As("Value") + Token(Semi));
    static Rule PrintStmt => Define(() => Token(Print) + Expr.As("Value") + Token(Semi));

    static Rule Expr => Define(() => Pratt(
        primary: Token(Number) | Token(Ident) | Node("ParenExpr", Token(LParen) + Expr + Token(RParen)),
        Prefix(Minus, power: 30),
        InfixLeft(power: 20, Star, Slash),
        InfixLeft(power: 10, Plus, Minus)).Label("expression"));
}
