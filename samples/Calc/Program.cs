using ParserGen;

namespace Demo.Calc;

/// <summary>Run or debug the Calc grammar directly: <c>dotnet run --project samples/Calc -- inputs/valid/basic.calc</c>.</summary>
internal static class Program
{
    private static int Main(string[] args) => ParserDriver.Run<HandWrittenCalcParser>(args);
}
