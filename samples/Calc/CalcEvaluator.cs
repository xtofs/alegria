using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Alegria;

namespace Demo.Calc;

/// <summary>
/// Evaluates a Calc program on its typed tree (M8): a <see cref="CalcSyntaxVisitor{TResult}"/>
/// that returns each expression's value. <c>let</c> stores a variable, <c>print</c> writes a value.
/// </summary>
/// <remarks>
/// Only the kinds that compute something are overridden. <c>Program</c> and <c>ParenExpr</c> use the
/// default, which visits the child nodes (the statements, the inner expression) and returns the
/// last result. A broken tree still evaluates: a missing operand is null, and visiting null gives
/// <see cref="double.NaN"/>.
/// </remarks>
public sealed class CalcEvaluator : CalcSyntaxVisitor<double>
{
    private readonly Dictionary<string, double> _variables = new(StringComparer.Ordinal);
    private readonly TextWriter _output;

    /// <summary>Creates an evaluator that prints to <paramref name="output"/>.</summary>
    public CalcEvaluator(TextWriter output) => _output = output;

    /// <summary>Problems found while evaluating, such as unknown variables.</summary>
    public List<string> Errors { get; } = new();

    /// <summary>The variables after evaluation.</summary>
    public IReadOnlyDictionary<string, double> Variables => _variables;

    /// <summary>Parses and evaluates <paramref name="source"/>, printing to <paramref name="output"/>.</summary>
    public static CalcEvaluator Run(string source, TextWriter output)
    {
        var evaluator = new CalcEvaluator(output);
        evaluator.Visit(CalcParser.Parse(source).Root);
        return evaluator;
    }

    /// <inheritdoc/>
    protected override double DefaultResult => double.NaN;

    /// <inheritdoc/>
    public override double VisitLetStmt(LetStmtSyntax node)
    {
        double value = Visit(node.Value);
        if (!node.Name.IsMissing) { _variables[node.Name.Text] = value; }
        return value;
    }

    /// <inheritdoc/>
    public override double VisitPrintStmt(PrintStmtSyntax node)
    {
        double value = Visit(node.Value);
        _output.WriteLine(value.ToString(CultureInfo.InvariantCulture));
        return value;
    }

    /// <inheritdoc/>
    public override double Visit_Expr_Prefix(_Expr_PrefixSyntax node) => -Visit(node.Operand);

    /// <inheritdoc/>
    public override double Visit_Expr_Binary(_Expr_BinarySyntax node)
    {
        double left = Visit(node.Left), right = Visit(node.Right);
        return (CalcToken)node.Operator.Kind switch
        {
            CalcToken.Plus => left + right,
            CalcToken.Minus => left - right,
            CalcToken.Star => left * right,
            CalcToken.Slash => left / right,
            _ => double.NaN,
        };
    }

    /// <inheritdoc/>
    public override double Visit_Expr_Primary(_Expr_PrimarySyntax node)
    {
        SyntaxToken token = node.Value;
        if (token.IsMissing)
            return double.NaN;
        if ((CalcToken)token.Kind == CalcToken.Number)
            return double.Parse(token.Text, CultureInfo.InvariantCulture);
        if (_variables.TryGetValue(token.Text, out double value))
            return value;
        Errors.Add($"{token.Span}: unknown variable '{token.Text}'");
        return double.NaN;
    }
}
