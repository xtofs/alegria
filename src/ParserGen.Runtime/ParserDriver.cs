using System;
using System.IO;

namespace ParserGen;

/// <summary>A parser with a static entry point. Generated parsers implement it.</summary>
public interface IParser
{
    /// <summary>Lexes and parses <paramref name="source"/>. Never throws on bad input.</summary>
    static abstract SyntaxTree Parse(string source);
}

/// <summary>
/// A tiny command-line driver, so a grammar project can be run and debugged directly:
/// <c>static int Main(string[] args) =&gt; ParserDriver.Run&lt;CalcParser&gt;(args);</c>
/// </summary>
public static class ParserDriver
{
    /// <summary>Usage text for <see cref="Run{TParser}"/>.</summary>
    public const string Usage = """
        arguments: [<input-file> | - | --text "<source>"] [--quiet]
          Parses the input (standard input when the input is '-' or missing) and prints the tree
          and the diagnostics. Exit code: 0 without diagnostics, 1 with diagnostics, 2 on usage errors.
        """;

    /// <summary>Runs <typeparamref name="TParser"/> on the input named by <paramref name="args"/>.</summary>
    public static int Run<TParser>(string[] args) where TParser : IParser =>
        Run(TParser.Parse, args, Console.In, Console.Out, Console.Error);

    /// <summary>Runs <paramref name="parse"/> on the input named by <paramref name="args"/>, writing to the given streams.</summary>
    public static int Run(Func<string, SyntaxTree> parse, string[] args, TextReader stdin, TextWriter stdout, TextWriter stderr)
    {
        ArgumentNullException.ThrowIfNull(parse);
        ArgumentNullException.ThrowIfNull(args);
        string? inputPath = null, text = null;
        bool quiet = false;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "-h" or "--help":
                    stdout.WriteLine(Usage);
                    return 0;
                case "--text" when i + 1 < args.Length:
                    text = args[++i];
                    break;
                case "--quiet":
                    quiet = true;
                    break;
                default:
                    if (inputPath != null || text != null)
                        return UsageError(stderr, $"unexpected argument '{args[i]}'");
                    inputPath = args[i];
                    break;
            }
        }

        string source;
        if (text != null)
            source = text;
        else if (inputPath is null or "-")
            source = stdin.ReadToEnd();
        else if (File.Exists(inputPath))
            source = File.ReadAllText(inputPath);
        else
            return UsageError(stderr, $"input file not found: {inputPath}");

        SyntaxTree tree = parse(source);
        if (!quiet) { tree.Dump(stdout); }
        string name = text != null ? "<text>" : inputPath is null or "-" ? "<stdin>" : inputPath;

        if (tree.Diagnostics.Count > 0)
        {
            stdout.WriteLine();
        }
        foreach (Diagnostic d in tree.Diagnostics)
        {
            var (line, column) = LineColumn(source, d.Span.Start);
            stdout.WriteLine($"{name}({line},{column}): {d.Severity.ToString().ToLowerInvariant()} {d.Id}: {d.Message}");
        }
        if (quiet && tree.Diagnostics.Count == 0)
        {
            stdout.WriteLine("ok");
        }
        return tree.Diagnostics.Count == 0 ? 0 : 1;
    }

    private static (int Line, int Column) LineColumn(string source, int offset)
    {
        offset = Math.Clamp(offset, 0, source.Length);
        int line = 1;
        int lineStart = 0;
        int newline = source.IndexOf('\n');
        while (newline >= 0 && newline < offset)
        {
            line++;
            lineStart = newline + 1;
            newline = source.IndexOf('\n', lineStart);
        }

        return (line, offset - lineStart + 1);
    }

    private static int UsageError(TextWriter stderr, string message)
    {
        stderr.WriteLine("error: " + message);
        stderr.WriteLine(Usage);
        return 2;
    }
}
