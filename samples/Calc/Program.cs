using System;
using System.IO;
using System.Linq;
using Alegria;

namespace Demo.Calc;

/// <summary>
/// Run or debug the Calc grammar directly: <c>dotnet run --project samples/Calc -- inputs/valid/basic.calc</c>.
/// Parsing uses the generated parser (M6); <c>--events</c> prints its event buffer instead of the
/// tree; <c>--ir</c> prints the IR of the DSL grammar in CalcParser.cs, as the generator saw it;
/// <c>--eval</c> runs the program with <see cref="CalcEvaluator"/>, a visitor over the typed tree (M8).
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Contains("--eval"))
            return Evaluate(args.Where(a => a != "--eval").ToArray());
        return ParserDriver.Run(CalcParser.Parse, args, Console.In, Console.Out, Console.Error,
            CalcParser.DumpGrammar,
            (string source, out EventBuffer events) => CalcParser.Parse(CalcLexer.Lex(source), out events));
    }

    // --eval [<input-file> | - | --text "<source>"]
    private static int Evaluate(string[] args)
    {
        string source = args switch
        {
            ["--text", string text] => text,
            [] or ["-"] => Console.In.ReadToEnd(),
            [string path] => File.ReadAllText(path),
            _ => throw new ArgumentException("usage: --eval [<input-file> | - | --text \"<source>\"]"),
        };
        SyntaxTree tree = CalcParser.Parse(source);
        foreach (Diagnostic d in tree.Diagnostics)
            Console.Error.WriteLine(d);
        var evaluator = new CalcEvaluator(Console.Out);
        evaluator.Visit(tree.Root);
        foreach (string error in evaluator.Errors)
            Console.Error.WriteLine(error);
        return tree.Diagnostics.Count == 0 && evaluator.Errors.Count == 0 ? 0 : 1;
    }
}
