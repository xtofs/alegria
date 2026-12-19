using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Alegria.Grammar;
using IR = Alegria.Grammar;

namespace Alegria.Generator;

/// <summary>The source text of one rule body, for the generated rule table that makes <c>Define</c> optional.</summary>
internal sealed record RuleSource(string Name, string Body);

/// <summary>What the generator knows about one <c>[Parser&lt;TLexer&gt;]</c> class.</summary>
internal sealed record ParserTarget(
    string Namespace,
    string ClassName,
    EquatableArray<string> Usings,
    EquatableArray<RuleSource> RuleSources,
    GrammarModel? Model,
    EquatableArray<DiagnosticInfo> Diagnostics,
    string TokenEnum = "",
    string Lexer = "",
    bool DeclaresConstructor = false)
{
    public bool HasErrors => Diagnostics.Any(d => d.Severity == GrammarSeverity.Error);
}

/// <summary>
/// Reads the rule properties of a parser class as syntax (through the semantic model and
/// <see cref="IOperation"/>) into the grammar IR, with the AL02xx checks of section 6, then runs
/// the grammar analysis for the AL03xx diagnostics. Builds exactly the IR the runtime lowering
/// builds from the executed DSL objects.
/// </summary>
internal static class ParserFrontEnd
{
    public const string ParserAttribute = "Alegria.ParserAttribute<TLexer>";
    private const string GrammarType = "Alegria.Grammar<TToken>";
    private const string RuleType = "Alegria.Grammar<TToken>.Rule";
    private const string OperatorType = "Alegria.Grammar<TToken>.Operator";

