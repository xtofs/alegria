using System;
using System.Collections.Generic;
using Alegria;

namespace Demo.MiniC;

/// <summary>
/// The third sample: a small C-like language with left recursion, string interpolation and error
/// recovery. Start reading at <see cref="Run"/>; the command line (System.CommandLine) is in
/// MiniCCommandLine.cs. Read the Calc and Json samples first.
/// </summary>
/// <remarks>
/// What is new compared to Calc and Json: <c>--outline</c> walks the typed tree with
/// <see cref="MiniCOutline"/>, a <see cref="MiniCSyntaxWalker"/>. The inputs/broken folder holds
/// many broken programs; the tree and the outline show what the parser recovered.
/// Try it: <c>dotnet run --project samples/MiniC -- samples/MiniC/inputs/broken/mixed-statements.mc --outline</c>.
/// </remarks>
internal static class Program
{
    private static int Main(string[] args) => MiniCCommandLine.Invoke(args, Run);

    /// <summary>Runs one mode on the input. Returns 0 when there were no diagnostics, otherwise 1.</summary>
    internal static int Run(MiniCOptions options)
    {
        if (options.Mode == Mode.Ir)
        {
            // The grammar as the generator saw it: tokens, rules with FIRST/FOLLOW sets, node kinds.
            MiniCParser.DumpGrammar(Console.Out);
            return 0;
        }

        // A lazy ReadSource → Lex → Parse pipeline; nothing has run yet.
        ParsePipeline pipeline = MiniCParser.Pipeline(options.Source);

        switch (options.Mode)
        {
            case Mode.Tokens:
                // Reads the source and lexes it. The parser does not run in this mode.
                PrintTokens(pipeline.Tokens, pipeline.Info);
                return PrintDiagnostics(pipeline, pipeline.Tokens.Diagnostics);

            case Mode.Events:
                EventBuffer events = pipeline.Events;
                Console.Write(events.Dump(pipeline.Info.NodeKindName, pipeline.Info.TokenKindName,
                    i => pipeline.Tokens.TextOf(i).ToString()));
                break;

            case Mode.Tree:
                SyntaxTree tree = pipeline.Tree;
                tree.Dump(Console.Out);
                break;

            case Mode.Outline:
                // A walker needs no result, so there is no Then stage: walk the tree directly.
                var outline = new MiniCOutline(pipeline.Source, Console.Out);
                outline.Visit(pipeline.Tree.Root);
                break;
        }
        return PrintDiagnostics(pipeline, pipeline.Diagnostics);
    }

    private static void PrintTokens(TokenBuffer tokens, GrammarInfo info)
    {
        for (int i = 0; i < tokens.Count; i++)
        {
            Console.WriteLine($"{i,4}  {tokens.SpanOf(i),-10}  {info.TokenKindName(tokens.KindOf(i)),-12}  \"{tokens.TextOf(i)}\"");
        }
    }

    private static int PrintDiagnostics(ParsePipeline pipeline, IReadOnlyList<Diagnostic> diagnostics)
    {
        if (diagnostics.Count == 0)
        {
            return 0;
        }
        Console.WriteLine();
        foreach (Diagnostic d in diagnostics)
        {
            Console.WriteLine(pipeline.Format(d));
        }
        return 1;
    }
}
