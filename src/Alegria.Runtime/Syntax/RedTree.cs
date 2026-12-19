using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Alegria;

/// <summary>
/// A node of the red tree: a view over a <see cref="GreenNode"/> that knows its parent and
/// absolute position. Child nodes are created lazily and cached.
/// </summary>
public sealed class SyntaxNode
{
    private readonly SyntaxTree? _tree;
    private SyntaxNode?[]? _childNodes;
    private int[]? _childOffsets;
    private SyntaxWrapper? _wrapper;

    internal SyntaxNode(GreenNode green, SyntaxNode? parent, int position, SyntaxTree? tree)
    {
        Green = green;
        Parent = parent;
        Position = position;
        _tree = tree;
    }

    /// <summary>Creates a root node over <paramref name="green"/> that belongs to no tree.</summary>
    public static SyntaxNode CreateRoot(GreenNode green) => new(green, null, 0, null);

    /// <summary>The underlying green node.</summary>
    public GreenNode Green { get; }

    /// <summary>The parent node, or null for the root.</summary>
    public SyntaxNode? Parent { get; }

    /// <summary>The tree this node belongs to, if any.</summary>
    public SyntaxTree? Tree => _tree ?? Parent?.Tree;

    /// <summary>The node kind.</summary>
    public ushort Kind => Green.Kind;

    /// <summary>Absolute offset of the node's first character, leading trivia included.</summary>
    public int Position { get; }

    /// <summary>Span including all trivia.</summary>
    public TextSpan FullSpan => new(Position, Green.Width);

    /// <summary>Span excluding the leading trivia of the first token.</summary>
    public TextSpan Span
    {
        get
        {
            int leading = FirstTokenLeadingTriviaWidth(Green);
            return new TextSpan(Position + leading, Green.Width - leading);
        }
    }

    /// <summary>True for error nodes (skipped tokens).</summary>
    public bool IsError => Kind == GrammarInfo.ErrorNodeKind;

    /// <summary>
    /// The typed wrapper of this node (section 11), or null when <typeparamref name="T"/> does not
    /// wrap this node's kind. The wrapper is created once and cached on the node, so asking twice
    /// returns the same instance.
    /// </summary>
    /// <typeparam name="T">A generated wrapper class, such as <c>LetStmtSyntax</c>.</typeparam>
    public T? As<T>() where T : SyntaxWrapper, ISyntaxWrapper<T>
    {
        if (_wrapper is T cached)
            return cached;
        if (!T.CanWrap(Kind))
            return null;
        T created = T.Create(this);
        _wrapper ??= created;
        return created;
    }

    /// <summary>
    /// The children, nodes and tokens, in source order, as an indexable list: <c>Count</c> and the
    /// last child are known without enumerating. Child nodes are created lazily and cached.
    /// </summary>
    public ChildSyntaxList ChildNodesAndTokens() => new(this);

    internal SyntaxElement GetChild(int index)
    {
        GreenElement child = Green.GetChild(index);
        int position = Position + ChildOffset(index);
        return child is GreenToken token
            ? new SyntaxElement(new SyntaxToken(token, this, position))
            : new SyntaxElement(GetChildNode(index, position));
    }

    private int ChildOffset(int index)
    {
        if (_childOffsets == null)
        {
            var offsets = new int[Green.ChildCount];
            int offset = 0;
            for (int i = 0; i < offsets.Length; i++)
            {
                offsets[i] = offset;
                offset += Green.GetChild(i).Width;
            }
            _childOffsets = offsets;
        }
        return _childOffsets[index];
    }

    /// <summary>The child nodes, in source order.</summary>
    public IEnumerable<SyntaxNode> ChildNodes()
    {
        foreach (SyntaxElement e in ChildNodesAndTokens())
            if (e.IsNode) yield return e.AsNode!;
    }

