using System;
using System.CommandLine;
using System.IO;
using System.Linq;
using Alegria;

namespace Demo.Json;

/// <summary>What <see cref="Program.Run"/> prints.</summary>
internal enum Mode
{
    /// <summary>The syntax tree (the default).</summary>
    Tree,

    /// <summary>The token buffer.</summary>
    Tokens,

    /// <summary>The parser's event buffer.</summary>
    Events,

    /// <summary>The grammar IR.</summary>
    Ir,

    /// <summary>The document converted to .NET values and written back as JSON.</summary>
    Value,
}

/// <summary>The command line as data: what to read, what to do with it, and which parser to use.</summary>
/// <param name="Input">The input file, or null for <paramref name="Text"/> or standard input.</param>
/// <param name="Text">Source text given with <c>--text</c>.</param>
/// <param name="Mode">What to print.</param>
/// <param name="Interpret">Run the grammar on the interpreter instead of the generated parser.</param>
internal sealed record JsonOptions(FileInfo? Input, string? Text, Mode Mode, bool Interpret)
{
    /// <summary>The source the options name: the text, the file, or else standard input.</summary>
    public SourceInput Source =>
        Text != null ? SourceInput.FromText(Text) :
        Input != null ? SourceInput.FromFile(Input.FullName) :
        SourceInput.FromReader(Console.In);
}

/// <summary>
/// Parses the command line into <see cref="JsonOptions"/> with System.CommandLine and hands them to
/// the program. Nothing here is about Alegria.
/// </summary>
internal static class JsonCommandLine
{
    public static int Invoke(string[] args, Func<JsonOptions, int> run)
    {
        var input = new Argument<FileInfo>("input")
        {
            Description = "The JSON document to read; standard input when it and --text are missing.",
            Arity = ArgumentArity.ZeroOrOne,
        };
        input.AcceptExistingOnly();
        var text = new Option<string?>("--text") { Description = "Source text to use instead of a file." };
        var interpret = new Option<bool>("--interpret") { Description = "Run the grammar on the interpreter instead of the generated parser." };
        var modes = new (Option<bool> Option, Mode Mode)[]
        {
            (new Option<bool>("--tree") { Description = "Print the syntax tree (default)." }, Mode.Tree),
            (new Option<bool>("--tokens") { Description = "Print the tokens; the parser does not run." }, Mode.Tokens),
            (new Option<bool>("--events") { Description = "Print the parser's event buffer instead of the tree." }, Mode.Events),
            (new Option<bool>("--ir") { Description = "Print the grammar IR; reads no input." }, Mode.Ir),
            (new Option<bool>("--value") { Description = "Convert the document to .NET values and write it back as JSON." }, Mode.Value),
        };

        var command = new RootCommand("Parses a JSON document with the generated JsonParser.") { input, text, interpret };
        foreach (var (option, _) in modes)
        {
            command.Options.Add(option);
        }
        command.Validators.Add(result =>
        {
            if (modes.Count(m => result.GetValue(m.Option)) > 1)
            {
                result.AddError("Choose one of --tree, --tokens, --events, --ir and --value.");
            }
            if (result.GetValue(input) != null && result.GetValue(text) != null)
            {
                result.AddError("Give an input file or --text, not both.");
            }
        });

        command.SetAction(result =>
        {
            Mode mode = modes.FirstOrDefault(m => result.GetValue(m.Option), (null!, Mode.Tree)).Mode;
            return run(new JsonOptions(result.GetValue(input), result.GetValue(text), mode, result.GetValue(interpret)));
        });

        // Let exceptions reach the debugger instead of printing them: the default handler catches them.
        return command.Parse(args).Invoke(new InvocationConfiguration { EnableDefaultExceptionHandler = false });
    }
}
