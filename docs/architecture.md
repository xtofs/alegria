# Architecture: source-generated parser framework for C#

## 1. Purpose, scope and fixed decisions

This document specifies a .NET framework that turns a grammar written in an internal C# DSL into a fast, debuggable, source-generated lexer and parser. It is written for the agent implementing it: sections 4 to 14 are the specification, section 15 is the build order with acceptance criteria, section 16 the testing strategy, and section 17 lists the rules to follow while coding. Working name of the framework and root namespace: `Alegria`.

**Goals**

- Lexing and parsing are separate phases. The parser only ever sees tokens.
- No delegate-based combinators at runtime. Each grammar rule becomes one plain C# method, so stack traces and breakpoints follow the grammar.
- Grammar problems (ambiguity, left recursion, unreachable rules) are compile-time diagnostics.
- Every input yields a complete syntax tree plus diagnostics. Nothing throws on bad input.
- Zero allocations on the hot path except the tree itself.

**Fixed decisions.** These are settled; do not revisit them without asking.

| # | Decision | Consequence for the implementation |
| --- | --- | --- |
| D1 | The internal C# DSL is the foundation. External DSLs are layered on top and lower into the same model. | Every external construct must have an internal-DSL equivalent. External grammars can be ejected to C#. |
| D2 | Targets both config formats and full programming languages. | Full error recovery, Pratt expressions, lexer modes and hand-written (`external`) tokens are in scope from the start. |
| D3 | Pattern tokens are user-written `[GeneratedRegex]` methods; literals and keywords never use regex. | The .NET Regex generator compiles patterns. Our generator never emits `[GeneratedRegex]` (generators cannot chain). |
| D4 | The parser is generated predictive recursive descent with a Pratt loop for operators. | No LR tables, no packrat memoization, no runtime combinators. |
| D5 | The framework always produces its own lossless tree. No semantic actions in grammars. | Other tree shapes come from tree transformations, supported by generated visitor and rewriter base classes. |
| D6 | Runtime library and generated code target .NET 8+ (C# 12). The generator assembly targets netstandard2.0. | Runtime may use `SearchValues`, generic attributes, primary constructors. Generator code may not. |
| D7 | Incremental reparsing is deferred, but must stay possible. | Green nodes store widths, never absolute positions; each token records its lexer mode; every rule is independently callable. |
| D8 | The DSL is executable as well as readable. | The same `Rule` objects drive an interpreter, used for tests and differential checks against generated code. |

## 2. Solution layout

| Project | Target | Contents | Depends on |
| --- | --- | --- | --- |
| `Alegria.Runtime` | net8.0 | Tokens, token buffer, token sets, event buffer, green/red tree, diagnostics, recovery helpers, attributes, the `Rule` DSL types | nothing |
| `Alegria.Grammar` | netstandard2.0 | Grammar IR, lowering, analysis (nullable, FIRST/FOLLOW, conflicts), regex-subset parser for first-char sets | nothing (source-linked into the generator) |
| `Alegria.Generator` | netstandard2.0 | `IIncrementalGenerator`: reads the internal DSL and `.grammar` files, emits lexer, parser, tree and visitor code | `Alegria.Grammar`, Microsoft.CodeAnalysis.CSharp |
| `Alegria.Interpreter` | net8.0 | Runs `Rule` objects directly against a token buffer | `Alegria.Runtime`, `Alegria.Grammar` |
| `Alegria.External` | netstandard2.0 | Parser for the external `.grammar` syntax, lowering to the IR, eject to C# | `Alegria.Grammar` |
| `Alegria.Tool` | net8.0 | `dotnet alegria` CLI: `eject`, `dump-ir`, `trace` | `Alegria.External`, `Alegria.Interpreter` |
| `Alegria.Tests` | net8.0 | Unit, snapshot, differential and fuzz tests | all |
| `Alegria.Benchmarks` | net8.0 | BenchmarkDotNet suites for lexer back-ends and parsing | `Alegria.Runtime`, samples |
| `samples/Calc`, `samples/Json`, `samples/MiniC` | net8.0 | Reference grammars of growing size, written to be read (samples/README.md); MiniC exercises recovery, Pratt and lexer modes | `Alegria.Runtime` + generator, System.CommandLine |

Packaging: one NuGet package `Alegria` containing the runtime as a lib and the generator under `analyzers/dotnet/cs`. `Alegria.Grammar` and `Alegria.External` are compiled into the generator assembly (Roslyn loads no transitive dependencies for analyzers). The package is packed from `src/Alegria.Runtime` (`PackageId` `Alegria`), which pulls the built generator into `analyzers/dotnet/cs`; the version comes from the git tag `vX.Y.Z` (MinVer). The first release is `0.1.0-preview.1`: 0.x means the API may change. `Alegria.Interpreter` and `Alegria.Tool` are not in the package yet; the samples and tests reference them as projects. See `docs/publishing.md`.

The generator emits files with readable names (`CalcParser.Parser.g.cs`, `CalcParser.Syntax.g.cs`, `CalcLexer.Lexer.g.cs`), and samples set `EmitCompilerGeneratedFiles=true` so generated code is reviewable.

## 3. Architecture overview

Data flows top to bottom. The internal DSL is the contract: external front-ends lower into the same grammar IR the internal DSL produces, and both back-ends consume only the IR. Both back-ends run on the same runtime, so for any input the interpreter and the generated parser must produce byte-identical event streams.

1. **Front-end.** The generator finds classes marked `[Lexer<T>]` and `[Parser<TLexer>]`, reads the token enum and the rule properties as syntax via the semantic model, and lowers them to the IR. `.grammar` files in `AdditionalFiles` go through the external parser into the same IR.
2. **Analysis.** The IR is validated and annotated (nullable, FIRST, FOLLOW, decision sets). Problems become Roslyn diagnostics located on the user’s C# or `.grammar` source.
3. **Emission.** The generator emits the lexer dispatch, one parse method per rule, the `SyntaxKind` enum, typed red-node wrappers and visitor/rewriter base classes.
4. **Runtime.** At run time: text → lexer → `TokenBuffer` → parser → event buffer → tree builder → green tree → red tree with typed wrappers, plus a diagnostics list.

*Diagram: Every front-end lowers into the internal DSL; one IR feeds both back-ends (layers · 2 external front-ends, 1 internal DSL, 2 back-ends, 1 runtime)*

## 4. Runtime core (`Alegria.Runtime`)

The runtime is small, non-generic on the hot path, and shared by generated code, hand-written rules and the interpreter. Token and syntax kinds are `ushort` internally; generated code exposes them as the user’s enum and a generated `SyntaxKind` enum.

**Tokens**

```csharp
public readonly struct Token
{
    public readonly ushort Kind;        // user token enum value
    public readonly byte   Mode;        // lexer mode the token was lexed in (D7)
    public readonly TokenFlags Flags;   // Missing, Error, PrecededByNewline, ...
    public readonly int    Start;       // offset in source
    public readonly int    Length;
    public readonly int    TriviaStart; // index into TokenBuffer.Trivia
    public readonly ushort TriviaCount; // leading trivia; trailing trivia = next token's leading up to first newline
}

public sealed class TokenBuffer      // produced by the lexer, consumed by the parser
{
    public ReadOnlySpan<Token> Tokens { get; }   // always ends with one EndOfInput token
    public ReadOnlySpan<Token> Trivia { get; }
    public string Source { get; }
}
```

**TokenSet**: a 512-bit value type (`[InlineArray(8)]` of `ulong`) with `|`, `&`, `Contains(ushort)` and `IsEmpty`. Passed as `in TokenSet`. Grammars with more than 512 token kinds get diagnostic AL0105.

**Events**

```csharp
public enum EventKind : byte { Start, Token, Finish, Error, Tombstone }
public readonly record struct Event(EventKind Kind, ushort SyntaxKind, int Payload);

public sealed class EventBuffer
{
    public Marker Start();                          // pushes a Tombstone, returns its index
    public CompletedMarker Complete(Marker m, ushort kind);  // turns the Tombstone into Start(kind), appends Finish
    public Marker Precede(CompletedMarker completed);        // wraps an already completed node (Pratt left operands)
    public void   Abandon(Marker m);                // leaves the Tombstone, children attach to the parent
    public void   Token(int tokenIndex);
    public void   Error(int diagnosticIndex);
    public int    Checkpoint { get; }               // for speculation
    public void   Rewind(int checkpoint);
}
```

This is the rowan/rust-analyzer event model including `Precede` (forward parents), which is required so a Pratt loop can wrap `a` into `Binary(a, +, b)` without re-parsing.

**ParserBase**: abstract base class of every generated parser and the interpreter. Its protected API is the only thing generated and hand-written rules call.

| Member | Behaviour |
| --- | --- |
| `Current`, `Peek(int k)` | Current token kind and k-token lookahead (trivia already excluded) |
| `At(kind)`, `AtAny(in TokenSet)` | Tests, no side effects |
| `Bump()` | Emits a Token event and advances |
| `Expect(kind, in TokenSet recovery)` | Bumps if at `kind`; else runs single-token repair or reports and emits a Missing token (section 10) |
| `Start()`, `Complete(m, kind)`, `Precede(m)` | Forward to the event buffer |
| `Report(DiagnosticId, args)` | Adds a diagnostic at the current token, respecting cascade suppression |
| `Speculate(...)` | Saves token index + event checkpoint, disables diagnostics, restores on failure |
| `partial void OnEnter(RuleId)`, `OnExit(RuleId)` | Tracing hooks. Emitted by the generator into the user’s partial parser class, not ParserBase, because partial methods cannot span types. Calls vanish when not implemented |

**Tree**: `GreenNode(ushort kind, int width, GreenElement[] children)` and `GreenToken(ushort kind, int width, trivia)` are immutable and store widths only (D7). `SyntaxNode` (red) wraps a green node with parent and absolute offset, created lazily. `SyntaxTree` holds source, root, token buffer and the diagnostics list. Missing tokens are zero-width `GreenToken`s with the Missing flag; skipped tokens live in an `Error` node.

**Diagnostics**: `Diagnostic(string Id, Severity, TextSpan Span, string Message)`. Message templates live in one resource table keyed by id.
`Diagnostic.Format(sourceName, source)` prints `name(line,column): severity id: message`, using `LinePosition.Of(text, offset)` (1-based).

**Pipeline**: `ParsePipeline` holds the stages ReadSource → Lex → Parse of one input as lazy, cached properties: `Source`, `Tokens`, `Tree` (and `Events`, `Diagnostics`, a by-product of parsing). Reading a stage runs the earlier ones once; later reads reuse the results, so asking for the tokens after the tree does not lex again. `SourceInput` names the input and reads it when first needed (`FromText`, `FromFile`, `FromReader`). `Then(tree => ...)` adds a stage of the user's own (an evaluator, a converter) as a `ParsePipeline<TResult>` whose `Result` is computed once. `Stages` tells which stages have run without running more, and is the pipeline's debugger display. Generated parsers create one with `XParser.Pipeline(SourceInput)` or `XParser.Pipeline(string)`; the interpreter with `GrammarInterpreter.Pipeline(SourceInput)`. Not thread-safe.

There is no command-line driver in the runtime: each sample has its own `Main`, and the tool its own argument handling.

## 5. Internal DSL: token declarations

Tokens are declared on one enum. Every member carries exactly one kind attribute. Pattern regexes live on methods of a partial lexer class so the .NET Regex generator compiles them (D3).

| Attribute (on enum member) | Meaning | Matched by |
| --- | --- | --- |
| `[Literal("==")]` | Fixed text: operators, punctuation | Generated char switch / unrolled trie, longest match |
| `[Keyword("let")]` | Reserved word | Reclassification of the identifier token (see `Keywords = true`) |
| `[ContextualKeyword("get")]` | Word that stays an identifier but can be tested with `AtContextual(...)` | Same reclassification, kept as identifier kind |
| `[Pattern]`, `[Pattern(Keywords = true)]` | Regex token; `Keywords = true` marks the one token keywords are reclassified from | `[Token<T>]` regex method |
| `[Trivia]` | Whitespace, comments; attached to the next token | `[Token<T>]` regex method |
| `[External]` | Hand-written token (nested comments, raw strings, indentation) | User method `bool Lex<Member>(ReadOnlySpan<char> s, int pos, out int length)` |
| `[Mode("Interp")]` on any of the above | Token only exists in that lexer mode; default mode is `""` | n/a |

Modes are switched by `[PushMode("Interp")]` / `[PopMode]` on the token that enters or leaves them (e.g. `${` and `}` in string interpolation). The lexer keeps a mode stack; each token records the mode it was lexed in.

```csharp
// Alegria.Runtime
[AttributeUsage(AttributeTargets.Method)]
public sealed class TokenAttribute<TKind>(TKind kind) : Attribute where TKind : struct, Enum
{
    public TKind Kind { get; } = kind;
    public string? First { get; init; }   // optional first-char set override, e.g. "0-9"
}
```

```csharp
using TokenAttribute = Alegria.TokenAttribute<CalcToken>; // alias keeps [Token(...)] short; verify it compiles (M1)

public enum CalcToken
{
    [Literal("+")] Plus, [Literal("-")] Minus, [Literal("*")] Star, [Literal("/")] Slash,
    [Literal("(")] LParen, [Literal(")")] RParen, [Literal("=")] Assign, [Literal(";")] Semi,
    [Keyword("let")] Let, [Keyword("print")] Print,
    [Pattern] Number,
    [Pattern(Keywords = true)] Ident,
    [Trivia] Whitespace,
    [Trivia] Comment,
}

[Lexer<CalcToken>]
public partial class CalcLexer
{
    [Token(CalcToken.Number)]     [GeneratedRegex(@"\G\d+(\.\d+)?")] private static partial Regex Number();
    [Token(CalcToken.Ident)]      [GeneratedRegex(@"\G[A-Za-z_]\w*")] private static partial Regex Ident();
    [Token(CalcToken.Whitespace)] [GeneratedRegex(@"\G\s+")]          private static partial Regex Ws();
    [Token(CalcToken.Comment)]    [GeneratedRegex(@"\G//[^\n]*")]     private static partial Regex LineComment();
}
```

The enum must also declare members marked \[EndOfInput\] and \[ErrorToken\] (C# enums cannot be partial, so the generator cannot add `EndOfInput` and `Error` kinds itself; omitted from the sample for brevity). Validation rules (diagnostics in section 14): every `[Pattern]`/`[Trivia]` member has exactly one `[Token]` method and vice versa; `[Token<T>]` uses the enum named in `[Lexer<T>]`; patterns start with `\G`; at most one `Keywords = true` token; every keyword text matches that token’s pattern; no member without an attribute; no duplicate literal text.

## 6. Internal DSL: rule constructs

Rules are expression-bodied `static Rule` properties on a partial class marked `[Parser<TLexer>]` that derives from `Grammar<TToken>`. The generator reads them as syntax and never executes them. Any expression outside the table below is diagnostic AL0201, so the DSL is a closed, declarative subset of C#.

| Construct | Meaning | Generated shape |
| --- | --- | --- |
| `a + b` | Sequence | Statements in order |
| `a \| b` | Ordered choice, must be LL(1)-decidable | `switch` on `Current` over FIRST sets |
| `Token(Kind)` | Match one token (a terminal); always written explicitly | `Expect(kind, ...)` |
| `Token(Kind, "Name")` | Labelled terminal, same as `Token(Kind).As("Name")` | `Expect(kind, ...)`; property `Name` on the node wrapper |
| `RuleName` (property reference) | Call another rule | `ParseRuleName(recovery)` |
| `Many(a)`, `OneOrMore(a)`, `Optional(a)` | Repetition | `while` / `do-while` / `if` guarded by FIRST(a) |
| `SeparatedBy(a, sep, allowTrailing: false)` | Lists like `a, a, a` | Loop with separator handling and recovery |
| `a.As("Name")` | Label a child (usually a rule reference) for the typed wrapper | Property `Name` on the node wrapper |
| `a.Label("statement")` | Human name used in “expected ...” messages | Diagnostic text |
| `a.SyncAt(t1, t2)` | Extra recovery anchors for this rule | Added to the recovery set |
| `Try(a)` | Speculative parse, only where LL(1) fails | `Speculate(...)` call |
| `Lookahead(a)`, `Not(a)` | Syntactic predicates, consume nothing | `Speculate` returning bool |
| `Contextual("get")` | Match a contextual keyword | `ExpectContextual(...)` |
| `Pratt(primary, operators...)` | Operator-precedence expression | One `ParseX(int minPower, ...)` method |
| `Prefix(t, power)`, `Postfix(t, power)`, `InfixLeft(power, t...)`, `InfixRight(power, t...)` | Operator table entries for `Pratt` | Cases in the Pratt loop |
| `Node("Kind", a)` | Wrap a sub-sequence in its own node without a separate rule | Inline `Start`/`Complete` |
| `Hidden(a)` (on a rule) | Rule produces no node of its own; children attach to parent | No `Start`/`Complete` |
| `EndOfInput` | Match the end token | `Expect(EndOfInput, ...)` |

**Terminals are explicit.** There is no implicit conversion from a token kind to `Rule`: a terminal is always `Token(Kind)`, and a bare name in a rule body is a rule reference. Terminals and non-terminals are told apart at a glance, and `A | B` on two token kinds (C#'s bitwise OR of enum values, which would silently become a third kind) never compiles as a rule. Places that take token kinds directly (`Prefix`, `InfixLeft`, `SyncAt`, `External(first: ...)`) are unaffected; inside `Token(...)` a bitwise OR is still possible and is AL0204. (Decided after M5.)

Each rule produces one node whose `SyntaxKind` is the property name, unless marked `Hidden`. Rule properties may reference each other recursively; left recursion is rewritten (section 7) or reported.

**Hand-written rules.** If the partial parser class already declares `void ParseFoo(in TokenSet recovery)`, the generator calls it and does not emit one. A hand-written rule must still be declared in the DSL as `static Rule Foo => External(first: ...)` so analysis knows its FIRST set.

```csharp
using static CalcToken;

[Parser<CalcLexer>]
public partial class CalcParser : Grammar<CalcToken>
{
    static Rule Program   => Many(Statement) + EndOfInput;
    static Rule Statement => Hidden(LetStmt | PrintStmt).Label("statement").SyncAt(Semi);
    static Rule LetStmt   => Token(Let) + Token(Ident, "Name") + Token(Assign) + Expr.As("Value") + Token(Semi);
    static Rule PrintStmt => Token(Print) + Expr.As("Value") + Token(Semi);

    static Rule Expr => Pratt(
        primary: Token(Number) | Token(Ident) | Node("ParenExpr", Token(LParen) + Expr + Token(RParen)),
        Prefix(Minus, power: 30),
        InfixLeft(power: 20, Star, Slash),
        InfixLeft(power: 10, Plus, Minus));
}
```

Because `Rule` and its operators are real runtime types, executing the properties builds `Rule` object graphs that the interpreter runs (section 12). The generator and the interpreter must agree on semantics for every construct.

## 7. Grammar IR and analysis (`Alegria.Grammar`)

The IR is an immutable object model with value equality (required for incremental generator caching). It carries a value-type source location (file path plus text span, never a Roslyn Location object, which would break caching) on every element so diagnostics point at the user’s C# or `.grammar` text.

```csharp
sealed record GrammarModel(string Namespace, string ParserName, LexerModel Lexer,
                           EquatableArray<RuleModel> Rules, string StartRule);
sealed record LexerModel(string EnumName, EquatableArray<TokenModel> Tokens, EquatableArray<string> Modes);
sealed record TokenModel(string Name, ushort Value, TokenKind Kind, string? Text, string? Pattern,
                         string? RegexMethod, string Mode, CharSet First, Location Loc);
sealed record RuleModel(string Name, Expr Body, RuleFlags Flags, string? Label,
                        EquatableArray<string> SyncTokens, Location Loc);
abstract record Expr(Location Loc);   // Seq, Choice, TokenRef, RuleRef, Repeat, Optional, Separated,
                                      // Labeled, Try, Predicate, Pratt, InlineNode, Contextual, External
```

**Analysis passes, in order**

1. **Resolution**: every `RuleRef` and `TokenRef` resolves; the start rule exists; unreachable rules warn.
2. **Left recursion**: direct left recursion of the form `A => A + x | y` is rewritten to `y + Many(x)` with a node-wrapping loop (`Precede`), so the tree still looks left-associative. Indirect left recursion is an error that suggests `Pratt`.
3. **Nullable, FIRST, FOLLOW**: standard fixed-point computation over token sets.
4. **Decision sets**: for each `Choice`, `Repeat` and `Optional`, compute the token set that selects each branch. Overlap is an LL(1) conflict error naming the rules and tokens, unless a branch is wrapped in `Try` or guarded by a predicate.
5. **Recovery sets**: per rule, its FOLLOW set plus declared `SyncAt` tokens, used to build the `recovery` argument at each call site.
6. **Pratt checks**: no operator token appears both as prefix and as primary start; binding powers are consistent.
7. **Typed-wrapper shape**: from labels, compute each node’s properties and their types (token, node, optional, list). A label used twice in one rule with different types is an error.

All sets are emitted as `static readonly TokenSet` fields so no set is built at run time.

## 8. Lexer generation

The generator emits a `Lex(string source) : TokenBuffer` method plus a private `NextKind` dispatch into the user’s partial lexer class.

**Dispatch algorithm per position**

1. `switch` on the current char. Each case lists the tokens whose first-char set contains that char (literals, pattern tokens, trivia, external tokens of the current mode).
2. Literal candidates are matched by an unrolled trie in the case body (`==` before `=`).
3. Pattern and trivia candidates are matched by calling the user’s regex method: `regex.EnumerateMatches(span, pos)` and reading the first `ValueMatch` length. No `Match` objects are allocated and no capture groups are scanned.
4. **Longest match wins**; on equal length the earlier enum member wins. This is maximal munch, which a leftmost-first regex alternation would not give.
5. If the winner is the `Keywords = true` token, its text is classified by a generated `switch` on length then content; a hit returns the keyword kind (contextual keywords keep the identifier kind and set a flag).
6. Trivia are appended to the trivia list and attached as leading trivia of the next real token.
7. Tokens marked `[PushMode]`/`[PopMode]` update the mode stack; the dispatch `switch` is per mode.

**First-char sets.** Computed in the generator by a small parser for a regex subset: literals, escapes, `[...]` classes, `.`, groups, alternation and quantifiers. The set is only a prefilter, the regex still decides the match, so over-approximation is always safe: any construct the subset parser does not understand (lookarounds, `\p{...}`, backreferences, inline options) widens the set to “any char” and the token is tried in the `default` branch. `[Token(First = "...")]` overrides the computed set. Non-ASCII first chars go to the `default` branch.

**Errors.** If no candidate matches, the lexer consumes a run of chars until the next char that can start any token in the current mode (a generated `SearchValues<char>` of all first chars), emits one `Error` token over the run, and reports one AL1001 diagnostic for it.

**Example of generated code**

```csharp
partial class CalcLexer
{
    private ushort NextKind(ReadOnlySpan<char> s, int pos, out int length)
    {
        switch (s[pos])
        {
            case '+': length = 1; return K.Plus;
            case '/':
                if (TryRegex(LineComment(), s, pos, out length)) return K.Comment;   // longer than '/'
                length = 1; return K.Slash;
            case >= '0' and <= '9':
                TryRegex(Number(), s, pos, out length); return K.Number;
            case '_' or (>= 'a' and <= 'z') or (>= 'A' and <= 'Z'):
                TryRegex(Ident(), s, pos, out length);
                return Keywords.Classify(s.Slice(pos, length));   // Let, Print, or Ident
            case ' ' or '\t' or '\r' or '\n':
                TryRegex(Ws(), s, pos, out length); return K.Whitespace;
            default:
                return LexErrorRun(s, pos, out length);
        }
    }
}
```

**Back-end seam.** Keep dispatch emission behind an interface (`ILexerEmitter`) so a later own-DFA back-end can replace the regex calls without touching the parser or runtime.

## 9. Parser generation

The generator emits into the user’s partial parser class (which inherits `ParserBase` through `Grammar<T>`):

- `public static SyntaxTree Parse(string source)`, `Parse(TokenBuffer tokens)` and `Parse(TokenBuffer tokens, out EventBuffer events)`.
- `public static ParsePipeline Pipeline(SourceInput input)` and `Pipeline(string source)` (section 4).
- One `private void Parse<Rule>(in TokenSet recovery)` per rule, plus `ParseX(int minPower, in TokenSet recovery)` for Pratt rules.
- The `SyntaxKind` enum (one member per rule, `Node(...)` and Pratt node), `RuleId` enum, and the static `TokenSet` fields from analysis.
- `partial void OnEnter(RuleId id); partial void OnExit(RuleId id);`.

**Lowering rules for the emitted code**

| IR | Emitted C# |
| --- | --- |
| Rule body | `OnEnter; var m = Start(); <body>; Complete(m, SyntaxKind.X); OnExit` |
| Seq | Statements; each element’s recovery set = caller recovery ∪ FIRST of the remaining elements |
| Choice | `switch (Current)` with one `case` group per branch’s decision set; `default`: report “expected \<label or FIRST>” and recover |
| Repeat / Optional | `while (AtAny(Sets.X_First))` / `if (...)`; a loop that made no progress breaks (guards against infinite loops on errors) |
| Separated | Loop on separator; a missing element after a separator is reported once; trailing separator allowed only if declared |
| Try / predicates | `Speculate(static p => p.ParseFoo(...))` returning bool; the only lambda allowed in generated code, `static` so it allocates nothing |
| Pratt | Prefix `switch`, then `while` over infix/postfix operators with `power >= minPower`; uses `Precede` to wrap the left operand |

**Readability requirements.** Generated methods are formatted, use the user’s names, contain no `goto`, and have a comment linking back to the DSL property (`// CalcParser.LetStmt, Grammar.cs line 12`). A stack trace during a parse must read as a chain of `ParseX` methods.

**Example of generated code**

```csharp
partial class CalcParser
{
    private void ParseLetStmt(in TokenSet recovery)
    {
        OnEnter(RuleId.LetStmt);
        var m = Start();
        Expect(K.Let,    recovery | Sets.LetStmt_1);
        Expect(K.Ident,  recovery | Sets.LetStmt_2);
        Expect(K.Assign, recovery | Sets.Expr_First);
        ParseExpr(0,     recovery | Sets.Semi);
        Expect(K.Semi,   recovery);
        Complete(m, SyntaxKind.LetStmt);
        OnExit(RuleId.LetStmt);
    }

    private void ParseExpr(int minPower, in TokenSet recovery)
    {
        var lhs = Start();
        switch (Current)
        {
            case K.Minus: Bump(); ParseExpr(30, recovery); Complete(lhs, SyntaxKind._Expr_Prefix); break;
            case K.Number or K.Ident: Bump(); Complete(lhs, SyntaxKind._Expr_Primary); break;
            case K.LParen: /* ParenExpr */ break;
            default: ReportExpected("expression"); RecoverExpr(lhs, recovery); return;
        }
        while (true)
        {
            var (power, rightPower) = Current switch
            {
                K.Star or K.Slash => (20, 21),
                K.Plus or K.Minus => (10, 11),
                _ => (-1, -1),
            };
            if (power < minPower) break;
            var bin = Precede(lhs);
            Bump();
            ParseExpr(rightPower, recovery);
            lhs = Complete(bin, SyntaxKind._Expr_Binary);
        }
    }
}
```

The snippet shows shape, not final names; follow the lowering table.

## 10. Error recovery

Recovery is driven entirely by sets computed in analysis, so a grammar gets reasonable recovery with no extra work and can tune it with `Label` and `SyncAt`. The interpreter must implement exactly the same strategy.

**`Expect(kind, recovery, next)` when the current token is not `kind`**

`next` is what can come right after `kind` in the same sequence (the FIRST sets of the remaining items); generated code passes it for every token in a sequence.

1. **Single-token deletion**: if `Peek(1) == kind`, wrap the current token in an `Error` node, report “unexpected X”, then bump `kind`. Two exceptions, where the current token is more likely to be right and `kind` missing: the current token is in `next` and `Peek(2)` is not (`fn (a: int)` misses a name, the `(` is not extra; `let x x = 1` still deletes the second `x`), or the current token is a closing bracket that is in `recovery` (`{ 1 };` closes the block at `}`).
2. **Single-token insertion**: otherwise report “expected kind, found X”, emit a zero-width Missing token and continue without consuming; the enclosing rule’s next `Expect` or loop resynchronises. When a line break separates the current token from the previous one, the diagnostic points at the end of the previous line, where the token belongs (`let x = 1⏎let y` reports the missing `;` after `1`).

**Choice `default` branch and failed rule starts**: skip tokens into an `Error` node until the current token is in `recovery` (the union of FOLLOW sets and `SyncAt` tokens of all active rules) or is `EndOfInput`, then return. Skipping never passes a token in `recovery`, so outer rules always get a chance to continue.

**Pratt operands**: when no operand starts at the current token, report, then skip until `recovery` or an operand start; if an operand follows the garbage it is parsed as the operand (`1 + * 2` keeps `2` as the right-hand side).

**Separated lists**: when an element starts where the list could not end (the token is not in the list’s FOLLOW set), the separator is missing: report it, emit a Missing separator and continue the list (`f(1 2)`, `[1 2]`). The wider recovery set is not consulted, because an element start is usually also a statement start somewhere.

**Balanced skipping**: when skipping, bracket pairs declared on the lexer (`[Brackets("(", ")")]`, `{}`, `[]`) are skipped as units, so an error inside a block does not resynchronise on the block’s inner `;`.

**Cascade suppression**: after a diagnostic, further diagnostics are suppressed until at least 3 tokens have been consumed by successful `Expect`/`Bump` calls. Suppressed errors still produce Missing/Error nodes.

**Messages**: “expected A, B or C, found D”. A rule with a `Label` that cannot start reports its label (“expected statement”). Otherwise the alternatives are token display names (`Literal` text, keyword text, or the member name for patterns); more than 5 alternatives collapse to the innermost rule label.

**Invariants (tested)**: the parser terminates on every input; it consumes all tokens; the concatenated text of the tree equals the source (lossless, Missing tokens are zero-width); every Error node and Missing token is matched by a diagnostic unless suppressed.

## 11. Syntax tree, typed wrappers and transformations

The framework produces exactly one tree shape: the lossless green/red tree built from the event buffer (D5). Typed access and other tree shapes are layered on top.

**Tree builder**: walks the event buffer once, resolving forward parents from `Precede`, attaching trivia to tokens, and producing green nodes. It is shared by generated parsers and the interpreter.

**Typed wrappers (generated, M8)**: one `sealed partial class XSyntax` per node kind (`LetStmtSyntax`, `_Expr_BinarySyntax`, ...), a thin view over a red `SyntaxNode`, emitted into `<Parser>.Syntax.g.cs` in the parser's namespace. Properties come from `.As("Name")` labels:

| Labelled element | Property type |
| --- | --- |
| Token, or a choice of tokens | `SyntaxToken` (a zero-width Missing token if absent); `SyntaxToken?` when optional, in a choice, or used more than once |
| Rule or `Node(...)` | `XSyntax?` |
| Hidden or Pratt rule, or a choice of rules | The rule's group interface, `IStatementSyntax?` for `Hidden(LetStmt \| PrintStmt)`; for other choices the smallest group that holds all kinds, else `SyntaxWrapper?` |
| Tokens and nodes mixed (`Hidden(Object \| Token(String))`) | `SyntaxElement?` |
| Inside `Many`/`OneOrMore`, or a labelled `Many` | `SyntaxList<T>` with `T` from the rows above |
| A labelled `SeparatedBy` | `SeparatedSyntaxList<T>` (elements, plus `Separators`) |

- **Groups are interfaces**, not abstract classes: one `IXSyntax` per hidden rule and per Pratt rule, implemented by every node kind the rule can produce. A kind can be in several groups (MiniC's `VarDecl` is both a declaration and a statement), which single inheritance cannot express.
- **Pratt node kinds** are named after their rule: `_Rule_Prefix`, `_Rule_Postfix`, `_Rule_Binary` and `_Rule_Primary` (Calc: `_Expr_Binary`, wrapper `_Expr_BinarySyntax`, visitor method `Visit_Expr_Binary`). Grammar names may not start with `_` (AL0310), so these never clash with a rule or `Node(...)` name, and two Pratt rules never share a kind.
- **Pratt nodes** have fixed properties: `_Expr_Prefix` has `Operator` and `Operand`, `_Expr_Binary` has `Left`, `Operator` and `Right`, `_Expr_Postfix` has `Operand` and `Operator`. `_Expr_Primary` gets the labels of the primary alternatives, or, when they have none, one property `Value` for the whole primary.
- **Hidden rules are inlined**: their labels become properties of the node that calls them.
- **How a property finds its child**: labels are not stored in the tree. Each wrapper holds its node's shape (the rule body as child kinds, with the labels; runtime `SyntaxShape`), and matches the node's children against it on first use, like a small LL(1) parser over kinds with backtracking in choices. Error nodes are skipped, missing tokens are ordinary children, an absent element is just not found. So wrappers never throw, and every child of a tree without errors is accounted for (tested on all samples).
- `SyntaxNode.As<T>()` returns the wrapper or null, cached on the node, so the same node always gives the same wrapper. `XParser.Wrap(node)` returns the wrapper of any kind. `switch` patterns on wrappers and group interfaces work.
- Labels must be C# identifiers and must not collide with wrapper members such as `Kind` or `Span` (AL0309).

**Transformations (generated, M8)**: the bases live in the runtime (`SyntaxVisitor<TResult>`, `SyntaxWalker`, `SyntaxRewriter`); the generated classes add one virtual method per node kind and dispatch on the kind. The prefix is the parser name without `Parser`.

- `abstract class CalcSyntaxVisitor<TResult>` with one virtual `VisitX(XSyntax)` per kind. The default visits the child nodes and combines their results with `AggregateResult` (the last child's result unless overridden; `DefaultResult` for a node without children). This is how users build ASTs, evaluators or symbol tables; `samples/Calc/CalcEvaluator.cs` is one (`--eval`).
- `abstract class CalcSyntaxWalker` (void, depth-first) for analyses, with `VisitToken` for every token.
- `class CalcSyntaxRewriter`: each `VisitX` returns the replacement (the node itself, another node, or null to remove it); `VisitToken` likewise, with `SyntaxToken.WithText` to change a token. The default rebuilds a node only when a child changed, so unchanged subtrees keep their green nodes. A changed root is a new red tree detached from the original `SyntaxTree`.

**Debugging aids (runtime)**: text forms implement `IWritable` (`WriteTo(TextWriter)`), and the extension `ToDisplayString()` turns any of them into a string with invariant culture and `\n` line ends, for snapshots. `SyntaxTree`/`SyntaxNode` write an indented tree with spans and trivia; `EventBuffer` writes the linear event log (`events.WithNames(info, tokens)` adds kind names and token text); `GrammarListing` is the `.grammar` listing of the IR. Nesting is done inside `WriteTo` (an internal indenting writer), never through depth parameters, and `ToString()` is not tied to these forms; `OnEnter`/`OnExit` implementations can record a trace consumed by `dotnet alegria trace`.

## 12. Interpreter (`Alegria.Interpreter`)

The interpreter runs a grammar without code generation. It exists for unit tests, a grammar REPL, and differential testing; it is not a production path and is allowed to be slower.

- **Input**: the `Rule` objects obtained by executing the DSL properties (via reflection over the `[Parser]` class), converted by a runtime lowering into the same `GrammarModel` the generator builds. Both lowerings must produce equal IR for the same grammar; a test asserts this for every sample.
- **Lexer**: uses the same regex methods (invoked by reflection) and the same dispatch rules as section 8, driven from the IR instead of generated code.
- **Parser**: a `ParserBase` subclass that walks IR nodes recursively, using the same decision sets, recovery sets and `ParserBase` API as generated code.
- **Contract**: for any grammar and input, interpreter and generated parser produce identical token buffers, identical event streams and identical diagnostics. Any divergence is a bug in one of them.

## 13. External DSL front-end (`Alegria.External`)

The external syntax is a thin textual spelling of the internal DSL (D1). It adds no semantics: every construct maps 1:1 to a row of the table in section 6. The grammar IR printer (`GrammarPrinter`, what `--ir` and the generated `GrammarListing` property print) writes exactly this syntax, so every sample grammar has a reviewed `.grammar` spelling in the snapshots `Ir.Calc`, `Ir.Json` and `FeatureGrammar.ir`.

```
grammar CalcParser namespace Demo.Calc ;

tokens CalcToken lexer CalcLexer {
    literal    Plus       '+' ;
    literal    Minus      '-' ;
    literal    Star       '*' ;
    literal    Slash      '/' ;
    literal    LParen     '(' ;
    literal    RParen     ')' ;
    literal    Assign     '=' ;
    literal    Semi       ';' ;
    keyword    Let        'let' ;
    keyword    Print      'print' ;
    pattern    Number     /\d+(?:\.\d+)?/ ;
    pattern    Ident      /[A-Za-z_]\w*/ keywords ;
    trivia     Whitespace /\s+/ ;
    trivia     Comment    /\/\/[^\n]*/ ;
    end        EndOfInput ;
    error      Error ;
    brackets '(' ')' ;
}

Program   = Statement* EOF ;
Statement = hidden(LetStmt | PrintStmt) label "statement" sync ';' ;
LetStmt   = 'let' Name:Ident '=' Value:Expr ';' ;
PrintStmt = 'print' Value:Expr ';' ;
Expr = pratt {
    primary Number | Ident | node ParenExpr('(' Expr ')') ;
    prefix 30  '-' ;
    left 20    '*' '/' ;
    left 10    '+' '-' ;
} label "expression" ;
```

**Lexical rules.** Keywords of the grammar language are lowercase; names (tokens, rules, labels, node kinds) are as declared in C# and may not start with `_` (AL0310 for rules and node kinds; `_` inside a name is fine), so eject round-trips to the same enum and class names. `//` starts a comment to the end of the line. Quoted token text uses single quotes, other strings (labels) double quotes; both escape with `\`. Patterns are written between slashes, with `/` escaped as `\/`; the leading `\G` of section 17 rule 3 is implied and added by eject.

**Tokens.** `tokens Enum lexer Lexer { ... }` declares the members in enum order (values count from 0): `literal Name 'text'`, `keyword Name 'text'`, `contextual Name 'text'`, `pattern Name /regex/`, `trivia Name /regex/`, `external Name`, `end Name`, `error Name`. Suffixes: `keywords` (the token keywords are reclassified from), `mode M`, `push M` (`push default` for the default mode), `pop`. `brackets '(' ')', '[' ']' ;` lists the bracket pairs.

**Rules.** `Name = body modifiers ;` where the modifiers are `label "text"` and `sync token...`; `hidden(body)` marks a hidden rule. In a body, a literal or keyword token is written as its quoted text (or by name when two tokens share the text, as in different lexer modes), any other token or rule by name, and end of input as `EOF`. From loosest to tightest: `a | b` (choice; a leading `|` is allowed so alternatives can go one per line), `a b` (sequence), `Label:a` (label, `Token(X, "Label")` and `.As("Label")`), `a*`, `a+`, `a?`, then atoms: a name, `( ... )`, `separated(element, separator)` and `separated(element, separator, trailing)`, `node Kind(body)`, `try(body)`, `lookahead(body)`, `not(body)`, `contextual('text')`, `external(first tokens)`. Direct left recursion is written as such (`Access = Access '.' Member:Ident | Name:Ident ;`). A Pratt rule is `Name = pratt { primary body ; prefix P tokens ; postfix P tokens ; left P tokens ; right P tokens ; } modifiers ;` with binding powers P.

**Analysis in the printed IR** (FIRST, FOLLOW, nullable, token values, first-character sets, node kinds) is written only in `//` comments, never as grammar text. A later version may let authors write `first { ... }` / `follow { ... }` as assertions checked by the analysis; the comment form is printed so that it could be promoted to that syntax unchanged.

- **Input**: `*.grammar` files registered as `AdditionalFiles`. The generator emits the token enum, lexer class and parser class as partial classes in the declared namespace, so users can add hand-written rules in their own partial file.
- **Regex patterns**: the generator cannot emit `[GeneratedRegex]` (no generator chaining), so external grammars use `static readonly Regex` fields built with `RegexOptions.Compiled`. For fully source-generated regexes, `dotnet alegria eject Calc.grammar` writes the equivalent internal-DSL C# files, after which the `.grammar` file is removed from the build.
- **Bootstrap**: in v1 the external parser is hand-written recursive descent inside the generator, because the generator (netstandard2.0) cannot reference the net8.0 runtime. A test additionally writes the external syntax as an internal-DSL grammar in Alegria.Tests and checks both parsers agree on all sample grammars; true self-hosting is deferred.
- **Diagnostics** from the external parser carry `.grammar` file locations and use the same ids as the internal DSL where the problem is the same.

## 14. Diagnostics catalogue

Ids are stable and documented. Ranges: AL01xx lexer declarations, AL02xx DSL syntax, AL03xx grammar analysis, AL04xx external DSL, AL1xxx runtime (reported in `SyntaxTree.Diagnostics`, not by the compiler). The agent may add ids within a range; it must not renumber.

| Id | Severity | Condition |
| --- | --- | --- |
| AL0101 | Error | `[Pattern]`/`[Trivia]` member has no `[Token]` regex method, or has more than one |
| AL0102 | Error | `[Token]` method points at a literal, keyword or external member |
| AL0103 | Error | `[Token<T>]` uses a different enum than `[Lexer<T>]` |
| AL0104 | Error | Enum member has no kind attribute, or more than one |
| AL0105 | Error | More than 512 token kinds |
| AL0106 | Error | Regex pattern does not start with `\G` |
| AL0107 | Error | Duplicate literal or keyword text in the same mode |
| AL0108 | Error | Zero or several `Keywords = true` tokens while keywords exist, or a keyword that its pattern does not match |
| AL0109 | Error | Missing `[EndOfInput]` or `[ErrorToken]` member |
| AL0110 | Warning | First-char set fell back to “any char”; suggests `First = ...` |
| AL0111 | Error | Lexer or parser is not a top-level, non-generic partial class (added in M5) |
| AL0112 | Error | `[Brackets]` names text that is no literal token (added in M5) |
| AL0113 | Error | `[External]` token without its `Lex<Name>` method (added in M5) |
| AL0201 | Error | Unsupported expression in a rule body (with the offending syntax) |
| AL0202 | Error | Rule property is not `static`, not expression-bodied, or not of type `Rule` |
| AL0203 | Error | `External(...)` rule without a matching hand-written `Parse<Name>` method, or the reverse |
| AL0204 | Error | Bitwise OR of two token kinds, e.g. `Token(A \| B)` (added in M5) |
| AL0205 | Error | Parser's `Grammar<T>` and its lexer's `[Lexer<T>]` use different token enums (added in M5) |
| AL0301 | Error | Reference to an unknown rule or token |
| AL0302 | Warning | Unreachable rule |
| AL0303 | Error | Indirect left recursion (suggests `Pratt`) |
| AL0304 | Error | LL(1) conflict: rule, branches and overlapping tokens (suggests `Try`) |
| AL0305 | Error | Nullable body inside `Many`/`OneOrMore` (would loop forever) |
| AL0306 | Error | Pratt operator conflicts (token both prefix and primary start, duplicate infix) |
| AL0307 | Error | Same label with incompatible types in one rule |
| AL0308 | Error | Left recursion that cannot be rewritten (added in M3) |
| AL0309 | Error | Label that cannot be a typed-wrapper property: not a C# identifier, or a wrapper member such as `Kind` (added in M8) |
| AL0310 | Error | Rule or `Node(...)` name starting with `_`, which is kept for the generated Pratt node kinds such as `_Expr_Binary` (added after M8) |
| AL04xx | Error | External DSL syntax errors (one id per distinct error) |
| AL1001 | Error | Unrecognised characters (one per run) |
| AL1002 | Error | Expected X, found Y |
| AL1003 | Error | Unexpected token (single-token deletion) |
| AL1004 | Error | Unterminated construct reported by an `[External]` token |

## 15. Milestones and acceptance criteria

Build inside-out. Each milestone ends with green tests and is usable on its own; do not start a milestone before the previous one’s criteria pass.

| # | Deliverable | Done when |
| --- | --- | --- |
| M1 | Solution skeleton, `Alegria.Runtime` core types (section 4), attributes, `Rule` DSL types | Builds on .NET 8; a hand-written Calc lexer and parser using only `ParserBase` parse the Calc samples to a lossless tree; the `using TokenAttribute = ...<CalcToken>` alias is confirmed to compile (if not, document the fallback `[Token<CalcToken>(...)]`) |
| M2 | Grammar IR, runtime lowering from `Rule` objects, interpreter (section 12) | Interpreter parses Calc and Json samples with output identical to M1’s hand-written Calc parser |
| M3 | Analysis passes (section 7) and AL03xx diagnostics | Unit tests cover each analysis pass on small grammars, including every AL03xx id with a positive and a negative case |
| M4 | Lexer benchmark spike | BenchmarkDotNet compares (a) one alternation regex with group checks, (b) first-char switch + per-token `ValueMatch`, on a 1 MB MiniC-like input. Result recorded in `docs/benchmarks.md`; (b) is the default unless (a) is clearly faster |
| M5 | Source generator: front-end for the internal DSL, lexer emission (section 8), AL01xx/AL02xx | Generated Calc and Json lexers produce token buffers identical to the interpreter’s; generator tests verify incremental caching (second run with unrelated edit hits the cache) |
| M6 | Parser emission (section 9) and tree builder | Generated Calc, Json parsers pass differential tests against the interpreter; snapshot tests of generated source are reviewed and checked in |
| M7 | Error recovery (section 10) in runtime, interpreter and generator | MiniC sample with a corpus of at least 50 broken inputs: all invariants hold, diagnostics snapshots reviewed, generated and interpreted output identical |
| M8 | Typed wrappers, visitor, walker, rewriter (section 11) | Calc evaluator implemented as a visitor in the sample; rewriter test proves unchanged subtrees are shared |
| M9 | Packaging (first release 0.1.0-preview) | The single NuGet package `Alegria` builds with `dotnet pack`; a fresh console project that references only the local package builds and runs (`scripts/test-package.sh`); CI builds, tests and packs; `docs/publishing.md` walks through the first publish. `ProjectReference` keeps working next to `PackageReference`. |
| M10 | Grammar-file front end: external DSL, `eject`, `dotnet alegria` tool (section 13) | Calc, Json, MiniC written as `.grammar` produce the same IR as their C# versions; `eject` output compiles and round-trips. Was M9 before packaging moved ahead of it, so users can try the C# DSL first. |
| M11 (optional) | Pull-based event reader over `EventBuffer` | A forward-only reader in the style of `Utf8JsonReader`/`XmlReader` (`Read()`, `Kind`, `NodeKind`/`TokenKind`, `Depth`, `Text`, `Skip()` past the current node) replays the event stream without building a tree, resolving `Precede` forward-parents on the fly. Json sample: a reader-based value extractor gives the same results as the tree-based one; broken inputs surface error events in order; a benchmark shows the reader allocates less than tree building. Not required by any other milestone; can be done any time after M6 |

**Possible later front ends (undecided).** The IR is the only thing the back-ends see, so other grammar notations could be added as import-only front ends that lower into it, for example EBNF or ABNF (RFC 5234), to reuse existing language definitions. None is planned; if one is wanted it comes after the grammar-file front end, whose language is ours to design.

## 16. Testing strategy

| Kind | What it covers | Tooling |
| --- | --- | --- |
| Unit | Runtime types, analysis passes, regex-subset first-char parser, recovery primitives | xUnit |
| Generator | Diagnostics on bad grammars, emitted source, incremental cache hits | `CSharpGeneratorDriver`, snapshot files (Verify) |
| Snapshot | Tree dumps and diagnostics for every sample input, valid and broken | Verify, checked-in `.verified.txt` |
| Differential | Generated vs interpreted: tokens, events, diagnostics identical | Shared harness over all sample inputs |
| Invariants | Termination, all tokens consumed, lossless round-trip, diagnostics for every Error/Missing | Property tests over random mutations of sample inputs (delete, insert, swap tokens) |
| Fuzz | Random byte and token sequences never throw or hang | Property tests with a per-input timeout |
| Performance | Lexer and parser throughput, allocations per token | BenchmarkDotNet with `MemoryDiagnoser`; zero allocations in lexing except the token arrays |

Every bug fix adds a failing sample input first. Snapshot changes are part of code review, never auto-accepted.

## 17. Rules for the implementing agent, and deferred work

**Rules**

1. Treat the decisions in section 1 as fixed. If one blocks you, stop and ask rather than work around it.
2. Generator code: `IIncrementalGenerator` only, `ForAttributeWithMetadataName` for discovery, all pipeline values equatable (`EquatableArray<T>`, records, no `ISymbol`, `SyntaxNode` or `Location` stored in the IR). netstandard2.0 APIs only.
3. Never emit `[GeneratedRegex]` from the generator. Never use `RegexOptions.NonBacktracking` or capture groups in lexer paths.
4. Generated code: no allocations per token, no LINQ, no non-static lambdas, no reflection, no `goto`; nullable enabled; `// <auto-generated/>` header; deterministic output (stable ordering, invariant culture).
5. Runtime: no exceptions for bad input; `ArgumentException` only for API misuse. Public API documented with XML comments.
6. Keep the interpreter and generator in lockstep: any change to lowering, decisions or recovery lands in both, with a differential test.
7. Do not add features outside this document (semantic actions, LR parsing, incremental reparse) without asking.

**Deferred work, designed for but not built in v1**

- **Incremental reparsing (D7)**: relex the edited region from the nearest token boundary using the recorded mode, then reparse the smallest enclosing node whose token boundaries are unchanged by calling its rule method directly, and splice the new green node in. Requires nothing beyond the width-only green tree, per-token modes and independently callable rules.
- **Own DFA lexer back-end**: compile all token patterns into one DFA inside the generator, reusing the regex-subset parser. Gives single-pass maximal munch with the token kind on the accepting state. Plugs in behind `ILexerEmitter`.
- **Self-hosted external DSL** once a netstandard2.0-compatible runtime subset exists.

## 18. References

- [rust-analyzer syntax architecture](https://github.com/rust-lang/rust-analyzer/blob/master/docs/book/src/contributing/syntax.md) and [rowan](https://github.com/rust-analyzer/rowan): event-based parsing, `Precede`, green/red trees.
- [Roslyn overview](https://github.com/dotnet/roslyn/blob/main/docs/wiki/Roslyn-Overview.md): missing and skipped tokens, trivia model.
- [Incremental generators](https://github.com/dotnet/roslyn/blob/main/docs/features/incremental-generators.md) and its [cookbook](https://github.com/dotnet/roslyn/blob/main/docs/features/incremental-generators.cookbook.md): pipeline and caching rules.
- [Logos](https://github.com/maciejhirsz/logos): enum-attribute lexer DSL and the future DFA back-end.
- [ANTLR 4](https://github.com/antlr/antlr4): single-token insertion/deletion recovery.
- [Superpower](https://github.com/datalust/superpower), [Parlot](https://github.com/sebastienros/parlot), [Pidgin](https://github.com/benjamin-hodgson/Pidgin): C# baselines for benchmarks.
