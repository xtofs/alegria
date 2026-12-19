using System.Linq;
using System.Reflection;
using Demo.Calc;
using Alegria.Dsl;
using Xunit;
using static Demo.Calc.CalcToken;

namespace Alegria.Tests.Dsl;

public class DslTests
{
    // A grammar whose rules are not recursive, so executing them is safe in M1.
    private sealed class Fragments : Grammar<CalcToken>
    {
        private Fragments() : base(CalcLexer.Lex(""), CalcInfo.Instance) { }

        public static Rule LetStmt => Token(Let) + Token(Ident, "Name") + Token(Assign) + Token(Number, "Value") + Token(Semi);
        // Token(Number) inside the parentheses, not Expr: these properties are executed directly,
        // without Define, so a reference back to an expression rule would recurse forever.
        public static Rule Primary => Token(Number) | Token(Ident) | Node("ParenExpr", Token(LParen) + Token(Number) + Token(RParen));
        public static Rule List => SeparatedBy(Token(Number), Token(Plus), allowTrailing: true);
        public static Rule Statement => Hidden(LetStmt | Token(Print)).Label("statement").SyncAt(Semi);
        public static Rule Expr => Pratt(primary: Token(Number), Prefix(Minus, power: 30), InfixLeft(power: 20, Star, Slash));
    }

    [Fact]
    public void Sequence_flattens_and_keeps_labels()
    {
        var seq = Assert.IsType<SeqExpr>(Fragments.LetStmt.Expr);
        Assert.Equal(5, seq.Items.Count);
        var name = Assert.IsType<AsExpr>(seq.Items[1]);
        Assert.Equal("Name", name.Name);
        Assert.Equal((ushort)Ident, Assert.IsType<TokenExpr>(name.Body).Kind);
    }

    [Fact]
    public void Choice_flattens_and_inline_nodes_keep_their_kind()
    {
        var choice = Assert.IsType<ChoiceExpr>(Fragments.Primary.Expr);
        Assert.Equal(3, choice.Alternatives.Count);
        var node = Assert.IsType<InlineNodeExpr>(choice.Alternatives[2]);
        Assert.Equal("ParenExpr", node.Kind);
        Assert.Equal(3, Assert.IsType<SeqExpr>(node.Body).Items.Count);
    }

    [Fact]
    public void Rule_level_modifiers_wrap_the_body()
    {
        var sync = Assert.IsType<SyncAtExpr>(Fragments.Statement.Expr);
        Assert.Equal("Semi", Assert.Single(sync.Tokens).Name);
        var label = Assert.IsType<LabelExpr>(sync.Body);
        Assert.Equal("statement", label.Label);
        Assert.IsType<ChoiceExpr>(Assert.IsType<HiddenExpr>(label.Body).Body);

        var list = Assert.IsType<SeparatedExpr>(Fragments.List.Expr);
        Assert.True(list.AllowTrailing);
    }

    [Fact]
    public void Pratt_keeps_the_operator_table_in_order()
    {
        var pratt = Assert.IsType<PrattExpr>(Fragments.Expr.Expr);
        Assert.Collection(pratt.Operators,
            op => { Assert.Equal(PrattOperatorKind.Prefix, op.Kind); Assert.Equal(30, op.Power); },
            op =>
            {
                Assert.Equal(PrattOperatorKind.InfixLeft, op.Kind);
                Assert.Equal(new[] { "Star", "Slash" }, op.Tokens.Select(t => t.Name));
            });
    }

    [Fact]
    public void Token_kinds_do_not_convert_to_rules()
    {
        // Terminals are always Token(X): without an implicit conversion, Number | Ident (a bitwise
        // OR of two enum values) cannot become a rule, and terminals stand out from rule references.
        Assert.DoesNotContain(typeof(Alegria.Grammar<CalcToken>.Rule).GetMethods(),
            m => m.Name is "op_Implicit" or "op_Explicit");
    }

    [Fact]
    public void Token_alias_attribute_binds_to_the_closed_generic_attribute()
    {
        // M1 acceptance: "using TokenAttribute = Alegria.TokenAttribute<CalcToken>" compiles
        // and [Token(...)] means TokenAttribute<CalcToken>.
        var methods = typeof(CalcLexer).GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
            .Select(m => (m.Name, Attr: m.GetCustomAttribute<TokenAttribute<CalcToken>>()))
            .Where(x => x.Attr != null)
            .ToDictionary(x => x.Name, x => x.Attr!.Kind);
        Assert.Equal(Number, methods["Number"]);
        Assert.Equal(Ident, methods["Ident"]);
        Assert.Equal(Whitespace, methods["Ws"]);
        Assert.Equal(Comment, methods["LineComment"]);
    }
}
