using System;
using System.Collections.Generic;

namespace Alegria.Dsl;

/// <summary>
/// The object graph that executing a DSL rule property builds. The generator never executes
/// rules (it reads them as syntax); the interpreter lowers these objects into the grammar IR.
/// One subclass per row of the construct table in section 6.
/// </summary>
public abstract class RuleExpr
{
    private protected RuleExpr() { }
}

/// <summary>Matches one token.</summary>
public sealed class TokenExpr(ushort kind, string name) : RuleExpr
{
    /// <summary>The token kind.</summary>
    public ushort Kind { get; } = kind;

    /// <summary>The token enum member name.</summary>
    public string Name { get; } = name;
}

/// <summary><c>a + b</c>: a sequence. Nested sequences are flattened.</summary>
public sealed class SeqExpr(IReadOnlyList<RuleExpr> items) : RuleExpr
{
    /// <summary>The elements, in order.</summary>
    public IReadOnlyList<RuleExpr> Items { get; } = items;
}

/// <summary><c>a | b</c>: an ordered choice. Nested choices are flattened.</summary>
public sealed class ChoiceExpr(IReadOnlyList<RuleExpr> alternatives) : RuleExpr
{
    /// <summary>The alternatives, in order.</summary>
    public IReadOnlyList<RuleExpr> Alternatives { get; } = alternatives;
}

/// <summary><c>Many(a)</c> (minimum 0) or <c>OneOrMore(a)</c> (minimum 1).</summary>
public sealed class RepeatExpr(RuleExpr body, int minimum) : RuleExpr
{
    /// <summary>The repeated element.</summary>
    public RuleExpr Body { get; } = body;

    /// <summary>0 for <c>Many</c>, 1 for <c>OneOrMore</c>.</summary>
    public int Minimum { get; } = minimum;
}

/// <summary><c>Optional(a)</c>.</summary>
public sealed class OptionalExpr(RuleExpr body) : RuleExpr
{
    /// <summary>The optional element.</summary>
    public RuleExpr Body { get; } = body;
}

/// <summary><c>SeparatedBy(a, sep, allowTrailing)</c>.</summary>
public sealed class SeparatedExpr(RuleExpr element, RuleExpr separator, bool allowTrailing) : RuleExpr
{
    /// <summary>The list element.</summary>
    public RuleExpr Element { get; } = element;

    /// <summary>The separator.</summary>
    public RuleExpr Separator { get; } = separator;

    /// <summary>True when a trailing separator is allowed.</summary>
    public bool AllowTrailing { get; } = allowTrailing;
}

/// <summary><c>a.As("Name")</c>: labels a child for the typed wrapper.</summary>
public sealed class AsExpr(RuleExpr body, string name) : RuleExpr
{
    /// <summary>The labelled element.</summary>
    public RuleExpr Body { get; } = body;

    /// <summary>The property name on the typed wrapper.</summary>
    public string Name { get; } = name;
}

/// <summary><c>a.Label("statement")</c>: human name used in “expected …” messages.</summary>
public sealed class LabelExpr(RuleExpr body, string label) : RuleExpr
{
    /// <summary>The labelled element.</summary>
    public RuleExpr Body { get; } = body;

    /// <summary>The human-readable name.</summary>
    public string Label { get; } = label;
}

/// <summary><c>a.SyncAt(t1, t2)</c>: extra recovery anchors.</summary>
public sealed class SyncAtExpr(RuleExpr body, IReadOnlyList<TokenExpr> tokens) : RuleExpr
{
    /// <summary>The element.</summary>
    public RuleExpr Body { get; } = body;

    /// <summary>The anchor tokens.</summary>
    public IReadOnlyList<TokenExpr> Tokens { get; } = tokens;
}

/// <summary><c>Hidden(a)</c>: the rule produces no node of its own.</summary>
public sealed class HiddenExpr(RuleExpr body) : RuleExpr
{
    /// <summary>The rule body.</summary>
    public RuleExpr Body { get; } = body;
}

/// <summary><c>Try(a)</c>: speculative parse.</summary>
public sealed class TryExpr(RuleExpr body) : RuleExpr
{
    /// <summary>The speculated element.</summary>
    public RuleExpr Body { get; } = body;
}

/// <summary><c>Lookahead(a)</c> or <c>Not(a)</c>: a syntactic predicate that consumes nothing.</summary>
public sealed class PredicateExpr(RuleExpr body, bool negated) : RuleExpr
{
    /// <summary>The predicate body.</summary>
    public RuleExpr Body { get; } = body;

    /// <summary>True for <c>Not</c>.</summary>
    public bool Negated { get; } = negated;
}

