using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Alegria.Grammar;

namespace Alegria.Generator;

/// <summary>What the generator knows about one <c>[Lexer&lt;T&gt;]</c> class.</summary>
internal sealed record LexerTarget(
    string Namespace,
    string ClassName,
    bool DeclaresLex,
    LexerModel? Model,
    EquatableArray<DiagnosticInfo> Diagnostics)
{
    public bool HasErrors => Diagnostics.Any(d => d.Severity == GrammarSeverity.Error);
}

/// <summary>
/// Reads a lexer class and its token enum through the semantic model into a <see cref="LexerModel"/>,
/// with the AL01xx checks of section 5. Mirrors the runtime lowering exactly, so the generated
/// lexer and the interpreter agree.
/// </summary>
internal static class LexerFrontEnd
{
    public const string LexerAttribute = "Alegria.LexerAttribute<TToken>";
    private const string TokenAttribute = "Alegria.TokenAttribute<TKind>";
    private const string GeneratedRegexAttribute = "System.Text.RegularExpressions.GeneratedRegexAttribute";

    public static LexerTarget Build(INamedTypeSymbol lexer, CancellationToken ct)
    {
        var diagnostics = new List<DiagnosticInfo>();
        void Report(string id, SourceLocation loc, string message, GrammarSeverity severity = GrammarSeverity.Error) =>
            diagnostics.Add(new DiagnosticInfo(id, severity, message, loc));

        string ns = lexer.ContainingNamespace.IsGlobalNamespace ? "" : lexer.ContainingNamespace.ToDisplayString();
        bool declaresLex = lexer.GetMembers("Lex").OfType<IMethodSymbol>().Any(m => m.Parameters.Length == 1);
        CheckPartialTopLevel(lexer, diagnostics);

        INamedTypeSymbol? enumType = TokenEnumOf(lexer);
        if (enumType == null || enumType.TypeKind != TypeKind.Enum)
        {
            Report("AL0104", Locations.Of(lexer), $"The token type of lexer '{lexer.Name}' must be an enum.");
            return new LexerTarget(ns, lexer.Name, declaresLex, null, diagnostics.ToEquatableArray());
        }

        // Regex methods: [Token<T>] on static methods of the lexer class.
        var methods = new Dictionary<string, (IMethodSymbol Method, string? First, string? Pattern, int Options, SourceLocation Loc)>(StringComparer.Ordinal);
        foreach (IMethodSymbol method in lexer.GetMembers().OfType<IMethodSymbol>())
        {
            ct.ThrowIfCancellationRequested();
            AttributeData? token = method.GetAttributes().FirstOrDefault(a => a.AttributeClass?.OriginalDefinition.ToDisplayString() == TokenAttribute);
            if (token == null) continue;
            SourceLocation loc = Locations.Of(method);
            ITypeSymbol? kindType = token.AttributeClass!.TypeArguments[0];
            if (!SymbolEqualityComparer.Default.Equals(kindType, enumType))
            {
                Report("AL0103", Locations.Of(token), $"[Token<{kindType.Name}>] on '{method.Name}' uses a different enum than [Lexer<{enumType.Name}>].");
                continue;
            }
            string? tokenName = token.ConstructorArguments.Length == 1 ? FieldName(enumType, token.ConstructorArguments[0].Value) : null;
            if (tokenName == null) continue;
            string? first = token.NamedArguments.FirstOrDefault(n => n.Key == "First").Value.Value as string;
            AttributeData? regex = method.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == GeneratedRegexAttribute);
            string? pattern = regex?.ConstructorArguments.Length > 0 ? regex.ConstructorArguments[0].Value as string : null;
            int options = regex?.ConstructorArguments.Length > 1 && regex.ConstructorArguments[1].Value is int o ? o : 0;
            if (pattern == null)
            {
                Report("AL0101", loc, $"The [Token] method '{method.Name}' has no [GeneratedRegex(...)] pattern.");
                continue;
            }
            if (methods.ContainsKey(tokenName))
            {
                Report("AL0101", loc, $"Token '{tokenName}' has more than one [Token] regex method.");
                continue;
            }
            methods[tokenName] = (method, first, pattern, options, loc);
        }