    /// <summary>All tokens of the subtree, in source order, missing tokens included.</summary>
    public IEnumerable<SyntaxToken> DescendantTokens()
    {
        foreach (SyntaxElement e in ChildNodesAndTokens())
        {
            if (e.IsToken)
                yield return e.AsToken;
            else
                foreach (SyntaxToken t in e.AsNode!.DescendantTokens())
                    yield return t;
        }
    }

    /// <summary>All nodes of the subtree, this one included, in pre-order.</summary>
    public IEnumerable<SyntaxNode> DescendantNodesAndSelf()
    {
        yield return this;
        foreach (SyntaxNode child in ChildNodes())
            foreach (SyntaxNode n in child.DescendantNodesAndSelf())
                yield return n;
    }

    /// <summary>The full text of the subtree, trivia included.</summary>
    public string ToFullString() => Green.ToFullString();

    /// <inheritdoc/>
    public override string ToString() => Green.ToFullString();

    /// <summary>
    /// Prints the subtree as an ASCII-art tree (box-drawing branches, after Andrew Lock's
    /// "Creating an ASCII-art tree in C#"): one line per node with its kind and full span, one
    /// per token with its kind, span and text, and trivia on the token it leads. Uses the tree's
    /// <see cref="GrammarInfo"/> for names when there is one.
    /// </summary>
    [Obsolete("Use Dump(TextWriter, GrammarInfo?) instead for less allocations.")]
    public string Dump(GrammarInfo? info = null)
    {
        info ??= Tree?.Info;
        var writer = new StringWriter();
        AppendNodeLine(writer, this, info);
        DumpChildren(this, string.Empty, info, writer);
        return writer.ToString();
    }

    /// <summary>
    /// Write the subtree as an ASCII-art tree (box-drawing branches, after Andrew Lock's
    /// "Creating an ASCII-art tree in C#"): one line per node with its kind and full span, one
    /// per token with its kind, span and text, and trivia on the token it leads. Uses the tree's
    /// <see cref="GrammarInfo"/> for names when there is one.
    /// <param name="writer">The writer to which the tree is written.</param>
    /// <param name="info">Grammar information used for kind names, or the tree's grammar information when omitted.</param>
    /// </summary>
    public void Dump(TextWriter writer, GrammarInfo? info = null)
    {
        info ??= Tree?.Info;
        AppendNodeLine(writer, this, info);
        DumpChildren(this, string.Empty, info, writer);
    }

    private const string Branch = "\u251C\u2500 ";     // "├─ "
    private const string LastBranch = "\u2514\u2500 "; // "└─ "
    private const string Pipe = "\u2502  ";            // "│  "
    private const string Space = "   ";                // "   "

    private static void DumpChildren(SyntaxNode node, string indent, GrammarInfo? info, TextWriter writer)
    {
        ChildSyntaxList children = node.ChildNodesAndTokens();
        for (int i = 0; i < children.Count; i++)
        {
            bool isLast = i == children.Count - 1;
            SyntaxElement child = children[i];
            writer.Write(indent);
            writer.Write(isLast ? LastBranch : Branch);
            if (child.IsNode)
            {
                AppendNodeLine(writer, child.AsNode!, info);
                DumpChildren(child.AsNode!, indent + (isLast ? Space : Pipe), info, writer);
            }
            else
            {
                AppendTokenLine(writer, child.AsToken, info);
            }
        }
    }

    private static void AppendNodeLine(TextWriter writer, SyntaxNode node, GrammarInfo? info)
    {
        writer.Write(info?.NodeKindName(node.Kind) ?? node.Kind.ToString());
        writer.Write(' ');
        writer.Write(node.FullSpan);
        writer.WriteLine();
    }

