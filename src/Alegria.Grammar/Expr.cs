namespace Alegria.Grammar;

/// <summary>A rule body expression. One record per construct of section 6.</summary>
/// <param name="Loc">Source location.</param>
public abstract record Expr(SourceLocation Loc);

/// <summary>Sequence.</summary>
public sealed record Seq(EquatableArray<Expr> Items, SourceLocation Loc) : Expr(Loc);

/// <summary>Ordered choice.</summary>
public sealed record Choice(EquatableArray<Expr> Alternatives, SourceLocation Loc) : Expr(Loc);

/// <summary>Match one token.</summary>
public sealed record TokenRef(string Name, SourceLocation Loc) : Expr(Loc);

/// <summary>Call another rule.</summary>
public sealed record RuleRef(string Name, SourceLocation Loc) : Expr(Loc);

/// <summary><c>Many</c> (minimum 0) or <c>OneOrMore</c> (minimum 1).</summary>
public sealed record Repeat(Expr Body, int Minimum, SourceLocation Loc) : Expr(Loc);

/// <summary><c>Optional</c>.</summary>
public sealed record Optional(Expr Body, SourceLocation Loc) : Expr(Loc);

/// <summary><c>SeparatedBy</c>: zero or more elements with separators between them.</summary>
public sealed record Separated(Expr Element, Expr Separator, bool AllowTrailing, SourceLocation Loc) : Expr(Loc);

/// <summary><c>.As("Name")</c>: a child labelled for the typed wrapper.</summary>
public sealed record Labeled(Expr Body, string Name, SourceLocation Loc) : Expr(Loc);

/// <summary><c>Try</c>: speculative parse.</summary>
public sealed record Try(Expr Body, SourceLocation Loc) : Expr(Loc);

/// <summary><c>Lookahead</c> / <c>Not</c>: syntactic predicate.</summary>
public sealed record Predicate(Expr Body, bool Negated, SourceLocation Loc) : Expr(Loc);

/// <summary>Kinds of Pratt operators.</summary>
public enum PrattOperatorKind
{
    /// <summary>Prefix.</summary>
    Prefix,

    /// <summary>Postfix.</summary>
    Postfix,

    /// <summary>Left-associative infix.</summary>
    InfixLeft,

    /// <summary>Right-associative infix.</summary>
    InfixRight,
}

/// <summary>One entry of a Pratt operator table.</summary>
/// <param name="Kind">Operator kind.</param>
/// <param name="Power">Binding power.</param>
/// <param name="Tokens">Operator token names.</param>
public sealed record PrattOperator(PrattOperatorKind Kind, int Power, EquatableArray<string> Tokens);

/// <summary><c>Pratt(primary, operators...)</c>.</summary>
public sealed record Pratt(Expr Primary, EquatableArray<PrattOperator> Operators, SourceLocation Loc) : Expr(Loc);

/// <summary><c>Node("Kind", a)</c>.</summary>
public sealed record InlineNode(string Kind, Expr Body, SourceLocation Loc) : Expr(Loc);

/// <summary><c>Contextual("get")</c>.</summary>
public sealed record Contextual(string Text, SourceLocation Loc) : Expr(Loc);

/// <summary><c>EndOfInput</c>.</summary>
public sealed record EndOfInput(SourceLocation Loc) : Expr(Loc);

/// <summary><c>External(first: ...)</c>: a hand-written rule.</summary>
public sealed record External(EquatableArray<string> First, SourceLocation Loc) : Expr(Loc);

/// <summary>
/// Node kind names a Pratt rule produces: <c>_Rule_Prefix</c>, <c>_Rule_Postfix</c>,
/// <c>_Rule_Binary</c> and <c>_Rule_Primary</c>, such as <c>_Expr_Binary</c>. They are C#
/// identifiers that no grammar can declare, because grammar names may not start with <c>_</c>
/// (AL0310), and two Pratt rules never share one.
/// </summary>
public static class PrattNodeKinds
{
    /// <summary>Prefix operator applied to an operand.</summary>
    public static string Prefix(string rule) => "_" + rule + "_Prefix";

    /// <summary>Postfix operator applied to an operand.</summary>
    public static string Postfix(string rule) => "_" + rule + "_Postfix";

    /// <summary>Infix operator between two operands.</summary>
    public static string Binary(string rule) => "_" + rule + "_Binary";

    /// <summary>A primary that is a token or a rule (inline nodes keep their own kind).</summary>
    public static string Primary(string rule) => "_" + rule + "_Primary";
}

/// <summary>
/// Direct left recursion after the rewrite of section 7, pass 2: <c>A => A + x | y</c> becomes
/// <c>LeftRecursive(seed: y, tail: x)</c>. Only ever a whole rule body. The parser parses the
/// seed inside the rule's node, then, while the current token starts the tail, wraps what it has
/// so far in a new node of the same kind (<c>Precede</c>) and parses the tail into it, so the tree
/// is left-associative: <c>A(A(y x) x)</c>.
/// </summary>
/// <param name="Seed">The alternatives that do not start with the rule itself.</param>
/// <param name="Tail">What follows the rule in the left-recursive alternatives.</param>
/// <param name="Loc">Source location.</param>
public sealed record LeftRecursive(Expr Seed, Expr Tail, SourceLocation Loc) : Expr(Loc);