/// <summary><c>Contextual("get")</c>: matches a contextual keyword.</summary>
public sealed class ContextualExpr(string text) : RuleExpr
{
    /// <summary>The keyword text.</summary>
    public string Text { get; } = text;
}

/// <summary>Kinds of Pratt operator table entries.</summary>
public enum PrattOperatorKind
{
    /// <summary><c>Prefix(t, power)</c>.</summary>
    Prefix,

    /// <summary><c>Postfix(t, power)</c>.</summary>
    Postfix,

    /// <summary><c>InfixLeft(power, t...)</c>.</summary>
    InfixLeft,

    /// <summary><c>InfixRight(power, t...)</c>.</summary>
    InfixRight,
}

/// <summary>One entry of a Pratt operator table.</summary>
public sealed class PrattOperator(PrattOperatorKind kind, int power, IReadOnlyList<TokenExpr> tokens)
{
    /// <summary>The operator kind.</summary>
    public PrattOperatorKind Kind { get; } = kind;

    /// <summary>The binding power.</summary>
    public int Power { get; } = power;

    /// <summary>The operator tokens sharing this entry.</summary>
    public IReadOnlyList<TokenExpr> Tokens { get; } = tokens;
}

/// <summary><c>Pratt(primary, operators...)</c>: an operator-precedence expression.</summary>
public sealed class PrattExpr(RuleExpr primary, IReadOnlyList<PrattOperator> operators) : RuleExpr
{
    /// <summary>The primary (operand) expression.</summary>
    public RuleExpr Primary { get; } = primary;

    /// <summary>The operator table.</summary>
    public IReadOnlyList<PrattOperator> Operators { get; } = operators;
}

/// <summary><c>Node("Kind", a)</c>: wraps a sub-sequence in its own node.</summary>
public sealed class InlineNodeExpr(string kind, RuleExpr body) : RuleExpr
{
    /// <summary>The node kind name.</summary>
    public string Kind { get; } = kind;

    /// <summary>The wrapped element.</summary>
    public RuleExpr Body { get; } = body;
}

/// <summary><c>EndOfInput</c>: matches the end token.</summary>
public sealed class EndOfInputExpr : RuleExpr
{
    /// <summary>The single instance.</summary>
    public static readonly EndOfInputExpr Instance = new();

    private EndOfInputExpr() { }
}

/// <summary><c>External(first: ...)</c>: a hand-written rule; analysis needs its FIRST set.</summary>
public sealed class ExternalExpr(IReadOnlyList<TokenExpr> first) : RuleExpr
{
    /// <summary>Tokens the hand-written rule can start with.</summary>
    public IReadOnlyList<TokenExpr> First { get; } = first;
}

/// <summary>
/// <c>Define(() =&gt; body)</c>: a named rule whose body is built lazily, so rule properties can
/// refer to each other recursively and executed rules keep their names (decided for M2).
/// </summary>
public sealed class DefineExpr(string name, Func<RuleExpr> body) : RuleExpr
{
    /// <summary>The rule name: the property name, supplied by <c>[CallerMemberName]</c>.</summary>
    public string Name { get; } = name;

    /// <summary>Builds the rule body. Each call evaluates the user's lambda again.</summary>
    public RuleExpr BuildBody() => body();
}

internal static class RuleExprFactory
{
    public static TokenExpr Token<TToken>(TToken token) where TToken : struct, Enum =>
        new(Convert.ToUInt16(token, System.Globalization.CultureInfo.InvariantCulture), token.ToString());

    public static TokenExpr[] Tokens<TToken>(TToken[] tokens) where TToken : struct, Enum
    {
        var result = new TokenExpr[tokens.Length];
        for (int i = 0; i < tokens.Length; i++)
            result[i] = Token(tokens[i]);
        return result;
    }

    public static RuleExpr Seq(RuleExpr left, RuleExpr right)
    {
        var items = new List<RuleExpr>();
        AddFlattened(items, left);
        AddFlattened(items, right);
        return new SeqExpr(items);

        static void AddFlattened(List<RuleExpr> items, RuleExpr e)
        {
            if (e is SeqExpr seq) items.AddRange(seq.Items);
            else items.Add(e);
        }
    }

    public static RuleExpr Choice(RuleExpr left, RuleExpr right)
    {
        var alternatives = new List<RuleExpr>();
        AddFlattened(alternatives, left);
        AddFlattened(alternatives, right);
        return new ChoiceExpr(alternatives);

        static void AddFlattened(List<RuleExpr> items, RuleExpr e)
        {
            if (e is ChoiceExpr choice) items.AddRange(choice.Alternatives);
            else items.Add(e);
        }
    }
}
