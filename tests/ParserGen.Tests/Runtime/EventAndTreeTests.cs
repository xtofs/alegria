using System;
using Xunit;

namespace ParserGen.Tests.Runtime;

public class EventAndTreeTests
{
    // A tiny token vocabulary for building buffers by hand.
    private const ushort A = 1, Plus = 2, Ws = 3, Eof = 4;
    private const ushort Root = 1, Binary = 2, Inner = 3;

    private static TokenBuffer Tokens(string source)
    {
        // Every char is a token: 'a' => A, '+' => Plus, ' ' => trivia.
        var b = new TokenBufferBuilder(source);
        for (int i = 0; i < source.Length; i++)
        {
            switch (source[i])
            {
                case ' ': b.AddTrivia(Ws, i, 1); break;
                case '+': b.AddToken(Plus, i, 1); break;
                default: b.AddToken(A, i, 1); break;
            }
        }
        return b.Complete(Eof);
    }

    [Fact]
    public void Token_buffer_attaches_leading_trivia_and_ends_with_end_of_input()
    {
        TokenBuffer t = Tokens(" a +a ");
        Assert.Equal(4, t.Count);
        Assert.Equal(new[] { A, Plus, A, Eof }, Kinds(t));
        Assert.Equal(1, t.LeadingTrivia(0).Length);
        Assert.Equal(1, t.LeadingTrivia(1).Length);
        Assert.Equal(0, t.LeadingTrivia(2).Length);
        Assert.Equal(1, t.LeadingTrivia(3).Length); // trailing trivia goes to end of input
        Assert.Equal(6, t[3].Start);
        Assert.Equal(" ", t.TextOf(t.LeadingTrivia(3)[0]).ToString());
    }

    [Fact]
    public void Token_snapshot_is_16_bytes_and_kinds_are_dense()
    {
        Assert.Equal(16, System.Runtime.CompilerServices.Unsafe.SizeOf<Token>());
        TokenBuffer t = Tokens("a+a");
        Assert.Equal(new[] { A, Plus, A, Eof }, t.Kinds.ToArray());
        Assert.Equal(new Token(Plus, 0, TokenFlags.None, 1, 1, 0), t[1]);
    }

    [Fact]
    public void Token_buffer_flags_tokens_preceded_by_a_newline()
    {
        var b = new TokenBufferBuilder("a\nb");
        b.AddToken(A, 0, 1);
        b.AddTrivia(Ws, 1, 1);
        b.AddToken(A, 2, 1);
        TokenBuffer t = b.Complete(Eof);
        Assert.Equal(TokenFlags.None, t[0].Flags);
        Assert.Equal(TokenFlags.PrecededByNewline, t[1].Flags);
    }

    [Fact]
    public void Precede_wraps_a_completed_node_without_moving_events()
    {
        TokenBuffer t = Tokens("a+a");
        var events = new EventBuffer();
        Marker root = events.Start();
        Marker lhs = events.Start();
        events.Token(A, 0);
        CompletedMarker lhsDone = events.Complete(lhs, Inner);
        Marker bin = events.Precede(lhsDone);
        events.Token(Plus, 1);
        Marker rhs = events.Start();
        events.Token(A, 2);
        events.Complete(rhs, Inner);
        events.Complete(bin, Binary);
        events.Token(Eof, 3);
        events.Complete(root, Root);

        GreenNode green = TreeBuilder.Build(events.Events, t);
        Assert.Equal("Root(Binary(Inner(A) Plus Inner(A)) Eof)", Shape(green));
        Assert.Equal("a+a", green.ToFullString());
    }

    [Fact]
    public void Abandoned_marker_attaches_children_to_the_parent()
    {
        TokenBuffer t = Tokens("a");
        var events = new EventBuffer();
        Marker root = events.Start();
        Marker dropped = events.Start();
        events.Token(A, 0);
        events.Abandon(dropped);
        events.Token(Eof, 1);
        events.Complete(root, Root);
        Assert.Equal("Root(A Eof)", Shape(TreeBuilder.Build(events.Events, t)));
    }

    [Fact]
    public void Rewind_drops_events_and_forward_parents_set_after_the_checkpoint()
    {
        TokenBuffer t = Tokens("a");
        var events = new EventBuffer();
        Marker root = events.Start();
        Marker inner = events.Start();
        events.Token(A, 0);
        CompletedMarker innerDone = events.Complete(inner, Inner);

        int checkpoint = events.Checkpoint;
        Marker wrapper = events.Precede(innerDone); // speculative wrap, then rewound
        events.Complete(wrapper, Binary);
        events.Rewind(checkpoint);

        Assert.Equal(0, events[innerDone.Index].Payload);
        events.Token(Eof, 1);
        events.Complete(root, Root);
        Assert.Equal("Root(Inner(A) Eof)", Shape(TreeBuilder.Build(events.Events, t)));
    }

    [Fact]
    public void Missing_tokens_are_zero_width_and_unconsumed_tokens_land_in_an_error_node()
    {
        TokenBuffer t = Tokens("a a");
        var events = new EventBuffer();
        Marker root = events.Start();
        events.Token(A, 0);
        events.Missing(Plus);
        events.Complete(root, Root);

        GreenNode green = TreeBuilder.Build(events.Events, t);
        Assert.Equal("Root(A Plus! Error(A Eof))", Shape(green));
        Assert.Equal("a a", green.ToFullString());
    }

    [Fact]
    public void Red_tree_computes_absolute_spans()
    {
        TokenBuffer t = Tokens(" a + a");
        var events = new EventBuffer();
        Marker root = events.Start();
        Marker bin = events.Start();
        events.Token(A, 0);
        events.Token(Plus, 1);
        events.Token(A, 2);
        events.Complete(bin, Binary);
        events.Token(Eof, 3);
        events.Complete(root, Root);

        SyntaxNode node = SyntaxNode.CreateRoot(TreeBuilder.Build(events.Events, t));
        SyntaxNode binary = Assert.Single(node.ChildNodes());
        Assert.Equal(new TextSpan(0, 6), binary.FullSpan);
        Assert.Equal(new TextSpan(1, 5), binary.Span);
        SyntaxToken[] tokens = [.. binary.DescendantTokens()];
        Assert.Equal(new TextSpan(3, 1), tokens[1].Span);
        Assert.Equal(new TextSpan(2, 2), tokens[1].FullSpan);
        Assert.Equal(new TextSpan(5, 1), tokens[2].Span);
    }

    [Fact]
    public void Completing_a_marker_twice_is_api_misuse()
    {
        var events = new EventBuffer();
        Marker m = events.Start();
        events.Complete(m, Root);
        Assert.Throws<InvalidOperationException>(() => events.Complete(m, Root));
    }

    private static ushort[] Kinds(TokenBuffer t)
    {
        var kinds = new ushort[t.Count];
        for (int i = 0; i < t.Count; i++) kinds[i] = t[i].Kind;
        return kinds;
    }

    private static string Shape(GreenElement e)
    {
        if (e is GreenToken tok)
            return (tok.Kind switch { A => "A", Plus => "Plus", Eof => "Eof", _ => "?" }) + (tok.IsMissing ? "!" : "");
        var node = (GreenNode)e;
        string name = node.Kind switch { 0 => "Error", Root => "Root", Binary => "Binary", Inner => "Inner", _ => "?" };
        var parts = new string[node.ChildCount];
        for (int i = 0; i < parts.Length; i++) parts[i] = Shape(node.GetChild(i));
        return name + "(" + string.Join(" ", parts) + ")";
    }
}
