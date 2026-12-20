using System;
using System.IO;

namespace Alegria;

/// <summary>
/// The grammar as the analysis saw it, in the <c>.grammar</c> syntax: tokens, rules, node kinds,
/// with FIRST/FOLLOW sets in comments. This is what <c>--ir</c> prints. A generated parser has one
/// in its static <c>GrammarListing</c> property.
/// </summary>
public sealed class GrammarListing : IWritable
{
    private readonly string _text;

    /// <summary>Wraps a listing printed by the grammar analysis. Called by generated code.</summary>
    public GrammarListing(string text) => _text = text ?? throw new ArgumentNullException(nameof(text));

    /// <summary>Writes the listing to <paramref name="writer"/>.</summary>
    public void WriteTo(TextWriter writer)
    {
        if (writer == null)
        {
            throw new ArgumentNullException(nameof(writer));
        }
        writer.Write(_text);
    }
}
