using System.Linq;
using Alegria.Grammar;
using Xunit;
using static Alegria.Tests.Analysis.Ir;
using K = Alegria.Grammar.PrattOperatorKind;

namespace Alegria.Tests.Analysis;

/// <summary>M3 acceptance: every AL03xx id (plus the AL01xx ones the analysis owns) with a positive and a negative case.</summary>
public class DiagnosticTests
{
    private static string[] Ids(GrammarAnalysis a) => a.Diagnostics.Select(d => d.Id).ToArray();

    private static GrammarDiagnostic Single(GrammarAnalysis a, string id)
    {
        GrammarDiagnostic d = Assert.Single(a.Diagnostics);
        Assert.Equal(id, d.Id);
        return d;
    }

    // ---- AL0109, AL0108

    [Fact]
    public void AL0109_missing_end_of_input_and_error_tokens()
    {
        GrammarDiagnostic d = Single(Analyze(false, Rule("S", Seq(T("a"), Eof))), "AL0109");
        Assert.Equal(GrammarSeverity.Error, d.Severity);
        Assert.Empty(Analyze(true, Rule("S", Seq(T("a"), Eof))).Diagnostics);
    }

    [Fact]
    public void AL0108_contextual_keyword_without_a_keywords_token() =>
        Assert.Contains("Contextual", Single(Analyze(Rule("S", Seq(Contextual("get"), Eof))), "AL0108").Message);

    // ---- AL0301

    [Fact]
    public void AL0301_unknown_rule_and_token()
    {
        GrammarAnalysis a = Analyze(Rule("S", Seq(R("Missing"), T("zz"), Eof)));
        Assert.Equal(["AL0301", "AL0301"], Ids(a));
        Assert.Contains(a.Diagnostics, d => d.Message.Contains("unknown rule 'Missing'"));
        Assert.Contains(a.Diagnostics, d => d.Message.Contains("unknown token 'zz'"));
        Assert.True(a.HasErrors);
    }

    [Fact]
    public void AL0301_unknown_pratt_operator_token() =>
        Single(Analyze(Rule("S", Seq(R("E"), Eof)), Rule("E", Pratt(T("Id"), Op(K.InfixLeft, 1, "plus")))), "AL0301");

    [Fact]
    public void AL0301_not_reported_for_a_resolved_grammar() =>
        Assert.Empty(Analyze(Rule("S", Seq(R("X"), Eof)), Rule("X", T("a"))).Diagnostics);

    // ---- AL0302

    [Fact]
    public void AL0302_unreachable_rule_is_a_warning()
    {
        GrammarAnalysis a = Analyze(Rule("S", Seq(T("a"), Eof)), Rule("Unused", T("b")));
        GrammarDiagnostic d = Single(a, "AL0302");
        Assert.Equal(GrammarSeverity.Warning, d.Severity);
        Assert.Equal("Unused", d.Rule);
        Assert.False(a.HasErrors);
    }

    [Fact]
    public void AL0302_not_reported_for_rules_reached_through_pratt_and_nodes() =>
        Assert.Empty(Analyze(
            Rule("S", Seq(R("E"), Eof)),
            Rule("E", Pratt(Or(T("Id"), Node("Paren", Seq(T("a"), R("Inner"), T("b")))), Op(K.InfixLeft, 1, "c"))),
            Rule("Inner", R("E"))).Diagnostics);

    // ---- left recursion: rewrite, AL0303, AL0308

    [Fact]
    public void Direct_left_recursion_is_rewritten()
    {
        GrammarAnalysis a = Analyze(Rule("S", Seq(R("L"), Eof)), Rule("L", Or(Seq(R("L"), T("a"), T("b")), T("c"))));
        Assert.Empty(a.Diagnostics);
        var lr = Assert.IsType<LeftRecursive>(a.Rule("L").Body);
        Assert.Equal(T("c"), lr.Seed);
        Assert.Equal(Seq(T("a"), T("b")), lr.Tail);
        Assert.Equal([(ushort)2], a.RuleFirst("L").ToArray());
        Assert.Equal([(ushort)0, (ushort)6], a.RuleFollow("L").ToArray());   // 'a' (its own tail) and end of input
        Assert.Equal([(ushort)6], a.CallerFollow("L").ToArray());
        Assert.IsType<Choice>(a.Source.Rules[1].Body);
    }

