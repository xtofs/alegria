using System;
using System.Collections;
using System.Collections.Generic;

namespace Alegria;

/// <summary>Anything that wraps a <see cref="SyntaxNode"/>: typed wrappers and the group interfaces generated for them.</summary>
public interface ISyntaxWrapper
{
    /// <summary>The wrapped node.</summary>
    SyntaxNode Syntax { get; }
}

/// <summary>
/// Implemented by every generated wrapper class, so <see cref="SyntaxNode.As{T}"/> can check the
/// node kind and create the wrapper without reflection.
/// </summary>
/// <typeparam name="TSelf">The wrapper class itself.</typeparam>
public interface ISyntaxWrapper<TSelf> : ISyntaxWrapper where TSelf : SyntaxWrapper, ISyntaxWrapper<TSelf>
{
    /// <summary>True when <typeparamref name="TSelf"/> wraps nodes of <paramref name="kind"/>.</summary>
    static abstract bool CanWrap(ushort kind);

    /// <summary>Creates the wrapper; <see cref="SyntaxNode.As{T}"/> has checked the kind.</summary>
    static abstract TSelf Create(SyntaxNode node);
}

/// <summary>
/// Base class of the generated typed wrappers (section 11): a thin view over one red
/// <see cref="SyntaxNode"/>, with one property per <c>.As("Name")</c> label. Wrappers never throw:
/// a missing child is <c>null</c>, or a missing token for a required token.
/// </summary>
public abstract class SyntaxWrapper : ISyntaxWrapper
{
    private SyntaxShapeMatch? _match;

    /// <summary>Wraps <paramref name="syntax"/>.</summary>
    protected SyntaxWrapper(SyntaxNode syntax) => Syntax = syntax ?? throw new ArgumentNullException(nameof(syntax));

    /// <inheritdoc/>
    public SyntaxNode Syntax { get; }

    /// <summary>The node kind.</summary>
    public ushort Kind => Syntax.Kind;

    /// <summary>Span without the leading trivia of the first token.</summary>
    public TextSpan Span => Syntax.Span;

    /// <summary>Span including all trivia.</summary>
    public TextSpan FullSpan => Syntax.FullSpan;

    /// <summary>The full text of the node, trivia included.</summary>
    public override string ToString() => Syntax.ToFullString();

    /// <summary>The shape of this kind of node, with its labels.</summary>
    protected abstract SyntaxShape Shape { get; }

    /// <summary>Number of labels in <see cref="Shape"/>.</summary>
    protected abstract int LabelCount { get; }

    /// <summary>The labelled children, matched on first use and cached.</summary>
    public SyntaxShapeMatch ShapeMatch => _match ??= Shape.Match(Syntax, LabelCount);

    /// <summary>The first token labelled <paramref name="label"/>, or a zero-width missing token of <paramref name="missingKind"/>.</summary>
    protected SyntaxToken GetToken(int label, ushort missingKind) =>
        GetOptionalToken(label) ?? new SyntaxToken(GreenToken.CreateMissing(missingKind), Syntax, Syntax.Position + Syntax.Green.Width);

    /// <summary>The first token labelled <paramref name="label"/>, or null.</summary>
    protected SyntaxToken? GetOptionalToken(int label)
    {
        SyntaxShapeMatch match = ShapeMatch;
        for (int i = 0; i < match.Count(label); i++)
        {
            SyntaxElement child = Syntax.GetChild(match.ChildIndex(label, i));
            if (child.IsToken) return child.AsToken;
        }
        return null;
    }

    /// <summary>The first node labelled <paramref name="label"/>, or null.</summary>
    protected SyntaxNode? GetNode(int label)
    {
        SyntaxShapeMatch match = ShapeMatch;
        for (int i = 0; i < match.Count(label); i++)
        {
            SyntaxElement child = Syntax.GetChild(match.ChildIndex(label, i));
            if (child.IsNode) return child.AsNode;
        }
        return null;
    }

    /// <summary>The first child, node or token, labelled <paramref name="label"/>, or null.</summary>
    protected SyntaxElement? GetElement(int label)
    {
        SyntaxShapeMatch match = ShapeMatch;
        return match.Count(label) == 0 ? null : Syntax.GetChild(match.ChildIndex(label, 0));
    }

    /// <summary>All children labelled <paramref name="label"/>, converted by <paramref name="convert"/>.</summary>
    protected SyntaxList<T> GetList<T>(int label, Func<SyntaxElement, T> convert) => new(Syntax, ShapeMatch, label, convert, SyntaxList<T>.Filter.All);

