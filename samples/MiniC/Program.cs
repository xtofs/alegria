using System;
using Alegria;

namespace Demo.MiniC;

/// <summary>
/// Run or debug the MiniC grammar: <c>dotnet run --project samples/MiniC -- inputs/broken/missing-semicolon.mc</c>.
/// <c>--events</c> prints the event buffer instead of the tree; <c>--ir</c> prints the grammar IR.
/// </summary>
internal static class Program
{
    private static int Main(string[] args) =>
        ParserDriver.Run(MiniCParser.Parse, args, Console.In, Console.Out, Console.Error,
            MiniCParser.DumpGrammar,
            (string source, out EventBuffer events) => MiniCParser.Parse(MiniCLexer.Lex(source), out events));
}
