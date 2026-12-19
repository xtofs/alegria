using System.Linq;
using Microsoft.CodeAnalysis;

namespace Alegria.Generator;

/// <summary>
/// The Alegria source generator (section 7, rule 2 of section 17): discovers lexers and parsers
/// with <c>ForAttributeWithMetadataName</c>, builds equatable models, reports AL01xx to AL03xx
/// diagnostics and emits the lexer (M5), the rule table and the parser (M6), and the typed wrappers, visitor,
/// walker and rewriter (M8).
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class ParserGenerator : IIncrementalGenerator
{
    /// <summary>Tracking names of the pipeline steps, for incremental-caching tests.</summary>
    public const string LexerStep = "Alegria.Lexer";

    /// <summary>Tracking name of the parser step.</summary>
    public const string ParserStep = "Alegria.Parser";

    /// <inheritdoc/>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IncrementalValuesProvider<LexerTarget> lexers = context.SyntaxProvider.ForAttributeWithMetadataName(
                "Alegria.LexerAttribute`1",
                static (node, _) => node is Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax,
                static (ctx, ct) => LexerFrontEnd.Build((INamedTypeSymbol)ctx.TargetSymbol, ct))
            .WithTrackingName(LexerStep);

        context.RegisterSourceOutput(lexers, static (spc, lexer) =>
        {
            foreach (DiagnosticInfo d in lexer.Diagnostics)
                spc.ReportDiagnostic(d.ToDiagnostic());
            if (lexer.Model == null || lexer.HasErrors || lexer.DeclaresLex) return;
            spc.AddSource(HintName(lexer.Namespace, lexer.ClassName, "Lexer"), RegexLexerEmitter.Instance.Emit(lexer));
        });

        IncrementalValuesProvider<ParserTarget> parsers = context.SyntaxProvider.ForAttributeWithMetadataName(
                "Alegria.ParserAttribute`1",
                static (node, _) => node is Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax,
                static (ctx, ct) => ParserFrontEnd.Build((INamedTypeSymbol)ctx.TargetSymbol, ctx.SemanticModel.Compilation, ct))
            .WithTrackingName(ParserStep);

        context.RegisterSourceOutput(parsers, static (spc, parser) =>
        {
            foreach (DiagnosticInfo d in parser.Diagnostics)
                spc.ReportDiagnostic(d.ToDiagnostic());
            bool shapeErrors = parser.Diagnostics.Any(d => d.Severity == Grammar.GrammarSeverity.Error && d.Id.StartsWith("AL02"));
            if (parser.RuleSources.Count > 0 && !shapeErrors)
                spc.AddSource(HintName(parser.Namespace, parser.ClassName, "Rules"), RuleTableEmitter.Emit(parser));
            if (parser.Model != null && !parser.HasErrors)
            {
                var analysis = new Grammar.GrammarAnalysis(parser.Model);
                if (!analysis.HasErrors)
                {
                    spc.AddSource(HintName(parser.Namespace, parser.ClassName, "Parser"), ParserEmitter.Emit(parser, analysis));
                    spc.AddSource(HintName(parser.Namespace, parser.ClassName, "Syntax"), SyntaxEmitter.Emit(parser, analysis));
                }
            }
        });
    }

    private static string HintName(string ns, string name, string part) =>
        (ns.Length == 0 ? name : ns + "." + name) + "." + part + ".g.cs";
}
