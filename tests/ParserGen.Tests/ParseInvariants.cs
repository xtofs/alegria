using System.Linq;
using Xunit;

namespace ParserGen.Tests;

/// <summary>The recovery invariants of section 10, checked on any parse result.</summary>
internal static class ParseInvariants
{
    public static void AssertHold(string source, SyntaxTree tree)
    {
        // Lossless: the tree's text is the source.
        Assert.Equal(source, tree.Root.ToFullString());

        // All tokens consumed, in order, each exactly once, by the parser itself (not the
        // tree builder's safety net, which would show up as a trailing error node holding
        // the end-of-input token).
        SyntaxToken[] real = tree.Root.DescendantTokens().Where(t => !t.IsMissing).ToArray();
        Assert.Equal(tree.Tokens.Count, real.Length);
        Assert.Equal(tree.Info.EndOfInputKind, real[^1].Kind);
        Assert.False(real[^1].Parent.IsError && real[^1].Parent.Parent == tree.Root,
            "the parser stopped before consuming end of input");

        // Every error node and missing token comes with at least one diagnostic.
        bool hasErrorNode = tree.Root.DescendantNodesAndSelf().Any(n => n.IsError);
        bool hasMissing = tree.Root.DescendantTokens().Any(t => t.IsMissing);
        bool hasErrorToken = real.Any(t => (t.Green.Flags & TokenFlags.Error) != 0);
        if (hasErrorNode || hasMissing || hasErrorToken)
            Assert.NotEmpty(tree.Diagnostics);

        // Diagnostics point inside the source.
        foreach (Diagnostic d in tree.Diagnostics)
            Assert.InRange(d.Span.End, 0, source.Length);
    }
}