        var tokens = new List<TokenModel>();
        var modes = new List<string> { "" };
        int keywordsTokens = 0;
        bool hasKeywords = false, hasEnd = false, hasError = false;
        foreach (IFieldSymbol field in enumType.GetMembers().OfType<IFieldSymbol>().Where(f => f.HasConstantValue))
        {
            ct.ThrowIfCancellationRequested();
            SourceLocation loc = Locations.Of(field);
            ulong raw = Convert.ToUInt64(field.ConstantValue, CultureInfo.InvariantCulture);
            if (raw >= TokenBitSet.Capacity)
            {
                Report("AL0105", loc, $"Token '{field.Name}' has value {raw}; token kinds must be below {TokenBitSet.Capacity}.");
                continue;
            }
            ushort value = (ushort)raw;
            string mode = StringArgument(field, "Alegria.ModeAttribute") ?? "";
            if (!modes.Contains(mode)) modes.Add(mode);
            string? push = StringArgument(field, "Alegria.PushModeAttribute");
            if (push != null && !modes.Contains(push)) modes.Add(push);
            bool pop = Has(field, "Alegria.PopModeAttribute");

            var kinds = new List<(TokenKind Kind, string? Text, bool Keywords)>();
            if (StringArgument(field, "Alegria.LiteralAttribute") is { } lit) kinds.Add((TokenKind.Literal, lit, false));
            if (StringArgument(field, "Alegria.KeywordAttribute") is { } kw) kinds.Add((TokenKind.Keyword, kw, false));
            if (StringArgument(field, "Alegria.ContextualKeywordAttribute") is { } ckw) kinds.Add((TokenKind.ContextualKeyword, ckw, false));
            if (Attribute(field, "Alegria.PatternAttribute") is { } pat)
                kinds.Add((TokenKind.Pattern, null, pat.NamedArguments.Any(n => n.Key == "Keywords" && n.Value.Value is true)));
            if (Has(field, "Alegria.TriviaAttribute")) kinds.Add((TokenKind.Trivia, null, false));
            if (Has(field, "Alegria.ExternalAttribute")) kinds.Add((TokenKind.External, null, false));
            if (Has(field, "Alegria.EndOfInputAttribute")) kinds.Add((TokenKind.EndOfInput, null, false));
            if (Has(field, "Alegria.ErrorTokenAttribute")) kinds.Add((TokenKind.Error, null, false));
            if (kinds.Count != 1)
            {
                Report("AL0104", loc, kinds.Count == 0
                    ? $"Token '{field.Name}' has no kind attribute ([Literal], [Keyword], [Pattern], [Trivia], ...)."
                    : $"Token '{field.Name}' has more than one kind attribute.");
                continue;
            }
            var (kind, text, keywords) = kinds[0];
            hasKeywords |= kind is TokenKind.Keyword or TokenKind.ContextualKeyword;
            hasEnd |= kind == TokenKind.EndOfInput;
            hasError |= kind == TokenKind.Error;
            if (keywords) keywordsTokens++;

            string? pattern = null, regexMethod = null;
            CharSet first = CharSet.Empty;
            switch (kind)
            {
                case TokenKind.Pattern:
                case TokenKind.Trivia:
                    if (!methods.TryGetValue(field.Name, out var entry))
                    {
                        Report("AL0101", loc, $"Token '{field.Name}' has no [Token] regex method.");
                        continue;
                    }
                    pattern = entry.Pattern!;
                    regexMethod = entry.Method.Name;
                    if (!pattern.StartsWith(@"\G", StringComparison.Ordinal))
                        Report("AL0106", entry.Loc, $"The pattern of token '{field.Name}' must start with \\G, so it only matches at the current position.");
                    first = FirstCharsOf(pattern, entry.First, entry.Options, out bool fellBack);
                    if (fellBack)
                        Report("AL0110", entry.Loc,
                            $"The first characters of token '{field.Name}' could not be computed from its pattern, so it is tried at every character. Add [Token(..., First = \"...\")] to speed up the lexer.",
                            GrammarSeverity.Warning);
                    break;
                case TokenKind.Literal:
                    if (string.IsNullOrEmpty(text))
                    {
                        Report("AL0104", loc, $"Literal token '{field.Name}' has no text.");
                        continue;
                    }
                    first = CharSet.Of(text![0]);
                    break;
                case TokenKind.External:
                    first = CharSet.Any;
                    IMethodSymbol? lex = lexer.GetMembers("Lex" + field.Name).OfType<IMethodSymbol>().FirstOrDefault(m =>
                        m.IsStatic && m.ReturnType.SpecialType == SpecialType.System_Boolean && m.Parameters.Length == 3 &&
                        m.Parameters[2].RefKind == RefKind.Out);
                    if (lex == null)
                        Report("AL0113", loc, $"[External] token '{field.Name}' needs 'static bool Lex{field.Name}(ReadOnlySpan<char> s, int pos, out int length)' in lexer '{lexer.Name}'.");
                    break;
            }
            tokens.Add(new TokenModel(field.Name, value, kind, text, pattern, regexMethod, mode, first, keywords, push, pop, loc));
        }

