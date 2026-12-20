# Samples

Three small languages, each a console program you can run and step through. They are written to
be read: each shows how to declare a grammar, what the build generates from it, and how a program
uses the result. Read them in this order; each one adds a little to the one before.

| Sample | Language | What it shows |
| --- | --- | --- |
| [Calc](Calc) | `let x = 1 + 2; print x * 3;` | The basics: a grammar, the generated lexer and parser, the `ParsePipeline`, the tree, and an evaluator written as a visitor over the typed tree. |
| [Json](Json) | JSON (RFC 8259) | Turning a tree into data: the typed tree read into .NET values. Also the interpreter, which runs the same grammar without generated code. |
| [MiniC](MiniC) | A small C-like language | A bigger grammar with left recursion, string interpolation and error recovery, and a walker over the typed tree. |

## How each sample is laid out

| File | What is in it |
| --- | --- |
| `*Grammar.cs` / `CalcParser.cs` | The grammar: token enum, lexer declaration and rules in the internal DSL. |
| `Program.cs` | Start reading at `Run(options)`: every call into Alegria is there, one mode at a time. |
| `*CommandLine.cs` | Turns `args` into an options record with System.CommandLine. Nothing in it is about Alegria; each sample has its own copy on purpose, so a sample reads on its own. |
| `CalcEvaluator.cs`, `JsonValueReader.cs`, `MiniCOutline.cs` | The sample's own stage after the tree. |
| `inputs/valid`, `inputs/broken` | Inputs to try, including broken ones that show error recovery. |
| `obj/Generated` | What the build generated (`EmitCompilerGeneratedFiles` is on). |

## The pipeline

Every sample parses through a `ParsePipeline`, the stages ReadSource → Lex → Parse of one input:

```csharp
ParsePipeline pipeline = CalcParser.Pipeline(SourceInput.FromFile("inputs/valid/basic.calc"));

TokenBuffer tokens = pipeline.Tokens;  // reads the file and lexes it; nothing is parsed yet
SyntaxTree tree = pipeline.Tree;       // parses the tokens it already has
EventBuffer events = pipeline.Events;  // the parser's raw output, kept from the same parse

ParsePipeline<CalcEvaluator> run = pipeline.Then(tree => Evaluate(tree));  // your own stage
CalcEvaluator result = run.Result;     // runs whatever has not run yet, once
```

Nothing runs until a stage is read, and no stage runs twice. In the debugger, the pipeline shows
which stages have run (its `Stages` property) without running more.

## Running

Every sample takes an input file, `--text "<source>"`, or standard input, and a mode:

| Mode | Prints |
| --- | --- |
| `--tree` (default) | The syntax tree, with every token and all trivia |
| `--tokens` | The tokens; the parser does not run |
| `--events` | The parser's event buffer instead of the tree |
| `--ir` | The grammar as the generator saw it, with FIRST/FOLLOW sets; reads no input |
| `--eval` (Calc) | What the program prints |
| `--value` (Json) | The document read into .NET values and written back as JSON |
| `--outline` (MiniC) | The structs, functions and variables |

Diagnostics follow the output as `file(line,column): error AL1002: ...`; the exit code is 1 when
there are any. `--help` lists the options.

```bash
dotnet run --project samples/Calc -- samples/Calc/inputs/valid/precedence.calc --eval
```

```bash
dotnet run --project samples/Json -- samples/Json/inputs/valid/nested.json --value
```

```bash
dotnet run --project samples/MiniC -- samples/MiniC/inputs/broken/mixed-statements.mc --outline
```

These run from the repository root. To debug, pick a launch profile (Properties/launchSettings.json)
and press F5; the profiles run in the sample's own folder, so their paths start at `inputs/`. Exceptions are
not caught by the command-line library and stop in the debugger.

`Alegria.Tool` is a separate command-line tool for grammar authors; the samples do not use it.
