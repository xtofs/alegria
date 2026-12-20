# Alegria

Alegria is a parser generator for C#. You describe a language in C#: an enum of tokens, a few
regular expressions, and one property per grammar rule. At build time a Roslyn source generator turns
that description into a lexer, a recursive descent parser, and a typed syntax tree with visitor
base classes. It targets .NET 8 and C# 12.

```text
let x = 1 + 2;          source text
        │  generated lexer
        ▼
   TokenBuffer          every character belongs to some token or to trivia
        │  generated parser
        ▼
   SyntaxTree           lossless: all whitespace, comments and error nodes are in it
        │  generated visitor / walker / rewriter
        ▼
   your code            evaluate, outline, convert, lint, format ...
```

> **Status: experimental (0.x).** The C# grammar layer described here works and is tested, but
> the API may still change between releases, so the package is published as a prerelease
> (`0.1.0-preview.1`). A separate `.grammar` file syntax is planned
> ([below](#grammar-files-planned)).

## How it differs from a combinator library

Libraries such as Parlot, Sprache or Superpower build the parser at run time out of delegates. Alegria
keeps the same grammar-as-code feel, but the code you write is only a *description*.

| | Combinator library | Alegria |
| --- | --- | --- |
| Parser | Objects and closures built at start-up | One plain C# method per rule, generated at build time |
| Debugging | Stack traces full of combinator frames | Stack traces and breakpoints follow your grammar rules; generated files are readable (`obj/Generated`) |
| Grammar mistakes | Found when the input fails | Compile-time diagnostics: ambiguity, unreachable rules and more (`AL03xx`) |
| Bad input | Often a single failure | A full tree plus diagnostics, every time; error recovery resynchronises at points you choose |
| Result | Whatever your actions return | Always the same lossless tree; build other shapes by transforming it |
| Lexing | Usually fused with parsing | A separate phase: the parser only sees tokens |

Nothing in a grammar runs code. There are no semantic actions: the parser produces the tree, and
you walk the tree.

## Installing

**From NuGet** (once the first preview is published; see [docs/publishing.md](docs/publishing.md)):

```bash
dotnet add package Alegria --prerelease
```

One package is enough: it contains the runtime library and the source generator. Your project needs
.NET 8 or later and C# 12. To read and debug the generated code, add these two lines to your
`.csproj`; the files appear in `obj/Generated`:

```xml
<EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>
<CompilerGeneratedFilesOutputPath>$(BaseIntermediateOutputPath)Generated</CompilerGeneratedFilesOutputPath>
```

**From source**, by referencing the projects of a clone of this repository: the runtime as a normal
reference and the generator as an analyzer. This gives exactly the same thing as the package, and is
how the samples work, so you can step into Alegria's own code:

```xml
<ItemGroup>
  <ProjectReference Include="path/to/alegria/src/Alegria.Runtime/Alegria.Runtime.csproj" />
  <ProjectReference Include="path/to/alegria/src/Alegria.Generator/Alegria.Generator.csproj"
                    OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
</ItemGroup>
```

To try a locally built package without publishing anything, run `scripts/test-package.sh`: it packs
Alegria and builds a brand-new project from the result.

Build and test the repository itself with:

```bash
dotnet build Alegria.slnx
```

```bash
dotnet test --project tests/Alegria.Tests
```

## Your first grammar

The example is a tiny calculator language:

```text
let x = 2 * (3 + 4);
print x - 1;
```

A grammar is two declarations: a lexer and a parser. They are in the
[Calc sample](samples/Calc); the version below is trimmed from it.

### 1. Tokens

Token kinds are an enum. The attribute on each member says how the lexer recognises it:

```csharp
using System.Text.RegularExpressions;
using Alegria;
using TokenAttribute = Alegria.TokenAttribute<Sums.SumToken>;

namespace Sums;

public enum SumToken : ushort
{
    [Literal("+")] Plus, [Literal("-")] Minus, [Literal("*")] Star,
    [Literal("(")] LParen, [Literal(")")] RParen,
    [Literal("=")] Assign, [Literal(";")] Semi,
    [Keyword("let")] Let, [Keyword("print")] Print,
    [Pattern] Number,
    [Pattern(Keywords = true)] Ident,
    [Trivia] Whitespace,
    [EndOfInput] EndOfInput,
    [ErrorToken] Error,
}
```

- `Literal` is a fixed piece of text, `Keyword` is a literal that must not be followed by an identifier
  character, and `Pattern` is a token matched by a regular expression (below).
- `Keywords = true` on `Ident` means that `let` and `print` are cut out of the identifiers.
- `Trivia` tokens (whitespace, comments) are kept in the tree but invisible to the parser.
- `EndOfInput` and `ErrorToken` are required. The lexer never fails: characters it cannot
  match become `Error` tokens, and lexing goes on.

### 2. The lexer

Patterns are ordinary `[GeneratedRegex]` methods in a partial class. Start each pattern with `\G`
so it matches exactly where the lexer is. The generator adds the dispatch around them:

```csharp
[Lexer<SumToken>]
public partial class SumLexer
{
    [Token(SumToken.Number)]     [GeneratedRegex(@"\G\d+(?:\.\d+)?")] private static partial Regex Number();
    [Token(SumToken.Ident)]      [GeneratedRegex(@"\G[a-zA-Z_]\w*")]  private static partial Regex Ident();
    [Token(SumToken.Whitespace)] [GeneratedRegex(@"\G\s+")]           private static partial Regex Space();
}
```

### 3. The rules

A parser is a partial class with one `static Rule` property per grammar rule. Wrap each body in
`Define(() => ...)`, which lets rules refer to each other, even recursively:

```csharp
using Alegria;
using static Sums.SumToken;

namespace Sums;

[Parser<SumLexer>]
public partial class SumParser : Grammar<SumToken>
{
    static Rule Program   => Define(() => Many(Statement) + EndOfInput);
    static Rule Statement => Define(() => Hidden(LetStmt | PrintStmt).Label("statement").SyncAt(Semi));
    static Rule LetStmt   => Define(() => Token(Let) + Token(Ident, "Name") + Token(Assign) + Expr.As("Value") + Token(Semi));
    static Rule PrintStmt => Define(() => Token(Print) + Expr.As("Value") + Token(Semi));

    static Rule Expr => Define(() => Pratt(
        primary: Token(Number) | Token(Ident) | Node("ParenExpr", Token(LParen) + Expr + Token(RParen)),
        Prefix(Minus, power: 30),
        InfixLeft(power: 20, Star),
        InfixLeft(power: 10, Plus, Minus)).Label("expression"));
}
```

What each piece does:

| Construct | Meaning |
| --- | --- |
| `a + b` | `a` then `b` |
| `a \| b` | `a` or `b`; the parser decides with one token of lookahead (unclear grammars are a compile-time error) |
| `Many(x)` | zero or more `x` (see also `OneOrMore`, `Optional`, `SeparatedBy`) |
| `Token(Ident, "Name")` | a token, given the property name `Name` on the typed node |
| `rule.As("Value")` | a child rule, given the property name `Value` |
| `.Label("statement")` | the word used in "expected statement" messages |
| `.SyncAt(Semi)` | recovery: after an error inside, skip ahead to the next `;` and carry on |
| `Hidden(...)` | no node of its own; the alternatives appear directly in the parent |
| `Node("ParenExpr", ...)` | an inline node with the given name |
| `Pratt(...)` | an operator-precedence expression: primary parts, prefix operators, and infix operators by `power` (higher binds tighter) |

Each rule that is not hidden becomes a node kind and a typed class: `LetStmt` becomes
`LetStmtSyntax` with `Name` and `Value` properties. Write left-recursive rules as written; the
generator rewrites them.

Everything is checked as you build. For example, an alternative that can never be chosen, a rule that
nothing refers to, or a `Many` around something that can match nothing is reported as a compiler
diagnostic on your grammar line, not found later by a failing test.

## Parsing text

The build adds `Pipeline` (and `Parse`) to your parser class. A **pipeline** holds the stages for one
input, *read source, lex, parse*. Nothing runs until you ask for a stage, a stage runs the ones before it, and
no stage runs twice:

```csharp
using Alegria;
using Sums;

ParsePipeline pipeline = SumParser.Pipeline("let x = 1 +; print x * 2;");

SyntaxTree tree = pipeline.Tree;          // lexes, then parses
TokenBuffer tokens = pipeline.Tokens;     // already done: no second lexing
```

`Pipeline` also takes a `SourceInput`, so the text can come from a file or a reader:

```csharp
var fromFile  = SumParser.Pipeline(SourceInput.FromFile("program.sum"));
var fromStdin = SumParser.Pipeline(SourceInput.FromReader(Console.In));
```

If you only want the tree, `SumParser.Parse(text)` returns it directly. Reading `pipeline.Tokens`
alone lexes without parsing, which is how the samples implement their `--tokens` mode.
`pipeline.Events` is the parser's raw output, before it is turned into a tree. In the debugger,
`pipeline.Stages` tells you what has run so far.

## Diagnostics

Parsing never throws on bad input. Problems are collected as diagnostics and the tree is built
anyway, with a *missing* token or an *error* node where something was wrong:

```csharp
foreach (Diagnostic d in pipeline.Diagnostics)
{
    Console.WriteLine(pipeline.Format(d));
}
```

For the input above this prints:

```text
(1,12): error AL1002: expected expression, found ';'
```

`Format` produces `name(line,column): severity id: message`, the shape editors and CI systems
already understand. The name is the file for `FromFile`. A diagnostic itself carries `Id`, `Severity`,
`Span` and `Message` if you want to build your own output. `pipeline.Diagnostics` includes the lexer's
diagnostics, and `pipeline.Tokens.Diagnostics` has only those.

To see the tree, including the damage:

```csharp
tree.WriteTo(Console.Out);          // or tree.ToDisplayString() for a string
```

```text
Program [0..19)
├─ LetStmt [0..9)
│  ├─ Let [0..3) "let"
│  ├─ Ident [4..5) "x"  trivia: Whitespace "␠"
│  ├─ Assign [6..7) "="  trivia: Whitespace "␠"
│  ├─ _Expr_Primary [7..9)
│  │  └─ Number [8..9) "1"  trivia: Whitespace "␠"
│  └─ Semi [9..9) missing
...
```

The tree is *lossless*: `tree.Root.ToFullString()` gives back the input text exactly, trivia and
errors included. Nodes named `_Rule_Prefix`, `_Rule_Binary` and so on are the kinds the generator
makes for a `Pratt` rule `Rule`; names starting with `_` are reserved for that.

## Walking the typed tree

For every grammar the generator also emits typed wrappers (`LetStmtSyntax`, ...) and three base
classes, named after your parser: `SumSyntaxVisitor<TResult>`, `SumSyntaxWalker` and a rewriter. Override
only what you care about.

A walker visits everything and returns nothing, which suits analyses:

```csharp
class PrintCounter : SumSyntaxWalker
{
    public int Count;

    public override void VisitPrintStmt(PrintStmtSyntax node)
    {
        Count++;
        base.VisitPrintStmt(node);   // keep walking into the children
    }
}

var counter = new PrintCounter();
counter.Visit(tree.Root);
Console.WriteLine($"{counter.Count} print statement(s)");
```

A visitor returns a value for each node, which suits evaluators and converters. This one collects
the names a program declares:

```csharp
class LetLister : SumSyntaxVisitor<string>
{
    protected override string DefaultResult => "";

    public override string VisitLetStmt(LetStmtSyntax node)
    {
        Console.WriteLine($"let {node.Name.Text}");
        return node.Name.Text;
    }
}

new LetLister().Visit(tree.Root);
```

Properties are named after the `Token(..., "Name")` and `.As("Value")` calls in the grammar. On a
damaged tree a child can be absent: a missing token reports `IsMissing`, and a missing node child
is `null`. The sample evaluator handles both (`if (!node.Name.IsMissing) ...`, and its visitor
returns `NaN` for a null operand).

You can attach your own stage to the pipeline, so reading the result runs every earlier stage
as needed:

```csharp
ParsePipeline<LetLister> run = pipeline.Then(tree =>
{
    var lister = new LetLister();
    lister.Visit(tree.Root);
    return lister;
});
LetLister result = run.Result;
```

A complete evaluator is in [samples/Calc/CalcEvaluator.cs](samples/Calc/CalcEvaluator.cs).

## Running the samples

Three small languages, written to be read in this order: **Calc** (the basics), **Json** (tree to
data, and the interpreter) and **MiniC** (a bigger grammar, left recursion, error recovery).
From the repository root:

```bash
dotnet run --project samples/Calc -- samples/Calc/inputs/valid/precedence.calc --eval
```

```bash
dotnet run --project samples/Calc -- samples/Calc/inputs/broken/missing-semicolon.calc
```

```bash
dotnet run --project samples/Calc -- --ir
```

Modes: `--tree` (the default), `--tokens`, `--events`, `--ir` (the grammar as the generator sees it,
with FIRST and FOLLOW sets) and one sample-specific mode each (`--eval`, `--value`, `--outline`).
Each sample's `Program.cs` starts with a `Run` method that has every call into Alegria in it; start
reading there. [samples/README.md](samples/README.md) explains the layout. Each sample also has
launch profiles, so you can press F5 and step through the generated parser.

The Json sample can also run its grammar through the **interpreter** (`--interpret`): the same
rules, executed directly instead of generated. It produces the same events as the generated parser,
which makes it a handy cross-check.

## Where the docs live

| Document | What it covers |
| --- | --- |
| [samples/README.md](samples/README.md) | The three samples and how to run them |
| [docs/architecture.md](docs/architecture.md) | The specification: runtime, DSL, generation, recovery, typed trees, diagnostics catalogue, milestones |
| [docs/benchmarks.md](docs/benchmarks.md) | Lexer and parser performance measurements |

Diagnostic ids are listed in section 14 of the architecture document; `AL01xx` to `AL03xx` are mistakes in your lexer and grammar, reported while you build, and
`AL1xxx` are about the input being parsed.

## `.grammar` files (planned)

The C# layer above is the foundation. A later milestone adds an external `.grammar` file syntax that
lowers into the same model, so every grammar you can write in a file has a C# equivalent. The
`--ir` listing prints grammars in that syntax already; `docs/architecture.md` section 13 describes it.
It is not available as an input yet, and this guide will gain a section on it then. Importing
other notations such as EBNF or ABNF is a possible later option; nothing is decided.

## Layout

| Path | Contents |
| --- | --- |
| `src/Alegria.Runtime` | Tokens, event buffer, green/red tree, diagnostics, `ParsePipeline`, the `Rule` DSL |
| `src/Alegria.Generator` | The Roslyn source generator |
| `src/Alegria.Grammar` | The grammar model and its analysis, shared by the generator and the interpreter |
| `src/Alegria.Interpreter` | Runs a grammar directly, for tests and cross-checks |
| `src/Alegria.External`, `src/Alegria.Tool` | The `.grammar` front end and a command-line tool for grammar authors (work in progress) |
| `samples/` | Calc, Json, MiniC |
| `tests/`, `benchmarks/` | The test suite and BenchmarkDotNet suites |