    private static void AppendTokenLine(TextWriter writer, SyntaxToken token, GrammarInfo? info)
    {
        writer.Write(info?.TokenKindName(token.Kind) ?? token.Kind.ToString());
        writer.Write(' ');
        writer.Write(token.Span);
        if (token.IsMissing)
        { writer.Write(" missing"); }
        else
        {
            writer.Write(' ');
            writer.Write(Quote(token.Text));
        }
        if (token.Green.LeadingTrivia.Length > 0)
        {
            writer.Write("  trivia:");
            foreach (GreenTrivia t in token.Green.LeadingTrivia)
            {
                writer.Write(' ');
                writer.Write(info?.TokenKindName(t.Kind) ?? t.Kind.ToString());
                writer.Write(' ');
                writer.Write(Quote(t.Text));
            }
        }
        writer.WriteLine();
    }

    // private static string Quote(string text) =>
    //     "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t") + "\"";
    private static string Quote(string text)
    {
        return string.Create(text.Length + 2, text, static (span, text) =>
        {
            span[0] = '"';
            for (int i = 0; i < text.Length; i++)
            {
                var ch = text[i];
                span[i + 1] = ch <= 32 ? (char)(ch + 0x2400) : ch;
            }
            span[^1] = '"';
        });
    }

    private SyntaxNode GetChildNode(int index, int position)
    {
        _childNodes ??= new SyntaxNode?[Green.ChildCount];
        return _childNodes[index] ??= new SyntaxNode((GreenNode)Green.GetChild(index), this, position, null);
    }

    private static int FirstTokenLeadingTriviaWidth(GreenElement element)
    {
        while (true)
        {
            if (element is GreenToken token)
                return token.LeadingTriviaWidth;
            var node = (GreenNode)element;
            GreenElement? next = null;
            foreach (GreenElement child in node.Children)
            {
                if (child.Width > 0) { next = child; break; }
            }
            if (next == null)
                return 0;
            element = next;
        }
    }
}

/// <summary>The children of a <see cref="SyntaxNode"/>, nodes and tokens, as an indexable list.</summary>
public readonly struct ChildSyntaxList : IReadOnlyList<SyntaxElement>
{
    private readonly SyntaxNode _node;

    internal ChildSyntaxList(SyntaxNode node) => _node = node;

    /// <summary>Number of children.</summary>
    public int Count => _node.Green.ChildCount;

    /// <summary>The child at <paramref name="index"/>.</summary>
    public SyntaxElement this[int index] => _node.GetChild(index);

    /// <summary>The first child; the list must not be empty.</summary>
    public SyntaxElement First() => this[0];

    /// <summary>The last child; the list must not be empty.</summary>
    public SyntaxElement Last() => this[Count - 1];

    /// <summary>Returns an allocation-free enumerator.</summary>
    public Enumerator GetEnumerator() => new(this);

    IEnumerator<SyntaxElement> IEnumerable<SyntaxElement>.GetEnumerator() => GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Enumerator over the children.</summary>
    public struct Enumerator : IEnumerator<SyntaxElement>
    {
        private readonly ChildSyntaxList _list;
        private int _index;

        internal Enumerator(ChildSyntaxList list)
        {
            _list = list;
            _index = -1;
        }

        /// <inheritdoc/>
        public readonly SyntaxElement Current => _list[_index];

        readonly object System.Collections.IEnumerator.Current => Current;

        /// <inheritdoc/>
        public bool MoveNext() => ++_index < _list.Count;

        /// <inheritdoc/>
        public void Reset() => _index = -1;

        /// <inheritdoc/>
        public readonly void Dispose() { }
    }
}

