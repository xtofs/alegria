using System;
using Alegria;

namespace Demo.Calc;

/// <summary>
/// Run or debug the Calc grammar directly: <c>dotnet run --project samples/Calc -- inputs/valid/basic.calc</c>.
/// Parsing uses the generated parser (M6); <c>--events</c> prints its event buffer instead of the
/// tree; <c>--ir</c> prints the IR of the DSL grammar in CalcParser.cs, as the generator saw it.
/// </summary>
internal static class Program
{
    private static int Main(string[] args) =>
        ParserDriver.Run(CalcParser.Parse, args, Console.In, Console.Out, Console.Error,
            CalcParser.DumpGrammar,
            (string source, out EventBuffer events) => CalcParser.Parse(CalcLexer.Lex(source), out events));
}
