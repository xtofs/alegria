using BenchmarkDotNet.Attributes;
using Alegria.Interpreter;

namespace Alegria.Benchmarks;

/// <summary>M4: lexer strategies on 1 MB of MiniC (section 16).</summary>
[MemoryDiagnoser]
public class LexerBenchmarks
{
    private string _source = "";
    private GrammarInterpreter _interpreter = null!;

    [GlobalSetup]
    public void Setup()
    {
        _source = MiniCSource.Create(1 << 20);
        _interpreter = GrammarInterpreter.Create<MiniCParser>();
        Check.SameTokens(_source, MiniCLexer.Lex(_source), SwitchLexer.Lex(_source), AlternationLexer.Lex(_source), _interpreter.Lex(_source));
    }

    [Benchmark(Description = "generated (M5)")]
    public int Generated() => MiniCLexer.Lex(_source).Count;

    [Benchmark(Baseline = true, Description = "(b) first-char switch + ValueMatch")]
    public int Switch() => SwitchLexer.Lex(_source).Count;

    [Benchmark(Description = "(a) one alternation regex + group checks")]
    public int Alternation() => AlternationLexer.Lex(_source).Count;

    [Benchmark(Description = "interpreter (reference)")]
    public int Interpreter() => _interpreter.Lex(_source).Count;
}

public static class Check
{
    public static void SameTokens(string source, params TokenBuffer[] buffers)
    {
        TokenBuffer first = buffers[0];
        foreach (TokenBuffer other in buffers.Skip(1))
        {
            if (other.Count != first.Count || other.Trivia.Length != first.Trivia.Length)
                throw new InvalidOperationException($"token counts differ: {first.Count}/{first.Trivia.Length} vs {other.Count}/{other.Trivia.Length}");
            for (int i = 0; i < first.Count; i++)
                if (!first[i].Equals(other[i]))
                    throw new InvalidOperationException($"token {i} differs: {first[i]} vs {other[i]}");
        }
        if (first.Count < 100_000 || first.Diagnostics.Count != 0)
            throw new InvalidOperationException($"unexpected input: {first.Count} tokens, {first.Diagnostics.Count} diagnostics");
        Console.WriteLine($"// input: {source.Length:N0} chars, {first.Count:N0} tokens, {first.Trivia.Length:N0} trivia");
    }
}
