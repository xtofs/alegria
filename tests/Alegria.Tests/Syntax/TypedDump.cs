using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using Xunit;

namespace Alegria.Tests.Syntax;

/// <summary>
/// Prints a tree through its typed wrappers only: each wrapper with the properties its labels
/// generate, recursively. Reflection keeps it independent of the grammar, so it works for the
/// samples and for grammars compiled in a test.
/// </summary>
internal static class TypedDump
{
    public static string Of(SyntaxWrapper root, GrammarInfo info, Func<SyntaxNode, SyntaxWrapper?> wrap)
    {
        var w = new StringWriter { NewLine = "\n" };
        Node(w, root, info, wrap, "");
        return w.ToString();
    }

    private static void Node(TextWriter w, ISyntaxWrapper node, GrammarInfo info, Func<SyntaxNode, SyntaxWrapper?> wrap, string indent)
    {
        w.Write(node.GetType().Name);
        w.Write(' ');
        w.Write(node.Syntax.FullSpan);
        w.Write('\n');
        var covered = new System.Collections.Generic.HashSet<SyntaxNode>();
        foreach (PropertyInfo p in Labels(node.GetType()))
        {
            object? value = p.GetValue(node);
            Cover(value, covered);
            w.Write(indent + "  ." + p.Name + " = ");
            Value(w, value, info, wrap, indent + "  ");
        }
        // Child nodes no label reaches are printed too (marked ~), so the dump shows the whole tree.
        foreach (SyntaxNode child in node.Syntax.ChildNodes())
        {
            if (covered.Contains(child)) continue;
            w.Write(indent + "  ~ ");
            Node(w, wrap(child)!, info, wrap, indent + "  ");
        }
    }

    private static void Cover(object? value, System.Collections.Generic.HashSet<SyntaxNode> covered)
    {
        switch (value)
        {
            case ISyntaxWrapper n: covered.Add(n.Syntax); break;
            case SyntaxElement { IsNode: true } e: covered.Add(e.AsNode!); break;
            case IEnumerable list: foreach (object item in list) Cover(item, covered); break;
        }
    }

    /// <summary>The label properties of a wrapper type, in declaration order.</summary>
    public static PropertyInfo[] Labels(Type wrapper) =>
        wrapper.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .OrderBy(p => p.MetadataToken).ToArray();

    private static void Value(TextWriter w, object? value, GrammarInfo info, Func<SyntaxNode, SyntaxWrapper?> wrap, string indent)
    {
        switch (value)
        {
            case null:
                w.Write("null\n");
                break;
            case SyntaxToken t:
                w.Write(Token(t, info) + "\n");
                break;
            case SyntaxElement e:
                if (e.IsNode) Value(w, wrap(e.AsNode!), info, wrap, indent);
                else Value(w, e.AsToken, info, wrap, indent);
                break;
            case ISyntaxWrapper node:
                Node(w, node, info, wrap, indent);
                break;
            case IEnumerable list:
            {
                object[] items = list.Cast<object>().ToArray();
                w.Write($"list({items.Length})");
                PropertyInfo? separators = value.GetType().GetProperty("Separators");
                if (separators != null)
                {
                    var seps = ((IEnumerable)separators.GetValue(value)!).Cast<SyntaxToken>().ToArray();
                    w.Write(" separators: " + (seps.Length == 0 ? "none" : string.Join(" ", seps.Select(s => Token(s, info)))));
                }
                w.Write('\n');
                for (int i = 0; i < items.Length; i++)
                {
                    w.Write(indent + "  [" + i + "] ");
                    Value(w, items[i], info, wrap, indent + "  ");
                }
                break;
            }
            default:
                throw new InvalidOperationException("unexpected property type " + value.GetType());
        }
    }

    private static string Token(SyntaxToken t, GrammarInfo info) =>
        info.TokenKindName(t.Kind) + (t.IsMissing ? " missing" : " \"" + t.Text + "\"");

    /// <summary>Reads every label property of every node in the tree; returns how many values were read.</summary>
    public static int TouchAll(SyntaxNode root, Func<SyntaxNode, SyntaxWrapper?> wrap)
    {
        int count = 0;
        foreach (SyntaxNode node in root.DescendantNodesAndSelf())
        {
            SyntaxWrapper? wrapper = wrap(node);
            Assert.NotNull(wrapper);
            foreach (PropertyInfo p in Labels(wrapper.GetType()))
            {
                object? value = p.GetValue(wrapper);
                count++;
                switch (value)
                {
                    case SyntaxToken t:
                        Assert.True(t.IsMissing || IsChild(node, t.Green), $"{p.Name} is not a child");
                        break;
                    case ISyntaxWrapper child:
                        Assert.Same(node, child.Syntax.Parent);
                        break;
                    case SyntaxElement e:
                        Assert.True(e.IsNode ? e.AsNode!.Parent == node : IsChild(node, e.AsToken.Green));
                        break;
                    case IEnumerable list:
                        foreach (object item in list)
                            if (item is ISyntaxWrapper n) Assert.Same(node, n.Syntax.Parent);
                        break;
                }
            }
        }
        return count;
    }

    private static bool IsChild(SyntaxNode node, GreenElement green)
    {
        foreach (GreenElement child in node.Green.Children)
            if (ReferenceEquals(child, green)) return true;
        return false;
    }
}
