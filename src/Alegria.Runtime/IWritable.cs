using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace Alegria;

/// <summary>
/// Something with a text form for people: a syntax tree, an event log, a grammar listing. The text
/// is written to a <see cref="TextWriter"/>, so it can go straight to the console or a file without
/// building a string first; <see cref="WritableExtensions.ToDisplayString{T}(T)"/> makes a string
/// when one is needed.
/// </summary>
/// <remarks>
/// An implementation that contains other writables composes them inside <see cref="WriteTo"/>
/// (nesting, indentation). There are no depth or indent parameters. <see cref="object.ToString"/>
/// is deliberately not tied to this text form.
/// </remarks>
public interface IWritable
{
    /// <summary>Writes the text form to <paramref name="writer"/>.</summary>
    void WriteTo(TextWriter writer);
}

/// <summary>Helpers for <see cref="IWritable"/>.</summary>
public static class WritableExtensions
{
    // Builders bigger than this are not kept, so one large dump does not pin its memory.
    private const int MaxCachedCapacity = 64 * 1024;

    [ThreadStatic]
    private static StringBuilder? t_cachedBuilder;

    /// <summary>
    /// Returns the text form of <paramref name="value"/>. The text is stable across machines:
    /// numbers are formatted with <see cref="CultureInfo.InvariantCulture"/> and lines end in
    /// <c>"\n"</c>, so it can be compared with snapshots.
    /// </summary>
    /// <remarks>Generic, so a struct is not boxed.</remarks>
    public static string ToDisplayString<T>(this T value) where T : IWritable
    {
        if (value is null)
        {
            throw new ArgumentNullException(nameof(value));
        }
        // Take the cached builder, so a nested ToDisplayString inside WriteTo gets its own.
        StringBuilder builder = t_cachedBuilder ?? new StringBuilder(256);
        t_cachedBuilder = null;
        builder.Clear();
        var writer = new StringWriter(builder, CultureInfo.InvariantCulture) { NewLine = "\n" };
        value.WriteTo(writer);
        string text = builder.ToString();
        if (builder.Capacity <= MaxCachedCapacity)
        {
            builder.Clear();
            t_cachedBuilder = builder;
        }
        return text;
    }
}

/// <summary>
/// A <see cref="TextWriter"/> that writes a stack of prefixes at the start of every line before
/// passing the text on. Used inside <see cref="IWritable.WriteTo"/> to indent nested output.
/// </summary>
internal sealed class IndentingWriter : TextWriter
{
    private readonly TextWriter _inner;
    private string[] _prefixes = new string[8];
    private int _depth;
    private bool _atLineStart;

    /// <summary>Wraps <paramref name="inner"/>; the first write is taken to start a line.</summary>
    public IndentingWriter(TextWriter inner, bool atLineStart = true)
        : base(inner.FormatProvider)
    {
        _inner = inner;
        _atLineStart = atLineStart;
        CoreNewLine = inner.NewLine.ToCharArray();
    }

    public override Encoding Encoding => _inner.Encoding;

    /// <summary>Adds <paramref name="prefix"/> to the lines written from now on.</summary>
    public void Push(string prefix)
    {
        if (_depth == _prefixes.Length)
        {
            Array.Resize(ref _prefixes, _depth * 2);
        }
        _prefixes[_depth++] = prefix;
    }

    /// <summary>Removes the prefix added last.</summary>
    public void Pop()
    {
        if (_depth == 0)
        {
            throw new InvalidOperationException("No prefix to remove.");
        }
        _prefixes[--_depth] = null!;
    }

    public override void Write(char value)
    {
        WritePrefixIfAtLineStart();
        _inner.Write(value);
        _atLineStart = value == '\n';
    }

    public override void Write(string? value) => Write(value.AsSpan());

    public override void Write(char[] buffer, int index, int count) => Write(buffer.AsSpan(index, count));

    public override void Write(ReadOnlySpan<char> buffer)
    {
        while (!buffer.IsEmpty)
        {
            WritePrefixIfAtLineStart();
            int newline = buffer.IndexOf('\n');
            if (newline < 0)
            {
                _inner.Write(buffer);
                return;
            }
            _inner.Write(buffer[..(newline + 1)]);
            _atLineStart = true;
            buffer = buffer[(newline + 1)..];
        }
    }

    public override void Flush() => _inner.Flush();

    private void WritePrefixIfAtLineStart()
    {
        if (!_atLineStart)
        {
            return;
        }
        _atLineStart = false;
        for (int i = 0; i < _depth; i++)
        {
            _inner.Write(_prefixes[i]);
        }
    }
}