    [Fact]
    public void AL0303_indirect_left_recursion()
    {
        GrammarAnalysis a = Analyze(
            Rule("S", Seq(R("A"), Eof)),
            Rule("A", Or(Seq(R("B"), T("a")), T("c"))),
            Rule("B", Or(Seq(R("A"), T("b")), T("d"))));
        GrammarDiagnostic d = Single(a, "AL0303");
        Assert.Contains("A -> B -> A", d.Message);
        Assert.Contains("Pratt", d.Message);
    }

    [Fact]
    public void AL0303_left_recursion_behind_a_nullable_prefix() =>
        Assert.Contains("L -> L", Single(Analyze(
            Rule("S", Seq(R("L"), Eof)),
            Rule("L", Or(Seq(Opt(T("a")), R("L"), T("b")), T("c")))), "AL0303").Message);

    [Fact]
    public void AL0303_not_reported_for_recursion_after_a_token() =>
        Assert.Empty(Analyze(
            Rule("S", Seq(R("A"), Eof)),
            Rule("A", Or(Seq(T("a"), R("B")), T("c"))),
            Rule("B", Seq(T("b"), R("A")))).Diagnostics);

    [Fact]
    public void AL0308_left_recursion_in_a_hidden_rule() =>
        Assert.Contains("Hidden", Single(Analyze(
            Rule("S", Seq(R("L"), Eof)),
            Rule("L", Or(Seq(R("L"), T("a")), T("c")), hidden: true)), "AL0308").Message);

    [Fact]
    public void AL0308_left_recursion_without_a_seed() =>
        Assert.Contains("never start", Single(Analyze(
            Rule("S", Seq(R("L"), Eof)),
            Rule("L", Seq(R("L"), T("a")))), "AL0308").Message);

    [Fact]
    public void AL0308_bare_self_alternative() =>
        Assert.Contains("just 'L'", Single(Analyze(
            Rule("S", Seq(R("L"), Eof)),
            Rule("L", Or(R("L"), T("a")))), "AL0308").Message);

    // ---- AL0304

    [Fact]
    public void AL0304_choice_alternatives_with_a_common_start()
    {
        GrammarDiagnostic d = Single(Analyze(Rule("S", Seq(Or(Seq(T("a"), T("b")), Seq(T("a"), T("c"))), Eof))), "AL0304");
        Assert.Contains("alternatives 1 (a + b) and 2 (a + c) can both start with 'a'", d.Message);
    }

    [Fact]
    public void AL0304_overlap_through_called_rules() =>
        Assert.Contains("'b'", Single(Analyze(
            Rule("S", Seq(Or(R("X"), R("Y")), Eof)),
            Rule("X", Or(T("a"), T("b"))),
            Rule("Y", Or(T("b"), T("c")))), "AL0304").Message);

    [Fact]
    public void AL0304_not_reported_for_disjoint_alternatives() =>
        Assert.Empty(Analyze(Rule("S", Seq(Or(Seq(T("a"), T("b")), T("c")), Eof))).Diagnostics);

    [Fact]
    public void AL0304_not_reported_when_the_first_alternative_is_guarded()
    {
        Assert.Empty(Analyze(Rule("S", Seq(Or(Try(Seq(T("a"), T("b"))), Seq(T("a"), T("c"))), Eof))).Diagnostics);
        Assert.Empty(Analyze(Rule("S", Seq(Or(Seq(Lookahead(Seq(T("a"), T("b"))), T("a"), T("b")), Seq(T("a"), T("c"))), Eof))).Diagnostics);
    }

    [Fact]
    public void AL0304_guard_on_the_second_alternative_does_not_help() =>
        Single(Analyze(Rule("S", Seq(Or(Seq(T("a"), T("c")), Try(Seq(T("a"), T("b")))), Eof))), "AL0304");

    [Fact]
    public void AL0304_nullable_alternative_against_what_follows_the_choice() =>
        Assert.Contains("'b'", Single(Analyze(Rule("S", Seq(Or(Opt(T("a")), T("b")), T("b"), Eof))), "AL0304").Message);

    [Fact]
    public void AL0304_two_nullable_alternatives() =>
        Assert.Contains("both match nothing", Single(Analyze(Rule("S", Seq(Or(Opt(T("a")), Many(T("b"))), Eof))), "AL0304").Message);

    [Fact]
    public void AL0304_optional_body_overlaps_its_follow()
    {
        Assert.Contains("Optional(a)", Single(Analyze(Rule("S", Seq(Opt(T("a")), T("a"), Eof))), "AL0304").Message);
        Assert.Empty(Analyze(Rule("S", Seq(Opt(T("a")), T("b"), Eof))).Diagnostics);
    }

