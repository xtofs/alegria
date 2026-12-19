using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Alegria.Dsl;
using Alegria.Grammar;
using IR = Alegria.Grammar;

namespace Alegria.Interpreter;

/// <summary>The IR of a grammar plus the run-time objects the interpreter needs (regex instances).</summary>
/// <param name="Model">The grammar IR.</param>
/// <param name="Regexes">Regex instances of pattern and trivia tokens, by token name.</param>
public sealed record LoweredGrammar(GrammarModel Model, IReadOnlyDictionary<string, Regex> Regexes);

/// <summary>
/// The runtime lowering of section 12: reflects over a <c>[Parser&lt;TLexer&gt;]</c> class, its
/// lexer and token enum, executes the <c>Define</c>d rule properties and converts the resulting
/// <see cref="RuleExpr"/> graphs into the same <see cref="GrammarModel"/> the generator builds.
/// </summary>
public static class RuntimeLowering
{
    /// <summary>Lowers the grammar declared by <paramref name="parserType"/>.</summary>
    /// <exception cref="ArgumentException">The type is not a well-formed DSL grammar.</exception>
    public static LoweredGrammar Lower(Type parserType)
    {
        ArgumentNullException.ThrowIfNull(parserType);
        Type tokenType = FindTokenType(parserType)
            ?? throw new ArgumentException($"{parserType.Name} does not derive from Grammar<TToken>.", nameof(parserType));
        Type lexerType = FindGenericAttributeArgument(parserType, typeof(ParserAttribute<>))
            ?? throw new ArgumentException($"{parserType.Name} has no [Parser<TLexer>] attribute.", nameof(parserType));

        var regexes = new Dictionary<string, Regex>(StringComparer.Ordinal);
        LexerModel lexer = LowerLexer(tokenType, lexerType, regexes);
        EquatableArray<RuleModel> rules = LowerRules(parserType, tokenType);
        if (rules.Count == 0)
            throw new ArgumentException($"{parserType.Name} declares no rules.", nameof(parserType));

        var model = new GrammarModel(parserType.Namespace ?? string.Empty, parserType.Name, lexer, rules, rules[0].Name);
        return new LoweredGrammar(model, regexes);
    }