    /// <summary>The elements and separators of a labelled <c>SeparatedBy</c>.</summary>
    protected SeparatedSyntaxList<T> GetSeparatedList<T>(int label, Func<SyntaxElement, T> convert) => new(Syntax, ShapeMatch, label, convert);
}

/// <summary>Wraps an error node: tokens skipped by error recovery.</summary>
public sealed class ErrorSyntax : SyntaxWrapper, ISyntaxWrapper<ErrorSyntax>
{
    private ErrorSyntax(SyntaxNode syntax) : base(syntax) { }

    static bool ISyntaxWrapper<ErrorSyntax>.CanWrap(ushort kind) => kind == GrammarInfo.ErrorNodeKind;

    static ErrorSyntax ISyntaxWrapper<ErrorSyntax>.Create(SyntaxNode node) => new(node);

    /// <inheritdoc/>
    protected override SyntaxShape Shape => SyntaxShape.Empty;

    /// <inheritdoc/>
    protected override int LabelCount => 0;
}

/// <summary>
/// The children of one label, as a read-only list: nodes as wrappers, tokens as
/// <see cref="SyntaxToken"/>, or both as <see cref="SyntaxElement"/>. Elements are created on access.
/// </summary>
/// <typeparam name="T">Element type.</typeparam>
public readonly struct SyntaxList<T> : IReadOnlyList<T>
{
    internal enum Filter { All, Elements, Separators }

    private readonly SyntaxNode? _node;
    private readonly int[]? _indices;
    private readonly Func<SyntaxElement, T>? _convert;

    internal SyntaxList(SyntaxNode node, SyntaxShapeMatch match, int label, Func<SyntaxElement, T> convert, Filter filter)
    {
        _node = node;
        _convert = convert;
        int count = 0;
        for (int i = 0; i < match.Count(label); i++)
            if (Keep(match, label, i, filter)) count++;
        var indices = new int[count];
        count = 0;
        for (int i = 0; i < match.Count(label); i++)
            if (Keep(match, label, i, filter)) indices[count++] = match.ChildIndex(label, i);
        _indices = indices;
    }

    private static bool Keep(SyntaxShapeMatch match, int label, int i, Filter filter) => filter switch
    {
        Filter.Elements => !match.IsSeparator(label, i),
        Filter.Separators => match.IsSeparator(label, i),
        _ => true,
    };

    /// <summary>Number of elements.</summary>
    public int Count => _indices?.Length ?? 0;

    /// <summary>The element at <paramref name="index"/>.</summary>
    public T this[int index] => _convert!(_node!.GetChild(_indices![index]));

    /// <summary>Returns an allocation-free enumerator.</summary>
    public Enumerator GetEnumerator() => new(this);

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Enumerator over the elements.</summary>
    public struct Enumerator : IEnumerator<T>
    {
        private readonly SyntaxList<T> _list;
        private int _index;

        internal Enumerator(SyntaxList<T> list)
        {
            _list = list;
            _index = -1;
        }

        /// <inheritdoc/>
        public readonly T Current => _list[_index];

        readonly object? IEnumerator.Current => Current;

        /// <inheritdoc/>
        public bool MoveNext() => ++_index < _list.Count;

        /// <inheritdoc/>
        public void Reset() => _index = -1;

        /// <inheritdoc/>
        public readonly void Dispose() { }
    }
}

/// <summary>
/// The elements of a labelled <c>SeparatedBy</c>, with its separators. Missing separators
/// inserted by error recovery are included, as zero-width tokens.
/// </summary>
/// <typeparam name="T">Element type.</typeparam>
public readonly struct SeparatedSyntaxList<T> : IReadOnlyList<T>
{
    private readonly SyntaxList<T> _elements;

    internal SeparatedSyntaxList(SyntaxNode node, SyntaxShapeMatch match, int label, Func<SyntaxElement, T> convert)
    {
        _elements = new SyntaxList<T>(node, match, label, convert, SyntaxList<T>.Filter.Elements);
        Separators = new SyntaxList<SyntaxToken>(node, match, label, static e => e.AsToken, SyntaxList<SyntaxToken>.Filter.Separators);
    }

    /// <summary>Number of elements.</summary>
    public int Count => _elements.Count;

    /// <summary>The element at <paramref name="index"/>.</summary>
    public T this[int index] => _elements[index];

    /// <summary>The separators, in source order.</summary>
    public SyntaxList<SyntaxToken> Separators { get; }

    /// <summary>Returns an allocation-free enumerator over the elements.</summary>
    public SyntaxList<T>.Enumerator GetEnumerator() => _elements.GetEnumerator();

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