        foreach (var entry in methods)
            if (!tokens.Any(t => t.Name == entry.Key && t.Kind is TokenKind.Pattern or TokenKind.Trivia) &&
                tokens.Any(t => t.Name == entry.Key))
                Report("AL0102", entry.Value.Loc, $"The [Token] method '{entry.Value.Method.Name}' points at '{entry.Key}', which is not a [Pattern] or [Trivia] token.");

        if (!hasEnd || !hasError)
            Report("AL0109", Locations.Of(enumType), $"The token enum '{enumType.Name}' needs one [EndOfInput] and one [ErrorToken] member.");
        CheckDuplicates(tokens, diagnostics);
        CheckKeywords(tokens, hasKeywords, keywordsTokens, enumType, diagnostics);

        var brackets = new List<BracketModel>();
        foreach (AttributeData b in lexer.GetAttributes().Where(a => a.AttributeClass?.ToDisplayString() == "Alegria.BracketsAttribute"))
        {
            string? open = b.ConstructorArguments.Length == 2 ? b.ConstructorArguments[0].Value as string : null;
            string? close = b.ConstructorArguments.Length == 2 ? b.ConstructorArguments[1].Value as string : null;
            string? openName = tokens.FirstOrDefault(t => t.Kind == TokenKind.Literal && t.Text == open)?.Name;
            string? closeName = tokens.FirstOrDefault(t => t.Kind == TokenKind.Literal && t.Text == close)?.Name;
            if (openName == null || closeName == null)
                Report("AL0112", Locations.Of(b), $"[Brackets(\"{open}\", \"{close}\")] names '{(openName == null ? open : close)}', which is no literal token.");
            else
                brackets.Add(new BracketModel(openName, closeName));
        }

