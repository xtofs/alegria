using System;
using System.Runtime.CompilerServices;
using Alegria.Dsl;

namespace Alegria;

/// <summary>
/// Base class of a DSL parser: <c>[Parser&lt;TLexer&gt;] partial class XParser : Grammar&lt;XToken&gt;</c>.
/// Rules are expression-bodied <c>static Rule</c> properties built from the members below
/// (section 6). The generator reads them as syntax and emits one parse method per rule into the
/// partial class; executing them builds <see cref="RuleExpr"/> graphs for the interpreter.
/// </summary>
/// <typeparam name="TToken">The token enum.</typeparam>
public abstract class Grammar<TToken> : ParserBase where TToken : struct, Enum
{
    /// <summary>Creates the parser over <paramref name="tokens"/>.</summary>
    protected Grammar(TokenBuffer tokens, GrammarInfo info) : base(tokens, info) { }

    /// <summary>
    /// A grammar rule expression. <c>+</c> is sequence and <c>|</c> is ordered choice. A terminal
    /// is always written <c>Token(Kind)</c>: there is no implicit conversion from a token kind,
    /// so terminals and rule references are visibly different and <c>A | B</c> on two token kinds
    /// (a bitwise OR of enum values) can never become a rule.
    /// </summary>
    public sealed class Rule
    {
        internal Rule(RuleExpr expr) => Expr = expr;

        /// <summary>The expression this rule built.</summary>
        public RuleExpr Expr { get; }

        /// <summary>Sequence.</summary>
        public static Rule operator +(Rule left, Rule right) => new(RuleExprFactory.Seq(left.Expr, right.Expr));

        /// <summary>Ordered choice; must be LL(1)-decidable.</summary>
        public static Rule operator |(Rule left, Rule right) => new(RuleExprFactory.Choice(left.Expr, right.Expr));

        /// <summary>Labels this element as property <paramref name="name"/> of the typed wrapper.</summary>
        public Rule As(string name) => new(new AsExpr(Expr, name));

        /// <summary>Human-readable name used in “expected …” messages.</summary>
        public Rule Label(string label) => new(new LabelExpr(Expr, label));

        /// <summary>Extra recovery anchors for this rule.</summary>
        public Rule SyncAt(params TToken[] tokens) => new(new SyncAtExpr(Expr, RuleExprFactory.Tokens(tokens)));
    }

    /// <summary>An entry of a <see cref="Pratt"/> operator table.</summary>
    public sealed class Operator
    {
        internal Operator(PrattOperator expr) => Expr = expr;

        /// <summary>The operator table entry.</summary>
        public PrattOperator Expr { get; }
    }

    /// <summary>
    /// Defines a rule: <c>static Rule Expr =&gt; Define(() =&gt; Pratt(...));</c>. The body is built
    /// lazily, so rules can refer to each other recursively, and the rule keeps its name. Required
    /// for grammars run by the interpreter until the generator (M5) can supply rule names itself.
    /// </summary>
    /// <param name="body">Builds the rule body.</param>
    /// <param name="name">The rule name; filled in by the compiler with the property name.</param>
    protected static Rule Define(Func<Rule> body, [CallerMemberName] string name = "")
    {
        ArgumentNullException.ThrowIfNull(body);
        return new(new DefineExpr(name, () => body().Expr));
    }

    /// <summary>A terminal: matches one token of kind <paramref name="token"/>.</summary>
    protected static Rule Token(TToken token) => new(RuleExprFactory.Token(token));

    /// <summary>A labelled terminal: <c>Token(Ident, "Name")</c> is <c>Token(Ident).As("Name")</c>.</summary>
    protected static Rule Token(TToken token, string name) => Token(token).As(name);

    /// <summary>Zero or more repetitions.</summary>
    protected static Rule Many(Rule body) => new(new RepeatExpr(body.Expr, 0));

    /// <summary>One or more repetitions.</summary>
    protected static Rule OneOrMore(Rule body) => new(new RepeatExpr(body.Expr, 1));

    /// <summary>Zero or one occurrence.</summary>
    protected static Rule Optional(Rule body) => new(new OptionalExpr(body.Expr));

    /// <summary>A list like <c>a, a, a</c>.</summary>
    protected static Rule SeparatedBy(Rule element, Rule separator, bool allowTrailing = false) =>
        new(new SeparatedExpr(element.Expr, separator.Expr, allowTrailing));

    /// <summary>Speculative parse, only where LL(1) fails.</summary>
    protected static Rule Try(Rule body) => new(new TryExpr(body.Expr));

    /// <summary>Succeeds when <paramref name="body"/> would match here; consumes nothing.</summary>
    protected static Rule Lookahead(Rule body) => new(new PredicateExpr(body.Expr, negated: false));

    /// <summary>Succeeds when <paramref name="body"/> would not match here; consumes nothing.</summary>
    protected static Rule Not(Rule body) => new(new PredicateExpr(body.Expr, negated: true));

    /// <summary>Matches a contextual keyword.</summary>
    protected static Rule Contextual(string text) => new(new ContextualExpr(text));

    /// <summary>An operator-precedence expression over <paramref name="primary"/>.</summary>
    protected static Rule Pratt(Rule primary, params Operator[] operators)
    {
        var table = new PrattOperator[operators.Length];
        for (int i = 0; i < operators.Length; i++)
            table[i] = operators[i].Expr;
        return new(new PrattExpr(primary.Expr, table));
    }

    /// <summary>Prefix operator with binding <paramref name="power"/>.</summary>
    protected static Operator Prefix(TToken token, int power) =>
        new(new PrattOperator(PrattOperatorKind.Prefix, power, [RuleExprFactory.Token(token)]));

    /// <summary>Postfix operator with binding <paramref name="power"/>.</summary>
    protected static Operator Postfix(TToken token, int power) =>
        new(new PrattOperator(PrattOperatorKind.Postfix, power, [RuleExprFactory.Token(token)]));

    /// <summary>Left-associative infix operators with binding <paramref name="power"/>.</summary>
    protected static Operator InfixLeft(int power, params TToken[] tokens) =>
        new(new PrattOperator(PrattOperatorKind.InfixLeft, power, RuleExprFactory.Tokens(tokens)));

    /// <summary>Right-associative infix operators with binding <paramref name="power"/>.</summary>
    protected static Operator InfixRight(int power, params TToken[] tokens) =>
        new(new PrattOperator(PrattOperatorKind.InfixRight, power, RuleExprFactory.Tokens(tokens)));

    /// <summary>Wraps <paramref name="body"/> in its own node of kind <paramref name="kind"/>.</summary>
    protected static Rule Node(string kind, Rule body) => new(new InlineNodeExpr(kind, body.Expr));

    /// <summary>The rule produces no node of its own; its children attach to the parent.</summary>
    protected static Rule Hidden(Rule body) => new(new HiddenExpr(body.Expr));

    /// <summary>Matches the end-of-input token.</summary>
    protected static Rule EndOfInput => new(EndOfInputExpr.Instance);

    /// <summary>A hand-written rule <c>void Parse&lt;Name&gt;(in TokenSet recovery)</c> that can start with <paramref name="first"/>.</summary>
    protected static Rule External(params TToken[] first) => new(new ExternalExpr(RuleExprFactory.Tokens(first)));
}
