using System.Linq;
using System.Reflection;
using Demo.Calc;
using ParserGen.Dsl;
using Xunit;
using static Demo.Calc.CalcToken;

namespace ParserGen.Tests.Dsl;

public class DslTests
{
    // A grammar whose rules are not recursive, so executing them is safe in M1.
    private sealed class Fragments : Grammar<CalcToken>
    {
        private Fragments() : base(CalcLexer.Lex(""), CalcInfo.Instance) { }

        public static Rule LetStmt => Let + Ident.As("Name") + Assign + Number.As("Value") + Semi;
        public static Rule Primary => Token(Number) | Ident | Node("ParenExpr", Token(LParen) + Number + RParen);
        public static Rule List => SeparatedBy(Number, Plus, allowTrailing: true);
        public static Rule Statement => Hidden(LetStmt | Print).Label("statement").SyncAt(Semi);
        public static Rule Expr => Pratt(primary: Token(Number), Prefix(Minus, power: 30), InfixLeft(power: 20, Star, Slash));
        public static Rule BothTokens => Number | Ident; // enum OR, not a choice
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
    public void Two_bare_tokens_combine_with_the_enum_operator_not_as_a_choice()
    {
        // Documents a DSL hazard: Number | Ident is CalcToken.Number | CalcToken.Ident (bitwise),
        // which here equals Ident. The spec's Calc sample writes "Number | Ident | Node(...)".
        var token = Assert.IsType<TokenExpr>(Fragments.BothTokens.Expr);
        Assert.Equal((ushort)(Number | Ident), token.Kind);
        Assert.Equal("Ident", token.Name);
    }

    [Fact]
    public void Token_alias_attribute_binds_to_the_closed_generic_attribute()
    {
        // M1 acceptance: "using TokenAttribute = ParserGen.TokenAttribute<CalcToken>" compiles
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
