using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace Alegria;

/// <summary>Where a pipeline's source text comes from: a name for messages and a way to read the text.</summary>
/// <remarks>The text is read once, when the pipeline first needs it.</remarks>
public sealed class SourceInput
{
    private readonly Func<string> _read;

    /// <summary>Creates an input named <paramref name="name"/> whose text <paramref name="read"/> returns.</summary>
    public SourceInput(string name, Func<string> read)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        _read = read ?? throw new ArgumentNullException(nameof(read));
    }

    /// <summary>The name diagnostics are reported under: a file path, <c>&lt;text&gt;</c> or <c>&lt;stdin&gt;</c>.</summary>
    public string Name { get; }

    /// <summary>Reads the text.</summary>
    public string Read() => _read() ?? throw new InvalidOperationException($"reading {Name} returned null");

    /// <summary>Source text given in code or on the command line.</summary>
    public static SourceInput FromText(string text, string name = "<text>")
    {
        ArgumentNullException.ThrowIfNull(text);
        return new SourceInput(name, () => text);
    }

    /// <summary>The contents of a file, read when first needed.</summary>
    public static SourceInput FromFile(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return new SourceInput(path, () => File.ReadAllText(path));
    }

    /// <summary>Everything <paramref name="reader"/> returns, read when first needed.</summary>
    public static SourceInput FromReader(TextReader reader, string name = "<stdin>")
    {
        ArgumentNullException.ThrowIfNull(reader);
        return new SourceInput(name, reader.ReadToEnd);
    }

    /// <inheritdoc/>
    public override string ToString() => Name;
}

/// <summary>Parses a token buffer and also returns the parser's event buffer; generated parsers have this method.</summary>
public delegate SyntaxTree ParseTokens(TokenBuffer tokens, out EventBuffer events);

/// <summary>
/// The stages ReadSource → Lex → Parse of one input, as lazy properties. Reading a stage runs the
/// stages before it once and keeps every result, so asking for <see cref="Tokens"/> after
/// <see cref="Tree"/> does not lex again. Generated parsers create one with
/// <c>CalcParser.Pipeline(SourceInput.FromFile(path))</c>; add your own stage with <see cref="Then{TResult}"/>.
/// </summary>
/// <remarks>
/// Not thread-safe. A stage that throws (a missing file, say) throws again the next time it is read.
/// In the debugger, <see cref="Stages"/> shows which stages have run without running more of them.
/// </remarks>
[DebuggerDisplay("{Input.Name,nq}: {Stages,nq}")]
public sealed class ParsePipeline
{
    private readonly Func<string, TokenBuffer> _lex;
    private readonly ParseTokens _parse;
    private string? _source;
    private TokenBuffer? _tokens;
    private EventBuffer? _events;
    private SyntaxTree? _tree;

    /// <summary>Creates a pipeline; nothing runs until a stage is read.</summary>
    /// <param name="input">The source to read.</param>
    /// <param name="lex">The lexer, such as <c>CalcLexer.Lex</c>.</param>
    /// <param name="parse">The parser, such as <c>CalcParser.Parse</c>.</param>
    /// <param name="info">Kind names of the grammar, such as <c>CalcParser.SyntaxInfo</c>.</param>
    public ParsePipeline(SourceInput input, Func<string, TokenBuffer> lex, ParseTokens parse, GrammarInfo info)
    {
        Input = input ?? throw new ArgumentNullException(nameof(input));
        _lex = lex ?? throw new ArgumentNullException(nameof(lex));
        _parse = parse ?? throw new ArgumentNullException(nameof(parse));
        Info = info ?? throw new ArgumentNullException(nameof(info));
    }

    /// <summary>Where the source comes from.</summary>
    public SourceInput Input { get; }

    /// <summary>Kind names of the grammar (available without running any stage).</summary>
    public GrammarInfo Info { get; }

    /// <summary>Stage 1: the source text.</summary>
    public string Source => _source ??= Input.Read();

    /// <summary>Stage 2: the tokens of <see cref="Source"/>.</summary>
    public TokenBuffer Tokens => _tokens ??= _lex(Source);

    /// <summary>Stage 3: the syntax tree parsed from <see cref="Tokens"/>.</summary>
    public SyntaxTree Tree
    {
        get
        {
            if (_tree == null)
            {
                _tree = _parse(Tokens, out EventBuffer events);
                _events = events;
            }
            return _tree;
        }
    }

    /// <summary>The parser's event buffer, a by-product of stage 3; reading it parses if needed.</summary>
    public EventBuffer Events
    {
        get
        {
            _ = Tree;
            return _events!;
        }
    }

    /// <summary>Lexer and parser diagnostics (parses if needed).</summary>
    public IReadOnlyList<Diagnostic> Diagnostics => Tree.Diagnostics;

    /// <summary>Which stages have run, such as <c>source, tokens</c>; reading it runs nothing.</summary>
    public string Stages =>
        _tree != null ? "source, tokens, tree" :
        _tokens != null ? "source, tokens" :
        _source != null ? "source" : "nothing yet";

    /// <summary>Formats <paramref name="diagnostic"/> as <c>name(line,column): severity id: message</c>.</summary>
    public string Format(Diagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        return diagnostic.Format(Input.Name, Source);
    }

    /// <summary>
    /// Adds a stage after <see cref="Tree"/>, such as an evaluator or a converter. The result is
    /// computed on first read of <see cref="ParsePipeline{TResult}.Result"/>, and the earlier stages
    /// are shared with this pipeline.
    /// </summary>
    public ParsePipeline<TResult> Then<TResult>(Func<SyntaxTree, TResult> transform)
    {
        ArgumentNullException.ThrowIfNull(transform);
        return new ParsePipeline<TResult>(this, () => transform(Tree));
    }
}

/// <summary>A <see cref="ParsePipeline"/> with one or more stages of your own after the tree.</summary>
/// <typeparam name="TResult">What the last stage produces.</typeparam>
[DebuggerDisplay("{Parse.Input.Name,nq}: {Stages,nq}")]
public sealed class ParsePipeline<TResult>
{
    private readonly Func<TResult> _compute;
    private bool _done;
    private TResult _result = default!;

    internal ParsePipeline(ParsePipeline parse, Func<TResult> compute)
    {
        Parse = parse;
        _compute = compute;
    }

    /// <summary>The stages up to the tree: <c>Parse.Source</c>, <c>Parse.Tokens</c>, <c>Parse.Tree</c>.</summary>
    public ParsePipeline Parse { get; }

    /// <summary>The last stage's result, computed once on first read.</summary>
    public TResult Result
    {
        get
        {
            if (!_done)
            {
                _result = _compute();
                _done = true;
            }
            return _result;
        }
    }

    /// <summary>Which stages have run; reading it runs nothing.</summary>
    public string Stages => _done ? Parse.Stages + ", result" : Parse.Stages;

    /// <summary>Adds a further stage that works on <see cref="Result"/>.</summary>
    public ParsePipeline<TNext> Then<TNext>(Func<TResult, TNext> transform)
    {
        ArgumentNullException.ThrowIfNull(transform);
        return new ParsePipeline<TNext>(Parse, () => transform(Result));
    }
}
