using System;
using System.Collections.Generic;

namespace ParserGen;

/// <summary>
/// Turns an event log into a green tree in one pass, resolving forward parents and attaching
/// trivia to tokens. Shared by generated parsers, hand-written parsers and the interpreter.
/// </summary>
public static class TreeBuilder
{
    /// <summary>
    /// Builds the green tree for <paramref name="events"/> over <paramref name="tokens"/>.
    /// Tokens the events never consumed are appended to the root in an error node, so the tree
    /// always covers the whole source.
    /// </summary>
    public static GreenNode Build(ReadOnlySpan<Event> events, TokenBuffer tokens)
    {
        // Forward parents are consumed out of order, so work on a copy we can mark.
        Event[] work = events.ToArray();
        var children = new List<GreenElement>();
        var open = new Stack<(ushort Kind, int FirstChild)>();
        var forwardKinds = new List<ushort>();
        var tokenCache = new Dictionary<(ushort, string), GreenToken>();
        int nextToken = 0;

        open.Push((GrammarInfo.ErrorNodeKind, 0)); // sentinel holding the top-level elements

        for (int i = 0; i < work.Length; i++)
        {
            Event e = work[i];
            switch (e.Kind)
            {
                case EventKind.Start:
                case EventKind.Tombstone:
                {
                    // Collect this start and its chain of forward parents, outermost last.
                    forwardKinds.Clear();
                    int index = i;
                    while (true)
                    {
                        Event current = work[index];
                        if (current.Kind == EventKind.Start)
                            forwardKinds.Add(current.SyntaxKind);
                        work[index] = new Event(EventKind.Tombstone, 0, 0);
                        if (current.Payload == 0)
                            break;
                        index += current.Payload;
                    }
                    for (int k = forwardKinds.Count - 1; k >= 0; k--)
                        open.Push((forwardKinds[k], children.Count));
                    break;
                }
                case EventKind.Finish:
                {
                    if (open.Count <= 1)
                        throw new InvalidOperationException($"Unbalanced finish event at {i}.");
                    var (kind, first) = open.Pop();
                    children.Add(MakeNode(kind, children, first));
                    break;
                }
                case EventKind.Token:
                    if (e.Payload < 0)
                    {
                        children.Add(GreenToken.CreateMissing(e.SyntaxKind));
                    }
                    else
                    {
                        if (e.Payload != nextToken)
                            throw new InvalidOperationException($"Token event at {i} consumes token {e.Payload}, expected {nextToken}.");
                        children.Add(MakeToken(tokens, e.Payload, tokenCache));
                        nextToken++;
                    }
                    break;
                case EventKind.Error:
                    break; // diagnostics are kept in the diagnostics list
            }
        }

        if (open.Count != 1)
            throw new InvalidOperationException("Event log ends with unfinished nodes.");

        // Safety net: tokens the parser never consumed still belong in the lossless tree.
        // They go into an error node at the end of the root.
        if (nextToken < tokens.Count)
        {
            var rest = new List<GreenElement>();
            for (; nextToken < tokens.Count; nextToken++)
                rest.Add(MakeToken(tokens, nextToken, tokenCache));
            var error = new GreenNode(GrammarInfo.ErrorNodeKind, rest.ToArray());
            if (children.Count == 1 && children[0] is GreenNode existing)
            {
                var merged = new GreenElement[existing.ChildCount + 1];
                existing.Children.CopyTo(merged);
                merged[^1] = error;
                children[0] = new GreenNode(existing.Kind, merged);
            }
            else
            {
                children.Add(error);
            }
        }

        if (children.Count == 1 && children[0] is GreenNode root)
            return root;
        return new GreenNode(GrammarInfo.ErrorNodeKind, children.ToArray());
    }

    private static GreenNode MakeNode(ushort kind, List<GreenElement> children, int first)
    {
        var array = new GreenElement[children.Count - first];
        children.CopyTo(first, array, 0, array.Length);
        children.RemoveRange(first, array.Length);
        return new GreenNode(kind, array);
    }

    private static GreenToken MakeToken(TokenBuffer tokens, int index, Dictionary<(ushort, string), GreenToken> cache)
    {
        Token token = tokens[index];
        string text = tokens.Source.Substring(token.Start, token.Length);
        ReadOnlySpan<Trivia> leading = tokens.LeadingTrivia(index);
        if (leading.Length == 0 && token.Flags == TokenFlags.None && token.Mode == 0)
        {
            // Trivia-free tokens are immutable values: share them (most punctuation and keywords).
            if (cache.TryGetValue((token.Kind, text), out GreenToken? shared))
                return shared;
            var created = new GreenToken(token.Kind, text);
            cache[(token.Kind, text)] = created;
            return created;
        }

        GreenTrivia[]? trivia = null;
        if (leading.Length > 0)
        {
            trivia = new GreenTrivia[leading.Length];
            for (int t = 0; t < leading.Length; t++)
                trivia[t] = new GreenTrivia(leading[t].Kind, tokens.Source.Substring(leading[t].Start, leading[t].Length));
        }
        return new GreenToken(token.Kind, text, trivia, token.Flags, token.Mode);
    }
}