    [Fact]
    public void AL0304_loop_body_overlaps_its_follow()
    {
        Assert.Contains("Many(a)", Single(Analyze(Rule("S", Seq(Many(T("a")), T("a"), Eof))), "AL0304").Message);
        Assert.Empty(Analyze(Rule("S", Seq(Many(T("a")), T("b"), Eof))).Diagnostics);
    }

    [Fact]
    public void AL0304_follow_comes_from_every_call_site()
    {
        // X is followed by 'b' in one place, so Many('b') inside X conflicts there.
        GrammarAnalysis a = Analyze(Rule("S", Seq(R("X"), T("c"), R("X"), T("b"), Eof)), Rule("X", Seq(T("a"), Many(T("b")))));
        Single(a, "AL0304");
    }

    [Fact]
    public void AL0304_separator_overlaps_what_follows_the_list()
    {
        Assert.Contains("separator", Single(Analyze(Rule("S", Seq(Sep(T("a"), T("b")), T("b"), Eof))), "AL0304").Message);
        Assert.Empty(Analyze(Rule("S", Seq(T("c"), Sep(T("a"), T("b")), T("d"), Eof))).Diagnostics);
    }

    [Fact]
    public void AL0304_trailing_separator_element_overlaps_what_follows() =>
        Assert.Contains("trailing", Single(Analyze(Rule("S", Seq(Sep(T("a"), T("b"), trailing: true), T("a"), Eof))), "AL0304").Message);

    [Fact]
    public void AL0304_left_recursive_tail_overlaps_the_callers_follow()
    {
        Assert.Contains("left-recursive part", Single(Analyze(
            Rule("S", Seq(R("L"), T("a"), Eof)),
            Rule("L", Or(Seq(R("L"), T("a"), T("b")), T("c")))), "AL0304").Message);
        Assert.Empty(Analyze(
            Rule("S", Seq(R("L"), T("d"), Eof)),
            Rule("L", Or(Seq(R("L"), T("a"), T("b")), T("c")))).Diagnostics);
    }

    // ---- AL0305

    [Fact]
    public void AL0305_nullable_loop_body()
    {
        Assert.Contains("never end", Single(Analyze(Rule("S", Seq(Many(Opt(T("a"))), Eof))), "AL0305").Message);
        Single(Analyze(Rule("S", Seq(OneOrMore(Many(T("a"))), Eof))), "AL0305");
        Assert.Empty(Analyze(Rule("S", Seq(Many(Seq(Opt(T("a")), T("b"))), Eof))).Diagnostics);
    }

    [Fact]
    public void AL0305_nullable_left_recursive_tail() =>
        Single(Analyze(Rule("S", Seq(R("L"), Eof)), Rule("L", Or(Seq(R("L"), Opt(T("a"))), T("c")))), "AL0305");

    // ---- AL0306

    private static GrammarAnalysis PrattGrammar(Expr primary, params PrattOperator[] ops) =>
        Analyze(Rule("S", Seq(R("E"), Eof)), Rule("E", Pratt(primary, ops)));

    [Fact]
    public void AL0306_not_reported_for_a_calc_like_table() =>
        Assert.Empty(PrattGrammar(Or(T("Id"), Node("Paren", Seq(T("d"), R("E"), T("e")))),
            Op(K.Prefix, 30, "b"), Op(K.InfixLeft, 20, "c"), Op(K.InfixLeft, 10, "a", "b"), Op(K.InfixRight, 40, "e")).Diagnostics);

    [Fact]
    public void AL0306_prefix_token_that_starts_the_primary() =>
        Assert.Contains("'a' is a prefix operator and can also start the primary",
            Single(PrattGrammar(Or(T("Id"), T("a")), Op(K.Prefix, 5, "a")), "AL0306").Message);

    [Fact]
    public void AL0306_duplicate_infix_and_infix_postfix_clash()
    {
        Assert.Contains("listed as a infix operator twice", Single(PrattGrammar(T("Id"), Op(K.InfixLeft, 1, "a"), Op(K.InfixLeft, 2, "a")), "AL0306").Message);
        Assert.Contains("both a postfix and a infix", Single(PrattGrammar(T("Id"), Op(K.Postfix, 3, "a"), Op(K.InfixRight, 2, "a")), "AL0306").Message);
    }

    [Fact]
    public void AL0306_mixed_associativity_at_one_power() =>
        Assert.Contains("share binding power 4", Single(PrattGrammar(T("Id"), Op(K.InfixLeft, 4, "a"), Op(K.InfixRight, 4, "b")), "AL0306").Message);

