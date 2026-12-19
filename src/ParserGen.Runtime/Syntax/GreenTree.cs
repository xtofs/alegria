using System;
using System.Text;

namespace ParserGen;

/// <summary>
/// An immutable, position-free tree element. Green elements store widths only, never absolute
/// positions (decision D7), so subtrees can be shared between trees.
/// </summary>
public abstract class GreenElement
{
    private protected GreenElement(ushort kind, int width)
    {
        Kind = kind;
        Width = width;
    }

    /// <summary>Token kind for tokens, node kind for nodes.</summary>
    public ushort Kind { get; }

    /// <summary>Full width in characters, including all trivia inside the element.</summary>
    public int Width { get; }

    /// <summary>True for <see cref="GreenToken"/>.</summary>
    public abstract bool IsToken { get; }

    /// <summary>Appends the full text, trivia included.</summary>
    public abstract void WriteTo(StringBuilder builder);

    /// <summary>The full text, trivia included.</summary>
    public string ToFullString()
    {
        var sb = new StringBuilder(Width);
        WriteTo(sb);
        return sb.ToString();
    }
}

/// <summary>A trivia piece (whitespace, comment) attached to a token.</summary>
/// <param name="Kind">The trivia token kind.</param>
/// <param name="Text">The trivia text.</param>
public readonly record struct GreenTrivia(ushort Kind, string Text);

/// <summary>An immutable token with its leading trivia.</summary>
public sealed class GreenToken : GreenElement
{
    private static readonly GreenTrivia[] NoTrivia = Array.Empty<GreenTrivia>();
    private readonly GreenTrivia[] _leadingTrivia;

    /// <summary>Creates a token.</summary>
    public GreenToken(ushort kind, string text, GreenTrivia[]? leadingTrivia = null, TokenFlags flags = TokenFlags.None, byte mode = 0)
        : base(kind, text.Length + TriviaWidth(leadingTrivia))
    {
        Text = text;
        _leadingTrivia = leadingTrivia ?? NoTrivia;
        Flags = flags;
        Mode = mode;
    }

    /// <summary>Creates a zero-width missing token, inserted by error recovery.</summary>
    public static GreenToken CreateMissing(ushort kind) => new(kind, string.Empty, null, TokenFlags.Missing);

    /// <summary>The token text, without trivia.</summary>
    public string Text { get; }

    /// <summary>Leading trivia.</summary>
    public ReadOnlySpan<GreenTrivia> LeadingTrivia => _leadingTrivia;

    /// <summary>Width of the leading trivia.</summary>
    public int LeadingTriviaWidth => Width - Text.Length;

    /// <summary>Token flags.</summary>
    public TokenFlags Flags { get; }

    /// <summary>Lexer mode the token was lexed in.</summary>
    public byte Mode { get; }

    /// <summary>True when the token was inserted by error recovery.</summary>
    public bool IsMissing => (Flags & TokenFlags.Missing) != 0;

    /// <inheritdoc/>
    public override bool IsToken => true;

    /// <inheritdoc/>
    public override void WriteTo(StringBuilder builder)
    {
        foreach (GreenTrivia t in _leadingTrivia)
            builder.Append(t.Text);
        builder.Append(Text);
    }

    private static int TriviaWidth(GreenTrivia[]? trivia)
    {
        int width = 0;
        if (trivia != null)
            foreach (GreenTrivia t in trivia)
                width += t.Text.Length;
        return width;
    }
}

/// <summary>An immutable node.</summary>
public sealed class GreenNode : GreenElement
{
    private readonly GreenElement[] _children;

    /// <summary>Creates a node; its width is the sum of its children's widths.</summary>
    public GreenNode(ushort kind, GreenElement[] children)
        : base(kind, SumWidths(children))
    {
        _children = children;
    }

    /// <summary>The children, in source order.</summary>
    public ReadOnlySpan<GreenElement> Children => _children;

    /// <summary>Number of children.</summary>
    public int ChildCount => _children.Length;

    /// <summary>Child at <paramref name="index"/>.</summary>
    public GreenElement GetChild(int index) => _children[index];

    /// <inheritdoc/>
    public override bool IsToken => false;

    /// <inheritdoc/>
    public override void WriteTo(StringBuilder builder)
    {
        foreach (GreenElement child in _children)
            child.WriteTo(builder);
    }

    private static int SumWidths(GreenElement[] children)
    {
        int width = 0;
        foreach (GreenElement c in children)
            width += c.Width;
        return width;
    }
}
