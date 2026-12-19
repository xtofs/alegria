using System.Runtime.InteropServices;
using BenchmarkDotNet.Attributes;

namespace Alegria.Benchmarks;

/// <summary>
/// M4 follow-up promised in M1: the SoA token buffer (dense ushort kinds) against the old
/// array-of-structs layout (20-byte token), for the parser's hot loop (reading kinds) and for
/// building the buffer.
/// </summary>
[MemoryDiagnoser]
public class TokenLayoutBenchmarks
{
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct AosToken // the M1 layout: kind, mode, flags, start, length, trivia start, trivia count
    {
        public ushort Kind; public byte Mode; public byte Flags;
        public int Start; public int Length; public int TriviaStart; public int TriviaCount;
    }

    private TokenBuffer _soa = null!;
    private AosToken[] _aos = [];
    private ushort _target;

    [GlobalSetup]
    public void Setup()
    {
        string source = MiniCSource.Create(1 << 20);
        _soa = SwitchLexer.Lex(source);
        _aos = new AosToken[_soa.Count];
        for (int i = 0; i < _soa.Count; i++)
            _aos[i] = new AosToken { Kind = _soa.KindOf(i), Start = _soa.StartOf(i), Length = _soa.LengthOf(i) };
        _target = (ushort)MiniCToken.Semi;
    }

    // The parser's Current/At checks: a scan over kinds.
    [Benchmark(Baseline = true, Description = "scan kinds: SoA ushort[]")]
    public int ScanSoa()
    {
        int n = 0;
        foreach (ushort k in _soa.Kinds) if (k == _target) n++;
        return n;
    }

    // Dense kinds can use the vectorized span helpers; an AoS array cannot.
    [Benchmark(Description = "scan kinds: SoA, vectorized Count")]
    public int ScanSoaVectorized() => _soa.Kinds.Count(_target);

    [Benchmark(Description = "scan kinds: AoS 20-byte tokens")]
    public int ScanAos()
    {
        int n = 0;
        foreach (ref readonly AosToken t in _aos.AsSpan()) if (t.Kind == _target) n++;
        return n;
    }

    // What the tree builder does: kind plus span of every token.
    [Benchmark(Description = "kind + span: SoA")]
    public long SpansSoa()
    {
        long sum = 0;
        ReadOnlySpan<ushort> kinds = _soa.Kinds;
        for (int i = 0; i < kinds.Length; i++) sum += kinds[i] + _soa.StartOf(i) + _soa.LengthOf(i);
        return sum;
    }

    [Benchmark(Description = "kind + span: AoS")]
    public long SpansAos()
    {
        long sum = 0;
        foreach (ref readonly AosToken t in _aos.AsSpan()) sum += t.Kind + t.Start + t.Length;
        return sum;
    }
}
