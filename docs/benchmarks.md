# Benchmarks (M4)

## Decisions (M4)

1. **Lexer strategy (b) stays**: a first-character `switch`, then one `[GeneratedRegex]`
   `EnumerateMatches` call per candidate pattern token. Strategy (a), one big alternation, is
   20 times slower and allocates 1.7 GB per MB of input. No DFA back-end for now; the
   `ILexerEmitter` seam (M5) keeps that door open.
2. **SoA token buffer stays**, for memory and for vectorized scans. It does not make parsing
   faster, and reading kind plus span of every token is a bit slower. Revisit only if tree
   building shows up in a profile.
3. Numbers are from one machine and the in-process toolchain. They are for comparing
   strategies, not absolute claims.

Run with:

    dotnet run -c Release --project benchmarks/Alegria.Benchmarks -- --filter '*'

`-- --check` only verifies that all lexers produce identical token buffers on the input.

Machine: Apple M4, macOS 26.6, .NET 9.0.23 (Arm64 RyuJIT), BenchmarkDotNet 0.15.8,
in-process toolchain (only the .NET 9/10 runtimes are installed; the projects target net8.0).

## Lexer strategy (spec section 16, M4)

Input: 1 MB (1,048,590 chars) of generated C-like source ("MiniC": keywords, identifiers,
numbers, strings, char literals, 30 operators and punctuation, line and block comments).
301,889 tokens and 211,778 trivia. All three lexers produce identical token buffers (checked
in the benchmark's setup).

| Strategy | Mean | Ratio | Allocated |
|---|---:|---:|---:|
| (b) first-char switch + one `ValueMatch` per pattern token | 11.25 ms | 1.00 | 15 MB |
| (a) one alternation regex with a named group per token, group checks after each match | 228.66 ms | 20.3 | 1,684 MB |
| Interpreter (`InterpretedLexer`, reference) | 30.84 ms | 2.7 | 18 MB |

**Result: (b) stays the default.** It is 20 times faster than (a) and allocates nothing per
token. The 15 MB are the token buffer's arrays: about 94 MB/s of source, 27 million tokens a
second. (a) needs a `Match` object per token to find out which group matched (1.7 GB of garbage
for 1 MB of input), and the alternation is tried left to right for every token. It also does not
give maximal munch by itself: longer literals must be ordered before shorter ones by hand.

The (b) lexer in the benchmark is written by hand in the shape the generator emits (section 8).

**Update after M5:** the benchmark now also runs the lexer the generator emits for MiniC.
It produces the same tokens and is within 5% of the hand-written (b):

| Lexer | Mean | Ratio | Allocated |
|---|---:|---:|---:|
| Generated (M5) | 11.53 ms | 1.05 | 15 MB |
| (b) hand-written | 10.94 ms | 1.00 | 15 MB |
| Interpreter | 25.28 ms | 2.31 | 18 MB |

The interpreter got faster (30.8 to 25.3 ms) because the first-character analysis now looks
past lookarounds, so the block-comment pattern is only tried at `/` instead of everywhere.

## Token buffer layout (follow-up from M1)

M1 changed the token buffer from an array of 20-byte token structs (AoS) to a structure of arrays
(SoA): a dense `ushort[]` of kinds, 12 bytes of positions and 2 bytes of mode and flags per
token, so 16 bytes per token instead of 20. Same 301,889 tokens:

| Access pattern | SoA | AoS (20 bytes) |
|---|---:|---:|
| Scan all kinds, scalar loop (the parser's `At` checks) | 155 us | 154 us |
| Scan all kinds, vectorized `Kinds.Count(kind)` | **21 us** | not possible |
| Read kind, start and length of every token (what the tree builder does) | 163 us | **102 us** |

**What this means:**
- A scalar loop over kinds is no faster with SoA. The parser only reads the current token and
  one or two ahead, so the dense kind array does not pay off for its hot path either.
- SoA wins clearly when kinds are scanned with span helpers (`IndexOfAny`, `Count`,
  `SequenceEqual`): 7 times faster. Bracket matching and `SkipUntil` could use that later.
- Reading kind plus span of every token is 60% slower with SoA. Most of that is the bounds
  check in `TokenBuffer.StartOf`/`LengthOf`, which reads a second array. The tree builder could
  use an internal unchecked accessor if this ever shows up in a profile.
- SoA saves 4 bytes per token (20%), 1.2 MB for this input.

**Recommendation:** keep SoA (memory, and vector scans for recovery), and do not expect parse
speed from it. Revisit only if tree building shows up in a profile.
