using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using Alegria;

namespace Demo.Json;

/// <summary>
/// Turns the typed tree of a JSON document into plain .NET values: objects become
/// <see cref="Dictionary{TKey, TValue}"/>, arrays <see cref="List{T}"/>, then <see cref="string"/>,
/// <see cref="double"/>, <see cref="bool"/> and null.
/// </summary>
/// <remarks>
/// It reads the generated wrapper classes' properties (<c>Members</c>, <c>Key</c>, <c>Value</c>,
/// <c>Items</c>) instead of walking children by position. A value can be a token (a string, a
/// number, ...) or a node (an object, an array), so <c>Value</c> and <c>Items</c> hold
/// <see cref="SyntaxElement"/>s. A broken document still converts: what is missing becomes null
/// and is listed in <see cref="Problems"/>.
/// </remarks>
public sealed class JsonValueReader
{
    /// <summary>Places where the tree had no usable value, with their spans.</summary>
    public List<string> Problems { get; } = new();

    /// <summary>Converts the document's value.</summary>
    public object? Read(DocumentSyntax document) => Read(document.Value, document.Span);

    private object? Read(SyntaxElement? element, TextSpan near)
    {
        if (element is not SyntaxElement value)
        {
            Problems.Add($"{near}: missing value");
            return null;
        }
        if (value.IsToken)
        {
            return Read(value.AsToken);
        }
        // Wrap gives the typed class for the node's kind; an error node has no class of its own.
        return JsonParser.Wrap(value.AsNode) switch
        {
            ObjectSyntax obj => Read(obj),
            ArraySyntax array => Read(array),
            var other => Unusable(other?.Span ?? near, "not a value"),
        };
    }

    private Dictionary<string, object?> Read(ObjectSyntax obj)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (MemberSyntax member in obj.Members)
        {
            if (member.Key.IsMissing)
            {
                Problems.Add($"{member.Span}: member without a key");
                continue;
            }
            string key = Unquote(member.Key.Text);
            result[key] = Read(member.Value, member.Span);
        }
        return result;
    }

    private List<object?> Read(ArraySyntax array)
    {
        var result = new List<object?>();
        foreach (SyntaxElement item in array.Items)
        {
            result.Add(Read(item, array.Span));
        }
        return result;
    }

    private object? Read(SyntaxToken token)
    {
        if (token.IsMissing)
        {
            return Unusable(token.Span, "missing value");
        }
        return (JsonToken)token.Kind switch
        {
            JsonToken.String => Unquote(token.Text),
            JsonToken.Number => double.Parse(token.Text, CultureInfo.InvariantCulture),
            JsonToken.True => true,
            JsonToken.False => false,
            JsonToken.Null => null,
            _ => Unusable(token.Span, $"unexpected '{token.Text}'"),
        };
    }

    private object? Unusable(TextSpan span, string problem)
    {
        Problems.Add($"{span}: {problem}");
        return null;
    }

    // The lexer has checked the escapes, so the standard decoder accepts the token's text.
    private static string Unquote(string quoted) => JsonSerializer.Deserialize<string>(quoted)!;
}
