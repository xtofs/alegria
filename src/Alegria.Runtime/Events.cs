using System;
using System.Collections.Generic;
using System.IO;

namespace Alegria;

/// <summary>Kinds of parser events.</summary>
public enum EventKind : byte
{
    /// <summary>Opens a node. <see cref="Event.SyntaxKind"/> is the node kind; <see cref="Event.Payload"/> is the forward-parent offset (0 for none).</summary>
    Start,

    /// <summary>A token. <see cref="Event.SyntaxKind"/> is the token kind; <see cref="Event.Payload"/> is the token index, or -1 for a missing token.</summary>
    Token,

    /// <summary>Closes the innermost open node.</summary>
    Finish,

    /// <summary>A diagnostic. <see cref="Event.Payload"/> is the index into the parser's diagnostics.</summary>
    Error,

    /// <summary>An uncompleted or abandoned node start. Ignored by the tree builder, except for its forward-parent offset.</summary>
    Tombstone,
}

/// <summary>One entry of the linear event log a parser produces.</summary>
/// <param name="Kind">The event kind.</param>
/// <param name="SyntaxKind">Node kind for <see cref="EventKind.Start"/>, token kind for <see cref="EventKind.Token"/>.</param>
/// <param name="Payload">Meaning depends on <paramref name="Kind"/>; see <see cref="EventKind"/>.</param>
public readonly record struct Event(EventKind Kind, ushort SyntaxKind, int Payload);

/// <summary>A node start that has not been completed yet.</summary>
/// <param name="Index">Index of the start event in the event buffer.</param>
public readonly record struct Marker(int Index);

/// <summary>A completed node, which <see cref="EventBuffer.Precede"/> can wrap in a new parent.</summary>
/// <param name="Index">Index of the node's start event.</param>
/// <param name="Kind">The node kind.</param>
public readonly record struct CompletedMarker(int Index, ushort Kind);

/// <summary>
/// The parser's output: a flat log of start, token, finish and error events, turned into a tree
/// afterwards. This is the rowan/rust-analyzer model, including forward parents
/// (<see cref="Precede"/>) so a Pratt loop can wrap an already parsed left operand.
/// </summary>
public sealed class EventBuffer : IWritable
{
    private Event[] _events = new Event[64];
    private int _count;

    // Indices of start events whose forward parent was set by Precede, in the order it happened.
    // Rewind uses it to clear forward parents that point at rewound events.
    private readonly List<int> _preceded = new();

    /// <summary>Number of events.</summary>
    public int Count => _count;

    /// <summary>The events.</summary>
    public ReadOnlySpan<Event> Events => new(_events, 0, _count);

    /// <summary>Gets the event at <paramref name="index"/>.</summary>
    public Event this[int index] => _events[index];

    /// <summary>Opens a node whose kind is decided later: pushes a tombstone and returns its marker.</summary>
    public Marker Start()
    {
        int index = _count;
        Push(new Event(EventKind.Tombstone, 0, 0));
        return new Marker(index);
    }

    /// <summary>Completes <paramref name="marker"/> as a node of <paramref name="kind"/> and appends a finish event.</summary>
    public CompletedMarker Complete(Marker marker, ushort kind)
    {
        ref Event start = ref _events[marker.Index];
        if (marker.Index >= _count || start.Kind != EventKind.Tombstone)
            throw new InvalidOperationException($"Marker {marker.Index} is not an open node start.");
        start = new Event(EventKind.Start, kind, start.Payload);
        Push(new Event(EventKind.Finish, 0, 0));
        return new CompletedMarker(marker.Index, kind);
    }

    /// <summary>
    /// Opens a new node that will become the parent of the already completed node
    /// <paramref name="completed"/>, without moving any events.
    /// </summary>
    public Marker Precede(CompletedMarker completed)
    {
        Marker parent = Start();
        ref Event child = ref _events[completed.Index];
        if (child.Payload != 0)
            throw new InvalidOperationException($"Node at {completed.Index} already has a forward parent.");
        child = child with { Payload = parent.Index - completed.Index };
        _preceded.Add(completed.Index);
        return parent;
    }

    /// <summary>Abandons <paramref name="marker"/>: its tombstone stays, and its children attach to the enclosing node.</summary>
    public void Abandon(Marker marker)
    {
        if (marker.Index >= _count || _events[marker.Index].Kind != EventKind.Tombstone)
            throw new InvalidOperationException($"Marker {marker.Index} is not an open node start.");
        if (marker.Index == _count - 1 && _events[marker.Index].Payload == 0)
            _count--; // nothing was added after it: drop it entirely
    }

    /// <summary>Appends a token event for the token at <paramref name="tokenIndex"/>.</summary>
    public void Token(ushort kind, int tokenIndex) => Push(new Event(EventKind.Token, kind, tokenIndex));

