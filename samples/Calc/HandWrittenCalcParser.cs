using Alegria;
using K = Demo.Calc.CalcKinds;
using SyntaxKind = Demo.Calc.CalcSyntaxKind;

namespace Demo.Calc;

/// <summary>
/// The M1 reference parser: Calc written by hand against <see cref="ParserBase"/> only, in the
/// shape the generator will emit from <see cref="CalcParser"/> (section 9). From M2 on, the
/// interpreter and the generated parser must produce output identical to this one.
/// </summary>
public sealed partial class HandWrittenCalcParser : ParserBase, IParser
{
    private HandWrittenCalcParser(TokenBuffer tokens) : base(tokens, CalcInfo.Instance) { }

    /// <summary>Lexes and parses <paramref name="source"/>.</summary>
    public static SyntaxTree Parse(string source) => Parse(HandWrittenCalcLexer.Lex(source), out _);

    /// <summary>Parses <paramref name="tokens"/>; also returns the event log.</summary>
    public static SyntaxTree Parse(TokenBuffer tokens, out EventBuffer events)
    {
        var parser = new HandWrittenCalcParser(tokens);
        parser.ParseProgram(TokenSet.Empty);
        events = parser.Events;
        return parser.BuildTree();
    }

    partial void OnEnter(CalcRuleId id);
    partial void OnExit(CalcRuleId id);

    /// <summary>Token sets the analysis would compute (section 7), built once.</summary>
    private static class Sets
    {
        public static readonly TokenSet ExprFirst = TokenSet.Of(K.Minus, K.Number, K.Ident, K.LParen);
        public static readonly TokenSet StatementFirst = TokenSet.Of(K.Let, K.Print);

        // Recovery inside a statement: FOLLOW(Statement) = FIRST(Statement) + end, plus SyncAt(Semi).
        public static readonly TokenSet StatementRecovery = TokenSet.Of(K.Let, K.Print, K.EndOfInput, K.Semi);

        // Seq lowering: an element's recovery set adds FIRST of every element after it.
        public static readonly TokenSet LetStmt_1 = TokenSet.Of(K.Ident, K.Assign, K.Semi) | ExprFirst;
        public static readonly TokenSet LetStmt_2 = TokenSet.Of(K.Assign, K.Semi) | ExprFirst;
        public static readonly TokenSet LetStmt_3 = TokenSet.Of(K.Semi) | ExprFirst;
        // A rule call's recovery is local: what follows the call in its sequence, not global FOLLOW.
        public static readonly TokenSet Semi = TokenSet.Of(K.Semi);
        public static readonly TokenSet RParen = TokenSet.Of(K.RParen);
        public static readonly TokenSet PrintStmt_1 = TokenSet.Of(K.Semi) | ExprFirst;
    }

    // CalcParser.Program => Many(Statement) + EndOfInput
    private void ParseProgram(in TokenSet recovery)
    {
        OnEnter(CalcRuleId.Program);
        var m = Start();
        while (!AtEnd)
        {
            if (AtAny(Sets.StatementFirst))
            {
                ParseStatement(recovery | Sets.StatementRecovery);
            }
            else
            {
                // A token no statement can start with: report once and skip to the next statement.
                ReportExpected("statement");
                SkipUntil(Sets.StatementFirst, forceProgress: true);
            }
        }
        Expect(K.EndOfInput, recovery);
        Complete(m, (ushort)SyntaxKind.Program);
        OnExit(CalcRuleId.Program);
    }

    // CalcParser.Statement => Hidden(LetStmt | PrintStmt).Label("statement").SyncAt(Semi)
    private void ParseStatement(in TokenSet recovery)
    {
        OnEnter(CalcRuleId.Statement);
        switch (Current)
        {
            case K.Let:
                ParseLetStmt(recovery);
                break;
            case K.Print:
                ParsePrintStmt(recovery);
                break;
            default:
                ReportExpected("statement");
                SkipUntil(recovery);
                break;
        }
        OnExit(CalcRuleId.Statement);
    }

    // CalcParser.LetStmt => Let + Ident.As("Name") + Assign + Expr.As("Value") + Semi
    private void ParseLetStmt(in TokenSet recovery)
    {
        OnEnter(CalcRuleId.LetStmt);
        var m = Start();
        // The third argument is what can come right after the token (section 10, step 2).
        Expect(K.Let, recovery | Sets.LetStmt_1, Sets.LetStmt_1);
        Expect(K.Ident, recovery | Sets.LetStmt_2, Sets.LetStmt_2);
        Expect(K.Assign, recovery | Sets.LetStmt_3, Sets.LetStmt_3);
        ParseExpr(0, recovery | Sets.Semi);
        Expect(K.Semi, recovery);
        Complete(m, (ushort)SyntaxKind.LetStmt);
        OnExit(CalcRuleId.LetStmt);
    }

    // CalcParser.PrintStmt => Print + Expr.As("Value") + Semi
    private void ParsePrintStmt(in TokenSet recovery)
    {
        OnEnter(CalcRuleId.PrintStmt);
        var m = Start();
        Expect(K.Print, recovery | Sets.PrintStmt_1, Sets.PrintStmt_1);
        ParseExpr(0, recovery | Sets.Semi);
        Expect(K.Semi, recovery);
        Complete(m, (ushort)SyntaxKind.PrintStmt);
        OnExit(CalcRuleId.PrintStmt);
    }

    // CalcParser.Expr => Pratt(primary: Number | Ident | Node("ParenExpr", LParen + Expr + RParen),
    //                          Prefix(Minus, 30), InfixLeft(20, Star, Slash), InfixLeft(10, Plus, Minus))
    //                   .Label("expression")
    private void ParseExpr(int minPower, in TokenSet recovery)
    {
        OnEnter(CalcRuleId.Expr);
        var start = Start();
        CompletedMarker lhs;
        while (true)
        {
        switch (Current)
        {
            case K.Minus:
                Bump();
                ParseExpr(30, recovery);
                lhs = Complete(start, (ushort)SyntaxKind._Expr_Prefix);
                break;
            case K.Number or K.Ident:
                Bump();
                lhs = Complete(start, (ushort)SyntaxKind._Expr_Primary);
                break;
            case K.LParen:
                Bump();
                ParseExpr(0, recovery | Sets.RParen);
                Expect(K.RParen, recovery);
                lhs = Complete(start, (ushort)SyntaxKind.ParenExpr);
                break;
            default:
                Abandon(start);
                ReportExpected("expression");
                // Skip the garbage; if an operand follows it ("1 + * 2"), parse that operand.
                if (SkipUntil(recovery | Sets.ExprFirst) && AtAny(Sets.ExprFirst))
                {
                    start = Start();
                    continue;
                }
                OnExit(CalcRuleId.Expr);
                return;
        }
        break;
        }

        while (true)
        {
            var (power, rightPower) = Current switch
            {
                K.Star or K.Slash => (20, 21),
                K.Plus or K.Minus => (10, 11),
                _ => (-1, -1),
            };
            if (power < minPower)
                break;
            var binary = Precede(lhs);
            Bump();
            ParseExpr(rightPower, recovery);
            lhs = Complete(binary, (ushort)SyntaxKind._Expr_Binary);
        }
        OnExit(CalcRuleId.Expr);
    }
}
