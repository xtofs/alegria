using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Alegria.Tests;

/// <summary>Sample input files copied next to the test assembly (inputs/&lt;Sample&gt;/&lt;folder&gt;/*.ext).</summary>
internal static class SampleInputs
{
    public static string Dir(string sample) => Path.Combine(AppContext.BaseDirectory, "inputs", sample);

    public static string[] Names(string sample, string folder, string extension) =>
        Directory.GetFiles(Path.Combine(Dir(sample), folder), "*." + extension)
            .Select(f => Path.GetFileNameWithoutExtension(f)!)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

    public static string Read(string sample, string folder, string name, string extension) =>
        File.ReadAllText(Path.Combine(Dir(sample), folder, name + "." + extension));

    /// <summary>All inputs of a sample, valid and broken, as (name, text).</summary>
    public static IEnumerable<(string Name, string Text)> All(string sample, string extension)
    {
        foreach (string folder in new[] { "valid", "broken" })
            foreach (string name in Names(sample, folder, extension))
                yield return (folder + "/" + name, Read(sample, folder, name, extension));
    }
}

/// <summary>Text forms of parse results for snapshots and comparisons.</summary>
internal static class Describe
{
    public static string Tree(SyntaxTree tree)
    {
        var writer = new StringWriter { NewLine = "\n" };
        tree.Dump(writer);
        writer.Write("--- diagnostics\n");
        foreach (Diagnostic d in tree.Diagnostics)
            writer.Write(d + "\n");
        return writer.ToString();
    }

    public static string Events(EventBuffer events) => events.Dump();

    public static string Tokens(TokenBuffer tokens)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < tokens.Count; i++)
        {
            sb.Append(tokens[i]).Append(" trivia:");
            foreach (Trivia t in tokens.LeadingTrivia(i))
                sb.Append(' ').Append(t);
            sb.Append('\n');
        }
        foreach (Diagnostic d in tokens.Diagnostics)
            sb.Append(d).Append('\n');
        return sb.ToString();
    }
}

/// <summary>Random edits of token sequences: delete, insert, swap (section 16, invariants).</summary>
internal static class Mutations
{
    public static IEnumerable<string> Of(string source, TokenBuffer tokens, string[] vocabulary, int count, Random random)
    {
        for (int n = 0; n < count; n++)
        {
            var pieces = new List<string>();
            for (int i = 0; i < tokens.Count - 1; i++)
                pieces.Add(tokens.TextOf(i).ToString());
            int edits = random.Next(1, 4);
            for (int e = 0; e < edits; e++)
            {
                int at = pieces.Count == 0 ? 0 : random.Next(pieces.Count);
                switch (random.Next(3))
                {
                    case 0 when pieces.Count > 0:
                        pieces.RemoveAt(at);
                        break;
                    case 1:
                        pieces.Insert(at, vocabulary[random.Next(vocabulary.Length)]);
                        break;
                    default:
                        if (pieces.Count > 1)
                        {
                            int other = random.Next(pieces.Count);
                            (pieces[at], pieces[other]) = (pieces[other], pieces[at]);
                        }
                        break;
                }
            }
            yield return string.Join(random.Next(2) == 0 ? " " : "\n", pieces);
        }
    }

    public static string RandomText(Random random, string alphabet, int maxLength)
    {
        var sb = new StringBuilder();
        int length = random.Next(0, maxLength);
        for (int j = 0; j < length; j++)
            sb.Append(alphabet[random.Next(alphabet.Length)]);
        return sb.ToString();
    }
}
