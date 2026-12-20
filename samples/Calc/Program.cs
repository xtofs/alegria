using System;
using System.Collections.Generic;
using Alegria;

namespace Demo.Calc;

/// <summary>
/// How to use a generated parser. Start reading at <see cref="Run"/>: everything Alegria does for
/// this sample happens there, one call per mode. The command line (System.CommandLine) is in
/// CalcCommandLine.cs; it only turns <c>args</c> into a <see cref="CalcOptions"/>.
/// </summary>
/// <remarks>
/// The grammar is CalcParser.cs. The build generates <c>CalcLexer.Lex</c>, <c>CalcParser.Parse</c>,
/// <c>CalcParser.Pipeline</c>, <c>CalcParser.DumpGrammar</c> and the typed tree with its visitor
/// (see obj/Generated). Try it: <c>dotnet run --project samples/Calc -- samples/Calc/inputs/valid/basic.calc --eval</c>,
/// or pick a launch profile and press F5.
/// </remarks>
internal static class Program
{
    private static int Main(string[] args) => CalcCommandLine.Invoke(args, Run);

    /// <summary>Runs one mode on the input. Returns 0 when there were no diagnostics, otherwise 1.</summary>
    internal static int Run(CalcOptions options)
    {
        if (options.Mode == Mode.Ir)
        {
            // The grammar as the generator saw it: tokens, rules with FIRST/FOLLOW sets, node kinds.
            CalcParser.DumpGrammar(Console.Out);
            return 0;
        }

        // A pipeline holds the stages ReadSource → Lex → Parse of one input. Nothing runs yet: a
        // stage runs when you first read it, runs the stages before it, and keeps its result.
        ParsePipeline pipeline = CalcParser.Pipeline(options.Source);

        switch (options.Mode)
        {
            case Mode.Tokens:
                // Reads the source and lexes it. The parser does not run in this mode.
                PrintTokens(pipeline.Tokens, pipeline.Info);
                return PrintDiagnostics(pipeline, pipeline.Tokens.Diagnostics);

            case Mode.Events:
                // The parser's raw output: start/token/finish events, before they become a tree.
                EventBuffer events = pipeline.Events;
                Console.Write(events.Dump(pipeline.Info.NodeKindName, pipeline.Info.TokenKindName,
                    i => pipeline.Tokens.TextOf(i).ToString()));
                break;

            case Mode.Tree:
                // The lossless syntax tree: every token and every bit of trivia, plus error nodes.
                SyntaxTree tree = pipeline.Tree;
                tree.Dump(Console.Out);
                break;

            case Mode.Eval:
                return Evaluate(pipeline);
        }
        return PrintDiagnostics(pipeline, pipeline.Diagnostics);
    }

    /// <summary>Adds a stage of our own after the tree: the evaluator, a visitor over the typed tree.</summary>
    private static int Evaluate(ParsePipeline pipeline)
    {
        ParsePipeline<CalcEvaluator> evaluation = pipeline.Then(tree =>
        {
            var evaluator = new CalcEvaluator(Console.Out);
            evaluator.Visit(tree.Root);
            return evaluator;
        });

        // Reading Result runs every stage that has not run yet: read, lex, parse, evaluate.
        CalcEvaluator result = evaluation.Result;
        foreach (string error in result.Errors)
        {
            Console.Error.WriteLine(error);
        }
        int exit = PrintDiagnostics(pipeline, pipeline.Diagnostics);
        return result.Errors.Count == 0 ? exit : 1;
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
            // name(line,column): severity id: message
            Console.WriteLine(pipeline.Format(d));
        }
        return 1;
    }
}
