using System;
using Alegria;

namespace Demo.Calc;

/// <summary>Node kinds of the Calc tree. 0 is reserved for error nodes.</summary>
public enum CalcSyntaxKind : ushort
{
    Error = GrammarInfo.ErrorNodeKind,
    Program,
    LetStmt,
    PrintStmt,
    ParenExpr,
    _Expr_Prefix,
    _Expr_Binary,
    _Expr_Primary,
}

/// <summary>Rule ids passed to the <c>OnEnter</c>/<c>OnExit</c> tracing hooks.</summary>
public enum CalcRuleId : ushort
{
    Program,
    Statement,
    LetStmt,
    PrintStmt,
    Expr,
}

/// <summary>Names and kinds of the Calc grammar (generated per grammar from M5 on).</summary>
public sealed class CalcInfo : GrammarInfo
{
    /// <summary>The single instance.</summary>
    public static readonly CalcInfo Instance = new();

    private static readonly (ushort, ushort)[] Brackets = [((ushort)CalcToken.LParen, (ushort)CalcToken.RParen)];

    private CalcInfo() { }

    /// <inheritdoc/>
    public override ushort EndOfInputKind => (ushort)CalcToken.EndOfInput;

    /// <inheritdoc/>
    public override ushort ErrorTokenKind => (ushort)CalcToken.Error;

    /// <inheritdoc/>
    public override string TokenKindName(ushort kind) => ((CalcToken)kind).ToString();

    /// <inheritdoc/>
    public override string NodeKindName(ushort kind) => ((CalcSyntaxKind)kind).ToString();

    /// <inheritdoc/>
    public override string TokenDisplayName(ushort kind) => (CalcToken)kind switch
    {
        CalcToken.Plus => "'+'",
        CalcToken.Minus => "'-'",
        CalcToken.Star => "'*'",
        CalcToken.Slash => "'/'",
        CalcToken.LParen => "'('",
        CalcToken.RParen => "')'",
        CalcToken.Assign => "'='",
        CalcToken.Semi => "';'",
        CalcToken.Let => "'let'",
        CalcToken.Print => "'print'",
        CalcToken.EndOfInput => "end of input",
        var other => other.ToString(),
    };

    /// <inheritdoc/>
    public override ReadOnlySpan<(ushort Open, ushort Close)> BracketPairs => Brackets;
}
