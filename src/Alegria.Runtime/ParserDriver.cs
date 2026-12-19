using System;
using System.IO;

namespace Alegria;

/// <summary>A parser with a static entry point. Generated parsers implement it.</summary>
public interface IParser
{
    /// <summary>Lexes and parses <paramref name="source"/>. Never throws on bad input.</summary>
    static abstract SyntaxTree Parse(string source);
}

/// <summary>A parse that also returns the parser's event buffer (for <c>--events</c>).</summary>
public delegate SyntaxTree ParseWithEvents(string source, out EventBuffer events);

/// <summary>
/// A tiny command-line driver, so a grammar project can be run and debugged directly:
/// <c>static int Main(string[] args) =&gt; ParserDriver.Run&lt;CalcParser&gt;(args);</c>
/// </summary>
public static class ParserDriver
{
    /// <summary>Usage text for <see cref="Run{TParser}"/>.</summary>
    public const string Usage = """
        arguments: [<input-file> | - | --text "<source>"] [--quiet] [--events] | --ir
          Parses the input (standard input when the input is '-' or missing) and prints the tree
          and the diagnostics. Exit code: 0 without diagnostics, 1 with diagnostics, 2 on usage errors.
          --events prints the parser's event buffer instead of the tree.
          --ir prints the grammar IR (tokens, rules with FIRST/FOLLOW, node kinds) instead.
        """;

    /// <summary>Runs <typeparamref name="TParser"/> on the input named by <paramref name="args"/>.</summary>
    public static int Run<TParser>(string[] args) where TParser : IParser =>
        Run(TParser.Parse, args, Console.In, Console.Out, Console.Error);

    /// <summary>Runs <paramref name="parse"/> on the input named by <paramref name="args"/>, writing to the given streams.</summary>
    public static int Run(Func<string, SyntaxTree> parse, string[] args, TextReader stdin, TextWriter stdout, TextWriter stderr) =>
        Run(parse, args, stdin, stdout, stderr, dumpGrammar: null);

    /// <summary>
    /// Like <see cref="Run(Func{string, SyntaxTree}, string[], TextReader, TextWriter, TextWriter)"/>;
    /// <paramref name="dumpGrammar"/> prints the grammar IR for <c>--ir</c>. The runtime does not know
    /// the IR, so the caller supplies it (<c>GrammarInterpreter.Run</c> does).
    /// </summary>
    public static int Run(Func<string, SyntaxTree> parse, string[] args, TextReader stdin, TextWriter stdout, TextWriter stderr,
                          Action<TextWriter>? dumpGrammar) =>
        Run(parse, args, stdin, stdout, stderr, dumpGrammar, parseWithEvents: null);

    /// <summary>
    /// Like <see cref="Run(Func{string, SyntaxTree}, string[], TextReader, TextWriter, TextWriter, Action{TextWriter})"/>;
    /// <paramref name="parseWithEvents"/> also returns the event buffer, which <c>--events</c> prints
    /// instead of the tree.
    /// </summary>
    public static int Run(Func<string, SyntaxTree> parse, string[] args, TextReader stdin, TextWriter stdout, TextWriter stderr,
                          Action<TextWriter>? dumpGrammar, ParseWithEvents? parseWithEvents)
    {
        ArgumentNullException.ThrowIfNull(parse);
        ArgumentNullException.ThrowIfNull(args);
        string? inputPath = null, text = null;
        bool quiet = false, ir = false, events = false;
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
                case "--ir":
                    ir = true;
                    break;
                case "--events":
                    events = true;
                    break;
                default:
                    if (inputPath != null || text != null)
                        return UsageError(stderr, $"unexpected argument '{args[i]}'");
                    inputPath = args[i];
                    break;
            }
        }

        if (ir)
        {
            if (dumpGrammar == null)
            {
                return UsageError(stderr, "--ir needs a grammar: run the parser through GrammarInterpreter.Run");
            }
            dumpGrammar(stdout);
            return 0;
        }

        string source;
        if (text != null)
        {
            source = text;
        }
        else if (inputPath is null or "-")
        {
            source = stdin.ReadToEnd();
        }
        else if (File.Exists(inputPath))
        {
            source = File.ReadAllText(inputPath);
        }
        else
        {
            return UsageError(stderr, $"input file not found: {inputPath}");
        }

        SyntaxTree tree;
        if (events)
        {
            if (parseWithEvents == null)
            {
                return UsageError(stderr, "--events needs a parser that returns its event buffer");
            }
            tree = parseWithEvents(source, out EventBuffer buffer);
            if (!quiet)
            {
                GrammarInfo info = tree.Info;
                stdout.Write(buffer.Dump(info.NodeKindName, info.TokenKindName, i => tree.Tokens.TextOf(i).ToString()));
            }
        }
        else
        {
            tree = parse(source);
            if (!quiet) { tree.Dump(stdout); }
        }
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