    [Fact]
    public void AL0306_non_positive_power_and_nullable_primary()
    {
        Assert.Contains("powers must be positive", Single(PrattGrammar(T("Id"), Op(K.InfixLeft, 0, "a")), "AL0306").Message);
        Assert.Contains("can match nothing", Single(PrattGrammar(Opt(T("Id")), Op(K.InfixLeft, 1, "a")), "AL0306").Message);
    }

    // ---- AL0307

    [Fact]
    public void AL0307_label_used_as_token_and_node()
    {
        GrammarDiagnostic d = Single(Analyze(
            Rule("S", Seq(Or(Seq(T("a"), As(T("Id"), "Name")), Seq(T("b"), As(R("X"), "Name"))), Eof)),
            Rule("X", T("c"))), "AL0307");
        Assert.Contains("Label 'Name' in node 'S' is used with different types: token, node", d.Message);
    }

    [Fact]
    public void AL0307_label_inside_and_outside_a_loop() =>
        Assert.Contains("token, list of token", Single(Analyze(
            Rule("S", Seq(As(T("a"), "X"), Many(As(T("b"), "X")), Eof))), "AL0307").Message);

    [Fact]
    public void AL0307_not_reported_for_compatible_uses_and_separate_nodes()
    {
        // Same type in two alternatives; Optional only makes the property nullable.
        Assert.Empty(Analyze(Rule("S", Seq(Or(Seq(T("a"), As(T("Id"), "Name")), Seq(T("b"), Opt(As(T("c"), "Name")))), Eof))).Diagnostics);
        // An inline node is its own scope.
        Assert.Empty(Analyze(
            Rule("S", Seq(As(T("a"), "X"), Node("Inner", Seq(T("b"), As(R("Y"), "X"))), Eof)),
            Rule("Y", T("c"))).Diagnostics);
    }

    // ---- AL0309

    [Fact]
    public void AL0309_label_that_cannot_be_a_property()
    {
        Assert.Contains("is not a C# identifier", Single(Analyze(Rule("S", Seq(As(T("a"), "my name"), Eof))), "AL0309").Message);
        Assert.Contains("is not a C# identifier", Single(Analyze(Rule("S", Seq(As(T("a"), "class"), Eof))), "AL0309").Message);
        Assert.Contains("collides with the member 'Kind'", Single(Analyze(Rule("S", Seq(As(T("a"), "Kind"), Eof))), "AL0309").Message);
    }

    [Fact]
    public void AL0309_not_reported_for_ordinary_labels() =>
        Assert.Empty(Analyze(Rule("S", Seq(As(T("a"), "Name_2"), As(T("b"), "Value"), Eof))).Diagnostics);

    // ---- AL0310

    [Fact]
    public void AL0310_names_starting_with_an_underscore_are_reserved()
    {
        Assert.Contains("Rule name '_X'", Single(Analyze(Rule("S", Seq(R("_X"), Eof)), Rule("_X", T("a"))), "AL0310").Message);
        Assert.Contains("Node kind '_Paren'", Single(Analyze(Rule("S", Seq(Node("_Paren", T("a")), Eof))), "AL0310").Message);
    }

    [Fact]
    public void AL0310_not_reported_for_an_underscore_inside_a_name() =>
        Assert.Empty(Analyze(Rule("S", Seq(R("X_Y"), Eof)), Rule("X_Y", T("a"))).Diagnostics);

    [Fact]
    public void Two_Pratt_rules_get_their_own_node_kinds()
    {
        GrammarAnalysis a = Analyze(
            Rule("S", Seq(R("E"), R("T"), Eof)),
            Rule("E", Pratt(T("Id"), Op(K.InfixLeft, 1, "d"))),
            Rule("T", Pratt(T("a"), Op(K.InfixLeft, 1, "b"))),
            Rule("BinaryExpr", T("c")));
        Assert.DoesNotContain(a.Diagnostics, d => d.Severity == GrammarSeverity.Error);
        Assert.Contains("_E_Binary", a.NodeKinds);
        Assert.Contains("_T_Binary", a.NodeKinds);
        Assert.Contains("_E_Primary", a.NodeKinds);
    }

    // ---- ordering

    [Fact]
    public void Errors_come_before_warnings()
    {
        GrammarAnalysis a = Analyze(Rule("S", Seq(Many(Opt(T("a"))), Eof)), Rule("Unused", T("b")));
        Assert.Equal(["AL0305", "AL0302"], Ids(a));
    }
}