        var model = new LexerModel(enumType.Name, lexer.Name, tokens.ToEquatableArray(), modes.ToEquatableArray(), brackets.ToEquatableArray());
        return new LexerTarget(ns, lexer.Name, declaresLex, model, diagnostics.ToEquatableArray());
    }

    /// <summary>The enum named by the class's <c>[Lexer&lt;T&gt;]</c> attribute.</summary>
    public static INamedTypeSymbol? TokenEnumOf(INamedTypeSymbol lexer) =>
        lexer.GetAttributes().FirstOrDefault(a => a.AttributeClass?.OriginalDefinition.ToDisplayString() == LexerAttribute)
            ?.AttributeClass!.TypeArguments[0] as INamedTypeSymbol;

    /// <summary>
    /// First-character set as the runtime lowering computes it: the <c>First</c> override, else the
    /// regex-subset parser; case-insensitive patterns widen to any character.
    /// </summary>
    public static CharSet FirstCharsOf(string pattern, string? overrideSet, int options, out bool fellBack)
    {
        fellBack = false;
        if (overrideSet != null) return FirstChars.Compute("[" + overrideSet + "]").Set;
        if ((options & (int)RegexOptions.IgnoreCase) != 0) return CharSet.Any;
        FirstCharsResult result = FirstChars.Compute(pattern);
        fellBack = result.FellBack;
        return result.Set;
    }

    internal static void CheckPartialTopLevel(INamedTypeSymbol type, List<DiagnosticInfo> diagnostics)
    {
        bool partial = type.DeclaringSyntaxReferences.All(r =>
            r.GetSyntax() is TypeDeclarationSyntax t && t.Modifiers.Any(m => m.ValueText == "partial"));
        if (type.ContainingType != null || !partial || type.IsGenericType)
            diagnostics.Add(new DiagnosticInfo("AL0111", GrammarSeverity.Error,
                $"'{type.Name}' must be a top-level, non-generic partial class so the generator can add to it.", Locations.Of(type)));
    }

    private static void CheckDuplicates(List<TokenModel> tokens, List<DiagnosticInfo> diagnostics)
    {
        var seen = new HashSet<(string Mode, string Text)>();
        foreach (TokenModel t in tokens)
        {
            if (t.Text == null || t.Kind is not (TokenKind.Literal or TokenKind.Keyword or TokenKind.ContextualKeyword)) continue;
            // Literals and keywords do not compete: keywords are reclassified identifiers.
            string group = t.Kind == TokenKind.Literal ? "literal:" + t.Mode : "keyword";
            if (!seen.Add((group, t.Text)))
                diagnostics.Add(new DiagnosticInfo("AL0107", GrammarSeverity.Error,
                    $"The text '{t.Text}' of token '{t.Name}' is already used by another {(t.Kind == TokenKind.Literal ? "literal" : "keyword")}.", t.Loc));
        }
    }

    private static void CheckKeywords(List<TokenModel> tokens, bool hasKeywords, int keywordsTokens, INamedTypeSymbol enumType, List<DiagnosticInfo> diagnostics)
    {
        if (keywordsTokens > 1 || (hasKeywords && keywordsTokens == 0))
        {
            diagnostics.Add(new DiagnosticInfo("AL0108", GrammarSeverity.Error, keywordsTokens > 1
                ? $"Only one token of '{enumType.Name}' may have [Pattern(Keywords = true)]."
                : $"'{enumType.Name}' declares keywords, so one [Pattern] token needs Keywords = true (usually the identifier).",
                Locations.Of(enumType)));
            return;
        }
        TokenModel? source = tokens.FirstOrDefault(t => t.Keywords);
        if (source?.Pattern == null) return;
        Regex regex;
        try { regex = new Regex(source.Pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)); }
        catch (ArgumentException) { return; } // the regex generator reports bad patterns
        foreach (TokenModel t in tokens.Where(t => t.Kind is TokenKind.Keyword or TokenKind.ContextualKeyword))
        {
            bool matches;
            try
            {
                Match m = regex.Match(t.Text!);
                matches = m.Success && m.Index == 0 && m.Length == t.Text!.Length;
            }
            catch (RegexMatchTimeoutException) { matches = true; }
            if (!matches)
                diagnostics.Add(new DiagnosticInfo("AL0108", GrammarSeverity.Error,
                    $"Keyword '{t.Text}' ({t.Name}) is not matched by the pattern of '{source.Name}', so it can never be lexed.", t.Loc));
        }
    }

    private static string? FieldName(INamedTypeSymbol enumType, object? value)
    {
        if (value == null) return null;
        foreach (IFieldSymbol f in enumType.GetMembers().OfType<IFieldSymbol>())
            if (f.HasConstantValue && Equals(Convert.ToUInt64(f.ConstantValue, CultureInfo.InvariantCulture), Convert.ToUInt64(value, CultureInfo.InvariantCulture)))
                return f.Name;
        return null;
    }

    private static AttributeData? Attribute(ISymbol symbol, string name) =>
        symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == name);

    private static bool Has(ISymbol symbol, string name) => Attribute(symbol, name) != null;

    private static string? StringArgument(ISymbol symbol, string name) =>
        Attribute(symbol, name) is { ConstructorArguments.Length: > 0 } a ? a.ConstructorArguments[0].Value as string : null;
}
