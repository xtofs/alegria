using System;
using System.IO;
using System.Linq;
using Alegria.Interpreter;

namespace Demo.Json;

/// <summary>
/// Run or debug the JSON grammar on the interpreter: <c>dotnet run --project samples/Json -- inputs/valid/nested.json</c>;
/// <c>--ir</c> prints the grammar IR.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {

        // if (args.Length >= 2 && args[0] == "--reader")
        // {
        //     var path = args[1];
        //     ReaderSpike(path);
        //     return 0;
        // }

        return GrammarInterpreter.Run<JsonParser>(args);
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