    private static Type? FindTokenType(Type parserType)
    {
        for (Type? t = parserType.BaseType; t != null; t = t.BaseType)
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Grammar<>))
                return t.GetGenericArguments()[0];
        return null;
    }

    private static Type? FindGenericAttributeArgument(MemberInfo member, Type genericAttribute)
    {
        foreach (object attribute in member.GetCustomAttributes(inherit: false))
        {
            Type t = attribute.GetType();
            if (t.IsGenericType && t.GetGenericTypeDefinition() == genericAttribute)
                return t.GetGenericArguments()[0];
        }
        return null;
    }

    private static LexerModel LowerLexer(Type tokenType, Type lexerType, Dictionary<string, Regex> regexes)
    {
        // Regex methods: [Token<TToken>] on static methods of the lexer class.
        Type tokenAttributeType = typeof(TokenAttribute<>).MakeGenericType(tokenType);
        var methods = new Dictionary<string, (MethodInfo Method, string? First)>(StringComparer.Ordinal);
        foreach (MethodInfo m in lexerType.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
        {
            object? attribute = m.GetCustomAttribute(tokenAttributeType);
            if (attribute == null) continue;
            string tokenName = tokenAttributeType.GetProperty("Kind")!.GetValue(attribute)!.ToString()!;
            string? first = (string?)tokenAttributeType.GetProperty("First")!.GetValue(attribute);
            if (methods.ContainsKey(tokenName))
                throw new ArgumentException($"Token {tokenName} has more than one [Token] method (AL0101).");
            methods[tokenName] = (m, first);
        }

        var tokens = new List<TokenModel>();
        var modes = new List<string> { string.Empty };
        foreach (FieldInfo field in tokenType.GetFields(BindingFlags.Public | BindingFlags.Static).OrderBy(f => f.MetadataToken))
        {
            string name = field.Name;
            ushort value = Convert.ToUInt16(field.GetValue(null), CultureInfo.InvariantCulture);
            string mode = field.GetCustomAttribute<ModeAttribute>()?.Name ?? string.Empty;
            if (!modes.Contains(mode)) modes.Add(mode);
            string? push = field.GetCustomAttribute<PushModeAttribute>()?.Name;
            if (push != null && !modes.Contains(push)) modes.Add(push);
            bool pop = field.GetCustomAttribute<PopModeAttribute>() != null;

            var kinds = new List<(TokenKind Kind, string? Text, bool Keywords)>();
            if (field.GetCustomAttribute<LiteralAttribute>() is { } lit) kinds.Add((TokenKind.Literal, lit.Text, false));
            if (field.GetCustomAttribute<KeywordAttribute>() is { } kw) kinds.Add((TokenKind.Keyword, kw.Text, false));
            if (field.GetCustomAttribute<ContextualKeywordAttribute>() is { } ckw) kinds.Add((TokenKind.ContextualKeyword, ckw.Text, false));
            if (field.GetCustomAttribute<PatternAttribute>() is { } pat) kinds.Add((TokenKind.Pattern, null, pat.Keywords));
            if (field.GetCustomAttribute<TriviaAttribute>() != null) kinds.Add((TokenKind.Trivia, null, false));
            if (field.GetCustomAttribute<ExternalAttribute>() != null) kinds.Add((TokenKind.External, null, false));
            if (field.GetCustomAttribute<EndOfInputAttribute>() != null) kinds.Add((TokenKind.EndOfInput, null, false));
            if (field.GetCustomAttribute<ErrorTokenAttribute>() != null) kinds.Add((TokenKind.Error, null, false));
            if (kinds.Count != 1)
                throw new ArgumentException($"Token {name} needs exactly one kind attribute (AL0104).");
            var (kind, text, keywords) = kinds[0];

            string? pattern = null, regexMethod = null;
            CharSet first = CharSet.Empty;
            switch (kind)
            {
                case TokenKind.Pattern:
                case TokenKind.Trivia:
                {
                    if (!methods.TryGetValue(name, out var entry))
                        throw new ArgumentException($"Token {name} has no [Token] regex method (AL0101).");
                    var regex = (Regex)entry.Method.Invoke(null, null)!;
                    regexes[name] = regex;
                    pattern = regex.ToString();
                    regexMethod = entry.Method.Name;
                    if (!pattern.StartsWith(@"\G", StringComparison.Ordinal))
                        throw new ArgumentException($"The pattern of token {name} must start with \\G (AL0106).");
                    // Same rule as the generator: the First override, else the regex subset; case-insensitive
                    // patterns widen to any character.
                    first = entry.First != null ? FirstChars.Compute("[" + entry.First + "]").Set
                        : (regex.Options & RegexOptions.IgnoreCase) != 0 ? CharSet.Any
                        : FirstChars.Compute(pattern).Set;
                    break;
                }
                case TokenKind.Literal:
                    if (string.IsNullOrEmpty(text)) throw new ArgumentException($"Literal token {name} has no text.");
                    first = CharSet.Of(text![0]);
                    break;
                case TokenKind.External:
                    first = CharSet.Any;
                    break;
            }
            tokens.Add(new TokenModel(name, value, kind, text, pattern, regexMethod, mode, first, keywords, push, pop, SourceLocation.None));
        }

        foreach (string method in methods.Keys)
            if (!tokens.Any(t => t.Name == method && t.Kind is TokenKind.Pattern or TokenKind.Trivia))
                throw new ArgumentException($"[Token] method for {method} points at a token that is not [Pattern] or [Trivia] (AL0102).");

        var brackets = new List<BracketModel>();
        foreach (BracketsAttribute b in lexerType.GetCustomAttributes<BracketsAttribute>())
        {
            string open = tokens.FirstOrDefault(t => t.Kind == TokenKind.Literal && t.Text == b.Open)?.Name
                ?? throw new ArgumentException($"[Brackets] names '{b.Open}', which is no literal token.");
            string close = tokens.FirstOrDefault(t => t.Kind == TokenKind.Literal && t.Text == b.Close)?.Name
                ?? throw new ArgumentException($"[Brackets] names '{b.Close}', which is no literal token.");
            brackets.Add(new BracketModel(open, close));
        }

        return new LexerModel(tokenType.Name, lexerType.Name, tokens.ToEquatableArray(), modes.ToEquatableArray(), brackets.ToEquatableArray());
    }

    /// <summary>Name of the nested rule table the generator emits (M5), which makes <c>Define</c> optional.</summary>
    public const string GeneratedRuleTable = "__AlegriaRules";

    private static EquatableArray<RuleModel> LowerRules(Type parserType, Type tokenType)
    {
        Type ruleType = typeof(Grammar<>.Rule).MakeGenericType(tokenType);
        var rules = new List<RuleModel>();
        // With the generator, rules are read from its nested table: the same bodies, each wrapped
        // in Define so references stay lazy and named. Without it, the rules must use Define.
        Type rulesType = parserType.GetNestedType(GeneratedRuleTable, BindingFlags.NonPublic) ?? parserType;
        foreach (PropertyInfo property in rulesType
                     .GetProperties(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                     .Where(p => p.PropertyType == ruleType)
                     .OrderBy(p => p.MetadataToken))
        {
            object rule = property.GetValue(null)
                ?? throw new ArgumentException($"Rule {property.Name} returned null.");
            var expr = (RuleExpr)ruleType.GetProperty("Expr")!.GetValue(rule)!;
            if (expr is not DefineExpr define || define.Name != property.Name)
                throw new ArgumentException(
                    $"Rule {property.Name} must be written as 'static Rule {property.Name} => Define(() => ...);' " +
                    "for the interpreter, or the project must reference the Alegria generator, which makes Define optional.");
            rules.Add(LowerRule(define));
        }
        return rules.ToEquatableArray();
    }

    private static RuleModel LowerRule(DefineExpr define)
    {
        RuleExpr body = define.BuildBody();
        RuleFlags flags = RuleFlags.None;
        string? label = null;
        var sync = new List<string>();
        while (true)
        {
            switch (body)
            {
                case HiddenExpr h: flags |= RuleFlags.Hidden; body = h.Body; continue;
                case LabelExpr l: label ??= l.Label; body = l.Body; continue;
                case SyncAtExpr s: sync.AddRange(s.Tokens.Select(t => t.Name)); body = s.Body; continue;
            }
            break;
        }
        return new RuleModel(define.Name, Lower(body, define.Name), flags, label, sync.ToEquatableArray(), SourceLocation.None);
    }

    private static Expr Lower(RuleExpr e, string rule)
    {
        SourceLocation loc = SourceLocation.None;
        return e switch
        {
            DefineExpr d => new RuleRef(d.Name, loc),
            TokenExpr t => new TokenRef(t.Name, loc),
            SeqExpr s => new Seq(s.Items.Select(i => Lower(i, rule)).ToEquatableArray(), loc),
            ChoiceExpr c => new Choice(c.Alternatives.Select(a => Lower(a, rule)).ToEquatableArray(), loc),
            RepeatExpr r => new Repeat(Lower(r.Body, rule), r.Minimum, loc),
            OptionalExpr o => new IR.Optional(Lower(o.Body, rule), loc),
            SeparatedExpr s => new Separated(Lower(s.Element, rule), Lower(s.Separator, rule), s.AllowTrailing, loc),
            AsExpr a => new Labeled(Lower(a.Body, rule), a.Name, loc),
            TryExpr t => new Try(Lower(t.Body, rule), loc),
            Dsl.PredicateExpr p => new Predicate(Lower(p.Body, rule), p.Negated, loc),
            ContextualExpr c => new Contextual(c.Text, loc),
            PrattExpr p => new Pratt(Lower(p.Primary, rule),
                p.Operators.Select(op => new IR.PrattOperator((IR.PrattOperatorKind)(int)op.Kind, op.Power,
                    op.Tokens.Select(t => t.Name).ToEquatableArray())).ToEquatableArray(), loc),
            InlineNodeExpr n => new InlineNode(n.Kind, Lower(n.Body, rule), loc),
            EndOfInputExpr => new IR.EndOfInput(loc),
            ExternalExpr x => new IR.External(x.First.Select(t => t.Name).ToEquatableArray(), loc),
            HiddenExpr or LabelExpr or SyncAtExpr => throw new ArgumentException(
                $"Rule {rule}: Hidden, Label and SyncAt apply to a whole rule body, not to a part of it (AL0201)."),
            _ => throw new ArgumentException($"Rule {rule}: unsupported construct {e.GetType().Name} (AL0201)."),
        };
    }
}
