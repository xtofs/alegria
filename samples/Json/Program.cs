using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Alegria;
using Alegria.Interpreter;

namespace Demo.Json;

/// <summary>
/// The second sample: a parser whose result becomes data. Start reading at <see cref="Run"/>; the
/// command line (System.CommandLine) is in JsonCommandLine.cs. Read the Calc sample first.
/// </summary>
/// <remarks>
/// What is new compared to Calc: <c>--value</c> turns the typed tree into .NET values with
/// <see cref="JsonValueReader"/>, and <c>--interpret</c> runs the same grammar on the
/// <see cref="GrammarInterpreter"/> instead of the generated parser. Both give a
/// <see cref="ParsePipeline"/>, so the rest of the program does not care which one runs.
/// Try it: <c>dotnet run --project samples/Json -- samples/Json/inputs/valid/nested.json --value</c>.
/// </remarks>
internal static class Program
{
    private static int Main(string[] args)
    {
        return JsonCommandLine.Invoke(args, Run);
    }

    /// <summary>Runs one mode on the input. Returns 0 when there were no diagnostics, otherwise 1.</summary>
    internal static int Run(JsonOptions options)
    {
        if (options.Mode == Mode.Ir)
        {
            // The grammar as the generator saw it: tokens, rules with FIRST/FOLLOW sets, node kinds.
            JsonParser.DumpGrammar(Console.Out);
            return 0;
        }

        // The generated parser, or the interpreter reading the grammar in JsonGrammar.cs at run time.
        // Either way the result is a lazy ReadSource → Lex → Parse pipeline; nothing has run yet.
        ParsePipeline pipeline = options.Interpret
            ? GrammarInterpreter.Create<JsonParser>().Pipeline(options.Source)
            : JsonParser.Pipeline(options.Source);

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

            case Mode.Value:
                return PrintValue(pipeline);
        }
        return PrintDiagnostics(pipeline, pipeline.Diagnostics);
    }

    /// <summary>Adds a stage of our own after the tree: typed tree → .NET values.</summary>
    private static int PrintValue(ParsePipeline pipeline)
    {
        var reader = new JsonValueReader();
        ParsePipeline<object?> conversion = pipeline.Then(tree =>
        {
            // The root of every JSON tree is a Document node; As gives its typed wrapper.
            DocumentSyntax document = tree.Root.As<DocumentSyntax>()!;
            return reader.Read(document);
        });

        // Reading Result runs every stage that has not run yet: read, lex, parse, convert.
        object? value = conversion.Result;
        Console.WriteLine(JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
        foreach (string problem in reader.Problems)
        {
            Console.Error.WriteLine(problem);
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

    // private static void ReaderSpike(string path)
    // {

    //     var grammar = GrammarInterpreter.Create<JsonParser>();
    //     var source = File.ReadAllText(path);
    //     var tokens = grammar.Lex(source);
    //     var x = grammar.Parse(tokens, out var eventBuffer);
    //     foreach (var e in eventBuffer.Events)
    //     {

    //         Console.WriteLine(e);
    //     }
    // }
}
