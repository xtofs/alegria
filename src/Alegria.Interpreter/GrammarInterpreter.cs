using System.IO;
using System;
using Alegria.Grammar;

namespace Alegria.Interpreter;

/// <summary>
/// Runs a DSL grammar without code generation (section 12): for tests, a grammar REPL and
/// differential testing against generated parsers. Not a production path.
/// </summary>
/// <example>
/// <code>
/// var calc = GrammarInterpreter.Create&lt;CalcParser&gt;();
/// SyntaxTree tree = calc.Parse("print 1 + 2;");
/// </code>
/// </example>
public sealed class GrammarInterpreter
{
    private readonly InterpretedLexer _lexer;
    private readonly CompiledGrammar _compiled;
    private GrammarListing? _grammarListing;

    private GrammarInterpreter(LoweredGrammar lowered)
    {
        Model = lowered.Model;
        Analysis = new GrammarAnalysis(lowered.Model);
        if (Analysis.HasErrors)
            throw new GrammarException(Model.ParserName, Analysis.Diagnostics);
        _compiled = new CompiledGrammar(Analysis);
        _lexer = new InterpretedLexer(lowered.Model.Lexer, lowered.Regexes);
    }

    /// <summary>Creates an interpreter for the grammar declared by <typeparamref name="TParser"/>.</summary>
    /// <exception cref="GrammarException">The grammar analysis found errors.</exception>
    public static GrammarInterpreter Create<TParser>() => Create(typeof(TParser));

    /// <summary>Creates an interpreter for the grammar declared by <paramref name="parserType"/>.</summary>
    public static GrammarInterpreter Create(Type parserType) => new(RuntimeLowering.Lower(parserType));

    /// <summary>The grammar IR.</summary>
    public GrammarModel Model { get; }

    /// <summary>The analysis of the grammar.</summary>
    public GrammarAnalysis Analysis { get; }

    /// <summary>Warnings of the grammar analysis (a grammar with errors is never created).</summary>
    public System.Collections.Generic.IReadOnlyList<GrammarDiagnostic> Diagnostics => Analysis.Diagnostics;

    /// <summary>The grammar IR as a <c>.grammar</c> listing (what <c>--ir</c> prints).</summary>
    public GrammarListing GrammarListing => _grammarListing ??= new GrammarListing(GrammarPrinter.Print(Analysis));

    /// <summary>Kind names and display names of the grammar.</summary>
    public GrammarInfo Info => _compiled.Info;

    /// <summary>A lazy ReadSource → Lex → Parse pipeline, like the one a generated parser's <c>Pipeline</c> returns.</summary>
    public ParsePipeline Pipeline(SourceInput input) => new(input, Lex, Parse, Info);

    /// <summary>Lexes <paramref name="source"/>.</summary>
    public TokenBuffer Lex(string source) => _lexer.Lex(source ?? throw new ArgumentNullException(nameof(source)));

    /// <summary>Lexes and parses <paramref name="source"/>.</summary>
    public SyntaxTree Parse(string source) => Parse(Lex(source), out _);

    /// <summary>Parses <paramref name="tokens"/>; also returns the event log.</summary>
    public SyntaxTree Parse(TokenBuffer tokens, out EventBuffer events)
    {
        var parser = new InterpretedParser(tokens, _compiled);
        SyntaxTree tree = parser.Run();
        events = parser.Events;
        return tree;
    }
}