    /// <summary>Appends a zero-width missing token of <paramref name="kind"/>.</summary>
    public void Missing(ushort kind) => Push(new Event(EventKind.Token, kind, -1));

    /// <summary>Appends an error event pointing at the parser's diagnostic <paramref name="diagnosticIndex"/>.</summary>
    public void Error(int diagnosticIndex) => Push(new Event(EventKind.Error, 0, diagnosticIndex));

    /// <summary>The current position, for speculation.</summary>
    public int Checkpoint => _count;

    /// <summary>Drops every event added after <paramref name="checkpoint"/>, including forward parents pointing at them.</summary>
    public void Rewind(int checkpoint)
    {
        if (checkpoint < 0 || checkpoint > _count)
            throw new ArgumentOutOfRangeException(nameof(checkpoint));
        // Forward parents are added in increasing order of their target index, so the stale ones are at the end.
        for (int i = _preceded.Count - 1; i >= 0; i--)
        {
            int child = _preceded[i];
            ref Event e = ref _events[child];
            if (child + e.Payload < checkpoint)
                break;
            e = e with { Payload = 0 };
            _preceded.RemoveAt(i);
        }
        _count = checkpoint;
    }

    /// <summary>
    /// Writes the event log, one event per line, with kinds as numbers. Meant for debugging and
    /// tests; <see cref="WithNames"/> writes kind names and token text.
    /// </summary>
    public void WriteTo(TextWriter writer) => WriteTo(writer, null, null);

    /// <summary>
    /// The event log as text with the kind names of <paramref name="info"/>, and the text of each
    /// token when <paramref name="tokens"/> is given.
    /// </summary>
    public EventListing WithNames(GrammarInfo info, TokenBuffer? tokens = null) =>
        new(this, info ?? throw new ArgumentNullException(nameof(info)), tokens);

    internal void WriteTo(TextWriter writer, GrammarInfo? info, TokenBuffer? tokens)
    {
        if (writer == null)
        {
            throw new ArgumentNullException(nameof(writer));
        }
        for (int i = 0; i < _count; i++)
        {
            Event e = _events[i];
            writer.Write(i);
            writer.Write(": ");
            switch (e.Kind)
            {
                case EventKind.Start:
                    writer.Write("Start ");
                    WriteKind(writer, info?.NodeKindName(e.SyntaxKind), e.SyntaxKind);
                    WriteForwardParent(writer, i, e.Payload);
                    break;
                case EventKind.Tombstone:
                    writer.Write("Tombstone");
                    WriteForwardParent(writer, i, e.Payload);
                    break;
                case EventKind.Token:
                    writer.Write("Token ");
                    WriteKind(writer, info?.TokenKindName(e.SyntaxKind), e.SyntaxKind);
                    if (e.Payload < 0)
                    {
                        writer.Write(" missing");
                    }
                    else
                    {
                        writer.Write(" #");
                        writer.Write(e.Payload);
                        if (tokens != null)
                        {
                            writer.Write(" \"");
                            writer.Write(tokens.TextOf(e.Payload));
                            writer.Write('"');
                        }
                    }
                    break;
                case EventKind.Finish:
                    writer.Write("Finish");
                    break;
                case EventKind.Error:
                    writer.Write("Error diagnostic #");
                    writer.Write(e.Payload);
                    break;
            }
            writer.Write('\n');
        }
    }

    private static void WriteKind(TextWriter writer, string? name, ushort kind)
    {
        if (name != null)
        {
            writer.Write(name);
        }
        else
        {
            writer.Write((int)kind);
        }
    }

    private static void WriteForwardParent(TextWriter writer, int index, int payload)
    {
        if (payload != 0)
        {
            writer.Write(" forward-parent=");
            writer.Write(index + payload);
        }
    }

    private void Push(in Event e)
    {
        if (_count == _events.Length)
            Array.Resize(ref _events, _events.Length * 2);
        _events[_count++] = e;
    }
}

/// <summary>
/// The text form of an <see cref="EventBuffer"/> with kind names and token text; made by
/// <see cref="EventBuffer.WithNames"/>.
/// </summary>
public readonly struct EventListing : IWritable
{
    private readonly EventBuffer _events;
    private readonly GrammarInfo _info;
    private readonly TokenBuffer? _tokens;

    internal EventListing(EventBuffer events, GrammarInfo info, TokenBuffer? tokens)
    {
        _events = events;
        _info = info;
        _tokens = tokens;
    }

    /// <summary>Writes the event log, one event per line.</summary>
    public void WriteTo(TextWriter writer) => _events.WriteTo(writer, _info, _tokens);
}
