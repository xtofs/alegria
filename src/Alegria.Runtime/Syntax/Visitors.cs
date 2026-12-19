using System;
using System.Collections.Generic;

namespace Alegria;

/// <summary>
/// Base of the generated <c>XSyntaxVisitor&lt;TResult&gt;</c> (section 11): one virtual
/// <c>VisitX</c> per node kind, dispatched on the node kind. The default visits the child nodes
/// and combines their results with <see cref="AggregateResult"/> (the last child's result, unless
/// overridden), so a visitor only overrides the kinds it cares about.
/// </summary>
/// <typeparam name="TResult">What each visit returns.</typeparam>
public abstract class SyntaxVisitor<TResult>
{
    /// <summary>Visits a wrapper; dispatches to the <c>VisitX</c> method of its kind. Null gives <see cref="DefaultResult"/>.</summary>
    public abstract TResult? Visit(ISyntaxWrapper? node);

    /// <summary>Visits the typed wrapper of <paramref name="node"/>.</summary>
    public TResult? Visit(SyntaxNode? node) => node is null ? DefaultResult : Visit((ISyntaxWrapper?)Wrap(node));

    /// <summary>Visits an error node; the default visits its child nodes.</summary>
    public virtual TResult? VisitError(ErrorSyntax node) => DefaultVisit(node);

    /// <summary>The typed wrapper of <paramref name="node"/> in this visitor's grammar, or null for an unknown kind.</summary>
    protected abstract SyntaxWrapper? Wrap(SyntaxNode node);

    /// <summary>Visits the child nodes of <paramref name="node"/> and aggregates their results.</summary>
    protected virtual TResult? DefaultVisit(ISyntaxWrapper node)
    {
        ArgumentNullException.ThrowIfNull(node);
        TResult? result = DefaultResult;
        foreach (SyntaxElement child in node.Syntax.ChildNodesAndTokens())
        {
            if (child.IsNode && Wrap(child.AsNode!) is { } wrapper)
                result = AggregateResult(result, Visit(wrapper));
        }
        return result;
    }

    /// <summary>The result of visiting a node without children, or null.</summary>
    protected virtual TResult? DefaultResult => default;

    /// <summary>Combines the result so far with the next child's result; the default keeps the latest.</summary>
    protected virtual TResult? AggregateResult(TResult? aggregate, TResult? childResult) => childResult;
}

/// <summary>
/// Base of the generated <c>XSyntaxWalker</c> (section 11): visits the whole subtree depth-first,
/// nodes through their <c>VisitX</c> methods and tokens through <see cref="VisitToken"/>.
/// Override a <c>VisitX</c> method and call the base to keep descending.
/// </summary>
public abstract class SyntaxWalker
{
    /// <summary>Visits a wrapper; dispatches to the <c>VisitX</c> method of its kind.</summary>
    public abstract void Visit(ISyntaxWrapper? node);

    /// <summary>Visits the typed wrapper of <paramref name="node"/>.</summary>
    public void Visit(SyntaxNode? node)
    {
        if (node is not null && Wrap(node) is { } wrapper) Visit(wrapper);
    }

    /// <summary>Visits an error node; the default visits its children.</summary>
    public virtual void VisitError(ErrorSyntax node) => DefaultVisit(node);

    /// <summary>Called for every token, missing tokens included; does nothing by default.</summary>
    public virtual void VisitToken(SyntaxToken token) { }

    /// <summary>The typed wrapper of <paramref name="node"/> in this walker's grammar, or null for an unknown kind.</summary>
    protected abstract SyntaxWrapper? Wrap(SyntaxNode node);

    /// <summary>Visits the children of <paramref name="node"/> in source order.</summary>
    protected virtual void DefaultVisit(ISyntaxWrapper node)
    {
        ArgumentNullException.ThrowIfNull(node);
        foreach (SyntaxElement child in node.Syntax.ChildNodesAndTokens())
        {
            if (child.IsToken)
                VisitToken(child.AsToken);
            else if (Wrap(child.AsNode!) is { } wrapper)
                Visit(wrapper);
        }
    }
}

/// <summary>
/// Base of the generated <c>XSyntaxRewriter</c> (section 11). Each <c>VisitX</c> returns the
/// replacement of its node: the node itself to keep it, another wrapper to replace it, or null to
/// remove it. The default rewrites the children and builds a new node only if one of them
/// changed, so unchanged subtrees are shared with the original tree: their green nodes are the
/// same objects. The result of a changed root is a new tree, detached from the original
/// <see cref="SyntaxTree"/>.
/// </summary>
public abstract class SyntaxRewriter
{
    /// <summary>Rewrites a wrapper; dispatches to the <c>VisitX</c> method of its kind.</summary>
    public abstract ISyntaxWrapper? Visit(ISyntaxWrapper? node);

    /// <summary>Rewrites the typed wrapper of <paramref name="node"/>.</summary>
    public ISyntaxWrapper? Visit(SyntaxNode? node) => node is null ? null : Wrap(node) is { } wrapper ? Visit(wrapper) : null;

    /// <summary>Rewrites an error node; the default rewrites its children.</summary>
    public virtual ISyntaxWrapper? VisitError(ErrorSyntax node) => DefaultVisit(node);

    /// <summary>Rewrites a token: return it to keep it, <see cref="SyntaxToken.WithText"/> to change it, or null to remove it.</summary>
    public virtual SyntaxToken? VisitToken(SyntaxToken token) => token;

    /// <summary>The typed wrapper of <paramref name="node"/> in this rewriter's grammar, or null for an unknown kind.</summary>
    protected abstract SyntaxWrapper? Wrap(SyntaxNode node);

    /// <summary>
    /// Rewrites the children of <paramref name="node"/>. Returns <paramref name="node"/> itself
    /// when no child changed, else a wrapper over a new node of the same kind.
    /// </summary>
    protected virtual ISyntaxWrapper? DefaultVisit(ISyntaxWrapper node)
    {
        ArgumentNullException.ThrowIfNull(node);
        SyntaxNode syntax = node.Syntax;
        ChildSyntaxList children = syntax.ChildNodesAndTokens();
        List<GreenElement>? rewritten = null;
        for (int i = 0; i < children.Count; i++)
        {
            SyntaxElement child = children[i];
            GreenElement original = child.IsToken ? child.AsToken.Green : child.AsNode!.Green;
            GreenElement? replacement;
            if (child.IsToken)
                replacement = VisitToken(child.AsToken)?.Green;
            else if (Wrap(child.AsNode!) is { } wrapper)
                replacement = Visit(wrapper)?.Syntax.Green;
            else
                replacement = original;

            if (rewritten == null && !ReferenceEquals(replacement, original))
            {
                rewritten = new List<GreenElement>(children.Count);
                for (int j = 0; j < i; j++) rewritten.Add(syntax.Green.GetChild(j));
            }
            if (rewritten != null && replacement != null)
                rewritten.Add(replacement);
        }
        if (rewritten == null)
            return node;
        SyntaxNode root = SyntaxNode.CreateRoot(new GreenNode(syntax.Kind, rewritten.ToArray()));
        return Wrap(root) ?? (ISyntaxWrapper)new DetachedNode(root);
    }

    // Holds a rebuilt node whose kind the grammar does not know (it cannot be wrapped).
    private sealed class DetachedNode : ISyntaxWrapper
    {
        public DetachedNode(SyntaxNode syntax) => Syntax = syntax;

        public SyntaxNode Syntax { get; }
    }
}
