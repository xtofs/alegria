using System;
using System.Globalization;
using System.IO;
using System.Threading;
using Demo.Calc;
using Xunit;

namespace Alegria.Tests.Runtime;

public class WritableTests
{
    private readonly struct Number(double value) : IWritable
    {
        public void WriteTo(TextWriter writer)
        {
            writer.Write(value);
            writer.WriteLine();
        }
    }

    private sealed class Nested(IWritable inner) : IWritable
    {
        public void WriteTo(TextWriter writer)
        {
            writer.Write("[");
            writer.Write(inner.ToDisplayString());
            writer.Write("]");
        }
    }

    [Fact]
    public void Display_string_uses_invariant_culture_and_lf()
    {
        CultureInfo saved = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal("1.5\n", new Number(1.5).ToDisplayString());
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = saved;
        }
    }

    [Fact]
    public void Display_string_can_nest()
    {
        Assert.Equal("[[2\n]]", new Nested(new Nested(new Number(2))).ToDisplayString());
        Assert.Equal("3\n", new Number(3).ToDisplayString());
    }

    [Fact]
    public void Subtree_writes_like_the_tree_and_indents_its_children()
    {
        SyntaxTree tree = CalcParser.Parse("print 1;");
        string text = tree.ToDisplayString();
        Assert.Equal(text, tree.Root.ToDisplayString());
        Assert.Contains("\n├─ PrintStmt ", text);
        Assert.Contains("\n│  ├─ Print ", text);
    }

    [Fact]
    public void ToString_is_not_the_display_string()
    {
        SyntaxTree tree = CalcParser.Parse("print 1;");
        Assert.Equal("print 1;", tree.Root.ToString());
    }
}