    public static ParserTarget Build(INamedTypeSymbol parser, Compilation compilation, CancellationToken ct)
    {
        var diagnostics = new List<DiagnosticInfo>();
        var rules = new List<RuleModel>();
        var sources = new List<RuleSource>();
        string ns = parser.ContainingNamespace.IsGlobalNamespace ? "" : parser.ContainingNamespace.ToDisplayString();
        LexerFrontEnd.CheckPartialTopLevel(parser, diagnostics);
        EquatableArray<string> usings = UsingsOf(parser);

        INamedTypeSymbol? lexer = parser.GetAttributes()
            .FirstOrDefault(a => a.AttributeClass?.OriginalDefinition.ToDisplayString() == ParserAttribute)
            ?.AttributeClass!.TypeArguments[0] as INamedTypeSymbol;
        INamedTypeSymbol? tokenEnum = GrammarTokenType(parser);
        INamedTypeSymbol? lexerEnum = lexer == null ? null : LexerFrontEnd.TokenEnumOf(lexer);
        if (tokenEnum == null)
        {
            diagnostics.Add(Error("AL0205", Locations.Of(parser), $"Parser '{parser.Name}' must derive from Grammar<TToken>."));
            return Done(null);
        }
        if (lexer == null || lexerEnum == null || !SymbolEqualityComparer.Default.Equals(tokenEnum, lexerEnum))
        {
            diagnostics.Add(Error("AL0205", Locations.Of(parser),
                $"Parser '{parser.Name}' derives from Grammar<{tokenEnum.Name}>, but its lexer '{lexer?.Name}' is declared with [Lexer<{lexerEnum?.Name}>]."));
            return Done(null);
        }

        // Lexer problems are reported by the lexer's own pipeline; here they only stop the analysis.
        LexerTarget lexerTarget = LexerFrontEnd.Build(lexer, ct);

        var converter = new Converter(parser, tokenEnum, diagnostics);
        foreach (IPropertySymbol property in parser.GetMembers().OfType<IPropertySymbol>())
        {
            ct.ThrowIfCancellationRequested();
            if (!IsRuleType(property.Type)) continue;
            if (property.DeclaringSyntaxReferences.Length == 0) continue;
            var syntax = property.DeclaringSyntaxReferences[0].GetSyntax(ct) as PropertyDeclarationSyntax;
            if (syntax == null) continue;
            if (!property.IsStatic || syntax.ExpressionBody == null)
            {
                diagnostics.Add(Error("AL0202", Locations.Of(syntax.Identifier.GetLocation()),
                    $"Rule '{property.Name}' must be a static expression-bodied property: 'static Rule {property.Name} => ...;'."));
                continue;
            }
            SemanticModel model = compilation.GetSemanticModel(syntax.SyntaxTree);
            ExpressionSyntax body = syntax.ExpressionBody.Expression;
            if (model.GetOperation(body, ct) is not IOperation operation)
                continue;
            RuleModel? rule = converter.Rule(property.Name, operation, Locations.Of(syntax.Identifier.GetLocation()));
            if (rule != null) rules.Add(rule);
            sources.Add(new RuleSource(property.Name, StripDefine(body, model).ToString()));
        }
        if (rules.Count == 0 && !diagnostics.Any(d => d.Severity == GrammarSeverity.Error))
            diagnostics.Add(Error("AL0202", Locations.Of(parser), $"Parser '{parser.Name}' declares no rules."));

        CheckExternalRules(parser, rules, diagnostics);

        GrammarModel? grammar = null;
        if (rules.Count > 0 && lexerTarget.Model != null)
        {
            grammar = new GrammarModel(ns, parser.Name, lexerTarget.Model, rules.ToEquatableArray(), rules[0].Name);
            if (!diagnostics.Any(d => d.Severity == GrammarSeverity.Error) && !lexerTarget.HasErrors)
            {
                var analysis = new GrammarAnalysis(grammar);
                foreach (GrammarDiagnostic d in analysis.Diagnostics)
                {
                    SourceLocation loc = d.Loc.IsNone && d.Rule != null
                        ? rules.FirstOrDefault(r => r.Name == d.Rule)?.Loc ?? Locations.Of(parser)
                        : d.Loc.IsNone ? Locations.Of(parser) : d.Loc;
                    diagnostics.Add(new DiagnosticInfo(d.Id, d.Severity, d.Message, loc));
                }
            }
        }
        return Done(grammar);

        ParserTarget Done(GrammarModel? model) =>
            new(ns, parser.Name, usings, sources.ToEquatableArray(), model, diagnostics.ToEquatableArray(),
                tokenEnum?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) ?? "",
                lexer?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) ?? "",
                parser.InstanceConstructors.Any(c => !c.IsImplicitlyDeclared && c.Parameters.Length == 1 &&
                                                     c.Parameters[0].Type.ToDisplayString() == "Alegria.TokenBuffer"));
    }

    private static DiagnosticInfo Error(string id, SourceLocation loc, string message) =>
        new(id, GrammarSeverity.Error, message, loc);

    private static bool IsRuleType(ITypeSymbol type) => type.OriginalDefinition.ToDisplayString() == RuleType;

    private static INamedTypeSymbol? GrammarTokenType(INamedTypeSymbol parser)
    {
        for (INamedTypeSymbol? t = parser.BaseType; t != null; t = t.BaseType)
            if (t.OriginalDefinition.ToDisplayString() == GrammarType)
                return t.TypeArguments[0] as INamedTypeSymbol;
        return null;
    }

    // AL0203: External rules and hand-written ParseX(in TokenSet) methods go together.
    private static void CheckExternalRules(INamedTypeSymbol parser, List<RuleModel> rules, List<DiagnosticInfo> diagnostics)
    {
        foreach (RuleModel rule in rules)
        {
            bool external = rule.Body is IR.External;
            IMethodSymbol? method = parser.GetMembers("Parse" + rule.Name).OfType<IMethodSymbol>()
                .FirstOrDefault(m => m.Parameters.Length == 1 && m.Parameters[0].Type.ToDisplayString() == "Alegria.TokenSet");
            if (external && method == null)
                diagnostics.Add(Error("AL0203", rule.Loc,
                    $"Rule '{rule.Name}' is External(...), so parser '{parser.Name}' must declare 'void Parse{rule.Name}(in TokenSet recovery)'."));
            else if (!external && method != null)
                diagnostics.Add(Error("AL0203", Locations.Of(method),
                    $"'Parse{rule.Name}' is hand-written, so rule '{rule.Name}' must be declared as 'External(first: ...)'."));
        }
    }

    // The using directives of the files that declare the parser, for the generated rule table.
    private static EquatableArray<string> UsingsOf(INamedTypeSymbol parser)
    {
        var usings = new List<string>();
        foreach (SyntaxReference reference in parser.DeclaringSyntaxReferences)
        {
            SyntaxNode node = reference.GetSyntax();
            foreach (SyntaxNode ancestor in node.Ancestors())
            {
                SyntaxList<UsingDirectiveSyntax> list = ancestor switch
                {
                    CompilationUnitSyntax cu => cu.Usings,
                    BaseNamespaceDeclarationSyntax nsd => nsd.Usings,
                    _ => default,
                };
                foreach (UsingDirectiveSyntax u in list)
                {
                    if (u.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword)) continue;
                    string text = u.WithoutTrivia().ToString();
                    if (!usings.Contains(text)) usings.Add(text);
                }
            }
        }
        return usings.ToEquatableArray();
    }

    // The rule body without a top-level Define(() => ...) wrapper.
    private static ExpressionSyntax StripDefine(ExpressionSyntax body, SemanticModel model)
    {
        if (body is InvocationExpressionSyntax { ArgumentList.Arguments.Count: >= 1 } call &&
            model.GetSymbolInfo(call).Symbol is IMethodSymbol { Name: "Define" } &&
            call.ArgumentList.Arguments[0].Expression is LambdaExpressionSyntax { Body: ExpressionSyntax inner })
            return inner;
        return body;
    }

    /// <summary>Converts the operation tree of a rule body into IR, reporting AL0201/AL0204.</summary>
    private sealed class Converter
    {
        private readonly INamedTypeSymbol _parser;
        private readonly INamedTypeSymbol _tokens;
        private readonly List<DiagnosticInfo> _diagnostics;
        private string _rule = "";

        public Converter(INamedTypeSymbol parser, INamedTypeSymbol tokens, List<DiagnosticInfo> diagnostics)
        {
            _parser = parser;
            _tokens = tokens;
            _diagnostics = diagnostics;
        }

        public RuleModel? Rule(string name, IOperation body, SourceLocation loc)
        {
            _rule = name;
            int errors = _diagnostics.Count;
            body = Unwrap(body);
            if (body is IInvocationOperation define && define.TargetMethod.Name == "Define" && IsGrammarMember(define.TargetMethod))
                body = LambdaBody(define.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 0)?.Value) ?? body;

            RuleFlags flags = RuleFlags.None;
            string? label = null;
            var sync = new List<string>();
            while (true)
            {
                body = Unwrap(body);
                if (body is IInvocationOperation inv)
                {
                    string m = inv.TargetMethod.Name;
                    if (m == "Hidden" && IsGrammarMember(inv.TargetMethod)) { flags |= RuleFlags.Hidden; body = Arg(inv, "body")!; continue; }
                    if (m == "Label" && IsRuleMember(inv.TargetMethod)) { label ??= String(Arg(inv, "label")); body = inv.Instance!; continue; }
                    if (m == "SyncAt" && IsRuleMember(inv.TargetMethod)) { sync.AddRange(TokenList(Arg(inv, "tokens"))); body = inv.Instance!; continue; }
                }
                break;
            }
            Expr? expr = Convert(body);
            if (expr == null || _diagnostics.Count > errors) return null;
            return new RuleModel(name, expr, flags, label, sync.ToEquatableArray(), loc);
        }

        private Expr? Convert(IOperation op)
        {
            op = Unwrap(op);
            SourceLocation loc = Locations.Of(op.Syntax);
            switch (op)
            {
                case IPropertyReferenceOperation p when IsRuleType(p.Property.Type) &&
                                                        SymbolEqualityComparer.Default.Equals(p.Property.ContainingType, _parser):
                    return new RuleRef(p.Property.Name, loc);
                case IPropertyReferenceOperation p when p.Property.Name == "EndOfInput" && IsGrammarMember(p.Property):
                    return new IR.EndOfInput(loc);
                case IBinaryOperation b when b.OperatorMethod?.Name == "op_Addition" && IsRuleMember(b.OperatorMethod):
                    return Flatten(b, "op_Addition", items => new Seq(items, loc));
                case IBinaryOperation b when b.OperatorMethod?.Name == "op_BitwiseOr" && IsRuleMember(b.OperatorMethod):
                    return Flatten(b, "op_BitwiseOr", items => new Choice(items, loc));
                case IInvocationOperation inv:
                    return Invocation(inv, loc);
            }
            return Report("AL0201", op, $"'{op.Syntax}' is not a rule construct (section 6 lists what a rule body may contain).");
        }

        private Expr? Flatten(IBinaryOperation b, string op, System.Func<EquatableArray<Expr>, Expr> make)
        {
            var items = new List<Expr>();
            foreach (IOperation side in new[] { b.LeftOperand, b.RightOperand })
            {
                Expr? e = Convert(side);
                if (e == null) return null;
                // The runtime flattens nested sequences (choices) the same way.
                if (op == "op_Addition" && e is Seq s) items.AddRange(s.Items);
                else if (op == "op_BitwiseOr" && e is Choice c) items.AddRange(c.Alternatives);
                else items.Add(e);
            }
            return make(items.ToEquatableArray());
        }

        private Expr? Invocation(IInvocationOperation inv, SourceLocation loc)
        {
            IMethodSymbol m = inv.TargetMethod;
            if (IsRuleMember(m) && m.Name == "As")
                return Labeled(inv.Instance!, String(Arg(inv, "name")), loc);
            if (!IsGrammarMember(m))
                return Report("AL0201", inv, $"'{inv.Syntax}' is not a rule construct.");
            switch (m.Name)
            {
                case "Token":
                {
                    if (Token(Arg(inv, "token")) is not string t) return null;
                    var token = new TokenRef(t, loc);
                    // Token(Ident, "Name") is Token(Ident).As("Name").
                    if (Arg(inv, "name") is not { } nameArg) return token;
                    return String(nameArg) is string name ? new Labeled(token, name, loc) : Report("AL0201", inv, "The name of Token(kind, name) must be a constant string.");
                }
                case "Many":
                case "OneOrMore":
                    return Convert(Arg(inv, "body")!) is Expr body ? new Repeat(body, m.Name == "Many" ? 0 : 1, loc) : null;
                case "Optional":
                    return Convert(Arg(inv, "body")!) is Expr o ? new IR.Optional(o, loc) : null;
                case "Try":
                    return Convert(Arg(inv, "body")!) is Expr tr ? new Try(tr, loc) : null;
                case "Lookahead":
                case "Not":
                    return Convert(Arg(inv, "body")!) is Expr pr ? new Predicate(pr, m.Name == "Not", loc) : null;
                case "SeparatedBy":
                {
                    Expr? element = Convert(Arg(inv, "element")!);
                    Expr? separator = Convert(Arg(inv, "separator")!);
                    bool trailing = Arg(inv, "allowTrailing")?.ConstantValue is { HasValue: true, Value: true };
                    return element != null && separator != null ? new Separated(element, separator, trailing, loc) : null;
                }
                case "Contextual":
                    return String(Arg(inv, "text")) is string text ? new Contextual(text, loc) : Report("AL0201", inv, "Contextual(...) needs a constant string.");
                case "Node":
                {
                    string? kind = String(Arg(inv, "kind"));
                    Expr? nodeBody = Convert(Arg(inv, "body")!);
                    return kind != null && nodeBody != null ? new InlineNode(kind, nodeBody, loc) : null;
                }
                case "External":
                    return new IR.External(TokenList(Arg(inv, "first")).ToEquatableArray(), loc);
                case "Pratt":
                {
                    Expr? primary = Convert(Arg(inv, "primary")!);
                    var ops = new List<IR.PrattOperator>();
                    foreach (IOperation element in Elements(Arg(inv, "operators")))
                    {
                        IR.PrattOperator? op = Operator(Unwrap(element));
                        if (op == null) return null;
                        ops.Add(op);
                    }
                    return primary != null ? new Pratt(primary, ops.ToEquatableArray(), loc) : null;
                }
                case "Hidden":
                case "Define":
                    return Report("AL0201", inv, $"{m.Name}(...) applies to a whole rule body, not to a part of it.");
            }
            return Report("AL0201", inv, $"'{inv.Syntax}' is not a rule construct.");
        }

        private Expr? Labeled(IOperation body, string? name, SourceLocation loc)
        {
            Expr? e = Convert(body);
            return e != null && name != null ? new Labeled(e, name, loc) : null;
        }

        private IR.PrattOperator? Operator(IOperation op)
        {
            if (op is not IInvocationOperation inv || !IsGrammarMember(inv.TargetMethod) ||
                inv.TargetMethod.ReturnType.OriginalDefinition.ToDisplayString() != OperatorType)
            {
                Report("AL0201", op, $"'{op.Syntax}' is not a Pratt operator (Prefix, Postfix, InfixLeft, InfixRight).");
                return null;
            }
            int power = Arg(inv, "power")?.ConstantValue is { HasValue: true, Value: int p } ? p : 0;
            switch (inv.TargetMethod.Name)
            {
                case "Prefix":
                case "Postfix":
                    return Token(Arg(inv, "token")) is string t
                        ? new IR.PrattOperator(inv.TargetMethod.Name == "Prefix" ? PrattOperatorKind.Prefix : PrattOperatorKind.Postfix, power, EquatableArray.Create(t))
                        : null;
                default:
                    return new IR.PrattOperator(inv.TargetMethod.Name == "InfixLeft" ? PrattOperatorKind.InfixLeft : PrattOperatorKind.InfixRight,
                        power, TokenList(Arg(inv, "tokens")).ToEquatableArray());
            }
        }

        // The name of the token enum member an operation denotes.
        private string? Token(IOperation? op)
        {
            if (op == null) return null;
            op = Unwrap(op);
            if (op is IConversionOperation { OperatorMethod: null } c) return Token(c.Operand);
            if (op is IFieldReferenceOperation f && SymbolEqualityComparer.Default.Equals(f.Field.ContainingType, _tokens))
                return f.Field.Name;
            if (op is IBinaryOperation { OperatorKind: BinaryOperatorKind.Or } b && SymbolEqualityComparer.Default.Equals(b.Type, _tokens))
            {
                Report("AL0204", op, $"'{op.Syntax}' is a bitwise OR of two {_tokens.Name} values, not a choice. Write 'Token({b.LeftOperand.Syntax}) | Token({b.RightOperand.Syntax})'.");
                return null;
            }
            if (op.ConstantValue.HasValue && SymbolEqualityComparer.Default.Equals(op.Type, _tokens))
            {
                foreach (IFieldSymbol field in _tokens.GetMembers().OfType<IFieldSymbol>())
                    if (field.HasConstantValue && Equals(System.Convert.ToUInt64(field.ConstantValue), System.Convert.ToUInt64(op.ConstantValue.Value)))
                        return field.Name;
            }
            Report("AL0201", op, $"'{op.Syntax}' is not a member of {_tokens.Name}.");
            return null;
        }

        private List<string> TokenList(IOperation? op)
        {
            var names = new List<string>();
            foreach (IOperation element in Elements(op))
                if (Token(element) is string t) names.Add(t);
            return names;
        }

        private static IEnumerable<IOperation> Elements(IOperation? op)
        {
            op = op == null ? null : Unwrap(op);
            if (op is IArrayCreationOperation { Initializer: { } init }) return init.ElementValues;
            // A collection expression ([A, B]) has no dedicated operation in Roslyn 4.8: its children are the elements.
            if (op?.Syntax is CollectionExpressionSyntax)
            {
                // Conversions around it share its syntax; the elements are the first children with their own.
                while (op.ChildOperations.Count == 1 && op.ChildOperations.First().Syntax == op.Syntax)
                    op = op.ChildOperations.First();
                return op.ChildOperations;
            }
            return op == null ? Enumerable.Empty<IOperation>() : new[] { op };
        }

        private static IOperation? Arg(IInvocationOperation inv, string parameter) =>
            inv.Arguments.FirstOrDefault(a => a.Parameter?.Name == parameter)?.Value;

        private static string? String(IOperation? op) => op?.ConstantValue is { HasValue: true, Value: string s } ? s : null;

        private static IOperation? LambdaBody(IOperation? op)
        {
            op = op == null ? null : Unwrap(op);
            if (op is IDelegateCreationOperation d) op = d.Target;
            if (op is IAnonymousFunctionOperation f && f.Body.Operations.Length == 1 && f.Body.Operations[0] is IReturnOperation { ReturnedValue: { } value })
                return value;
            return null;
        }

        private static IOperation Unwrap(IOperation op)
        {
            while (true)
            {
                switch (op)
                {
                    case IParenthesizedOperation p: op = p.Operand; continue;
                    case IConversionOperation { OperatorMethod: null, IsImplicit: true } c when c.Operand.Type?.OriginalDefinition.ToDisplayString() == RuleType:
                        op = c.Operand; continue;
                }
                return op;
            }
        }

        private Expr? Report(string id, IOperation op, string message)
        {
            _diagnostics.Add(new DiagnosticInfo(id, GrammarSeverity.Error, $"In rule '{_rule}': {message}", Locations.Of(op.Syntax)));
            return null;
        }

        private static bool IsGrammarMember(ISymbol symbol) =>
            symbol.ContainingType?.OriginalDefinition.ToDisplayString() == GrammarType;

        private static bool IsRuleMember(ISymbol symbol) =>
            symbol.ContainingType?.OriginalDefinition.ToDisplayString() == RuleType;
    }
}