/// <summary>A token of the red tree: a green token plus its parent and absolute position.</summary>
public readonly struct SyntaxToken
{
    internal SyntaxToken(GreenToken green, SyntaxNode parent, int position)
    {
        Green = green;
        Parent = parent;
        Position = position;
    }

    /// <summary>The underlying green token.</summary>
    public GreenToken Green { get; }

    /// <summary>The node that contains the token.</summary>
    public SyntaxNode Parent { get; }

    /// <summary>Absolute offset of the token's first character, leading trivia included.</summary>
    public int Position { get; }

    /// <summary>The token kind.</summary>
    public ushort Kind => Green.Kind;

    /// <summary>The token text, without trivia.</summary>
    public string Text => Green.Text;

    /// <summary>True when the token was inserted by error recovery.</summary>
    public bool IsMissing => Green.IsMissing;

    /// <summary>
    /// A token of the same kind, trivia, flags and place with different text: the building block
    /// of rewriters (see <see cref="SyntaxRewriter.VisitToken"/>). The original tree is unchanged.
    /// </summary>
    public SyntaxToken WithText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return WithGreen(new GreenToken(Kind, text, Green.LeadingTrivia.ToArray(), Green.Flags & ~TokenFlags.Missing, Green.Mode));
    }

    /// <summary>A token at the same place that wraps <paramref name="green"/> instead.</summary>
    public SyntaxToken WithGreen(GreenToken green)
    {
        ArgumentNullException.ThrowIfNull(green);
        return new SyntaxToken(green, Parent, Position);
    }

    /// <summary>Span of the token text, without trivia.</summary>
    public TextSpan Span => new(Position + Green.LeadingTriviaWidth, Green.Text.Length);

    /// <summary>Span including leading trivia.</summary>
    public TextSpan FullSpan => new(Position, Green.Width);

    /// <inheritdoc/>
    public override string ToString() => Green.Text;
}

/// <summary>Either a <see cref="SyntaxNode"/> or a <see cref="SyntaxToken"/>.</summary>
public readonly struct SyntaxElement
{
    private readonly SyntaxNode? _node;
    private readonly SyntaxToken _token;

    /// <summary>Wraps a node.</summary>
    public SyntaxElement(SyntaxNode node)
    {
        _node = node;
        _token = default;
    }

    /// <summary>Wraps a token.</summary>
    public SyntaxElement(SyntaxToken token)
    {
        _node = null;
        _token = token;
    }

    /// <summary>True when this is a node.</summary>
    public bool IsNode => _node != null;

    /// <summary>True when this is a token.</summary>
    public bool IsToken => _node == null;

    /// <summary>The node, or null.</summary>
    public SyntaxNode? AsNode => _node;

    /// <summary>The token; only meaningful when <see cref="IsToken"/>.</summary>
    public SyntaxToken AsToken => _token;

    /// <summary>The kind of the node or token.</summary>
    public ushort Kind => _node?.Kind ?? _token.Kind;
}

/// <summary>The result of a parse: the source, the tree, the tokens and all diagnostics.</summary>
public sealed class SyntaxTree
{
    /// <summary>Creates a tree over <paramref name="root"/>.</summary>
    public SyntaxTree(GreenNode root, TokenBuffer tokens, IReadOnlyList<Diagnostic> diagnostics, GrammarInfo info)
    {
        Tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
        Diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        Info = info ?? throw new ArgumentNullException(nameof(info));
        Root = new SyntaxNode(root ?? throw new ArgumentNullException(nameof(root)), null, 0, this);
    }

    /// <summary>The source text.</summary>
    public string Source => Tokens.Source;

    /// <summary>The root node.</summary>
    public SyntaxNode Root { get; }

    /// <summary>The token buffer the tree was parsed from.</summary>
    public TokenBuffer Tokens { get; }

    /// <summary>Lexer and parser diagnostics, in the order they were reported.</summary>
    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    /// <summary>Names and kinds of the grammar.</summary>
    public GrammarInfo Info { get; }



    /// <summary>Prints the tree; see <see cref="SyntaxNode.Dump(GrammarInfo?)"/>.</summary>
    [Obsolete("Use Dump(TextWriter) instead for less allocations.")]
    public string Dump() => Root.Dump(Info);

    /// <summary>
    /// Writes the tree to <paramref name="writer"/>; see <see cref="SyntaxNode.Dump(TextWriter, GrammarInfo?)"/>.
    /// </summary>
    /// <param name="writer"></param>
    public void Dump(TextWriter writer) => Root.Dump(writer, Info);
}
