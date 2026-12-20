using System;
using System.CommandLine;
using System.IO;
using System.Linq;
using Alegria;

namespace Demo.MiniC;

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

    /// <summary>The declarations, found by <see cref="MiniCOutline"/>, a walker over the typed tree.</summary>
    Outline,
}

/// <summary>The command line as data: what to read and what to do with it.</summary>
/// <param name="Input">The input file, or null for <paramref name="Text"/> or standard input.</param>
/// <param name="Text">Source text given with <c>--text</c>.</param>
/// <param name="Mode">What to print.</param>
internal sealed record MiniCOptions(FileInfo? Input, string? Text, Mode Mode)
{
    /// <summary>The source the options name: the text, the file, or else standard input.</summary>
    public SourceInput Source =>
        Text != null ? SourceInput.FromText(Text) :
        Input != null ? SourceInput.FromFile(Input.FullName) :
        SourceInput.FromReader(Console.In);
}

/// <summary>
/// Parses the command line into <see cref="MiniCOptions"/> with System.CommandLine and hands them to
/// the program. Nothing here is about Alegria.
/// </summary>
internal static class MiniCCommandLine
{
    public static int Invoke(string[] args, Func<MiniCOptions, int> run)
    {
        var input = new Argument<FileInfo>("input")
        {
            Description = "The MiniC program to read; standard input when it and --text are missing.",
            Arity = ArgumentArity.ZeroOrOne,
        };
        input.AcceptExistingOnly();
        var text = new Option<string?>("--text") { Description = "Source text to use instead of a file." };
        var modes = new (Option<bool> Option, Mode Mode)[]
        {
            (new Option<bool>("--tree") { Description = "Print the syntax tree (default)." }, Mode.Tree),
            (new Option<bool>("--tokens") { Description = "Print the tokens; the parser does not run." }, Mode.Tokens),
            (new Option<bool>("--events") { Description = "Print the parser's event buffer instead of the tree." }, Mode.Events),
            (new Option<bool>("--ir") { Description = "Print the grammar IR; reads no input." }, Mode.Ir),
            (new Option<bool>("--outline") { Description = "Print the structs, functions and variables." }, Mode.Outline),
        };

        var command = new RootCommand("Parses a MiniC program with the generated MiniCParser.") { input, text };
        foreach (var (option, _) in modes)
        {
            command.Options.Add(option);
        }
        command.Validators.Add(result =>
        {
            if (modes.Count(m => result.GetValue(m.Option)) > 1)
            {
                result.AddError("Choose one of --tree, --tokens, --events, --ir and --outline.");
            }
            if (result.GetValue(input) != null && result.GetValue(text) != null)
            {
                result.AddError("Give an input file or --text, not both.");
            }
        });

        command.SetAction(result =>
        {
            Mode mode = modes.FirstOrDefault(m => result.GetValue(m.Option), (null!, Mode.Tree)).Mode;
            return run(new MiniCOptions(result.GetValue(input), result.GetValue(text), mode));
        });

        // Let exceptions reach the debugger instead of printing them: the default handler catches them.
        return command.Parse(args).Invoke(new InvocationConfiguration { EnableDefaultExceptionHandler = false });
    }
}
