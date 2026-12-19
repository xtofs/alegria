using System.Linq;
using Alegria.Grammar;

namespace Alegria.Tests.Analysis;

/// <summary>Builds small grammar IRs directly, so each analysis pass can be tested in isolation.</summary>
internal static class Ir
{
    private static readonly SourceLocation L = SourceLocation.None;

    /// <summary>Literal tokens a..e ('a'..'e'), Id (keywords token), EndOfInput, Error.</summary>
    public static readonly string[] TokenNames = ["a", "b", "c", "d", "e"];

    public static TokenRef T(string name) => new(name, L);
    public static RuleRef R(string name) => new(name, L);
    public static Seq Seq(params Expr[] items) => new(items.ToEquatableArray(), L);
    public static Choice Or(params Expr[] alternatives) => new(alternatives.ToEquatableArray(), L);
    public static Repeat Many(Expr body) => new(body, 0, L);
    public static Repeat OneOrMore(Expr body) => new(body, 1, L);
    public static Optional Opt(Expr body) => new(body, L);
    public static Separated Sep(Expr element, Expr separator, bool trailing = false) => new(element, separator, trailing, L);
    public static Labeled As(Expr body, string name) => new(body, name, L);
    public static Try Try(Expr body) => new(body, L);
    public static Predicate Lookahead(Expr body) => new(body, false, L);
    public static InlineNode Node(string kind, Expr body) => new(kind, body, L);
    public static Contextual Contextual(string text) => new(text, L);
    public static EndOfInput Eof => new(L);
    public static PrattOperator Op(PrattOperatorKind kind, int power, params string[] tokens) => new(kind, power, tokens.ToEquatableArray());
    public static Pratt Pratt(Expr primary, params PrattOperator[] ops) => new(primary, ops.ToEquatableArray(), L);

    public static RuleModel Rule(string name, Expr body, bool hidden = false) =>
        new(name, body, hidden ? RuleFlags.Hidden : RuleFlags.None, null, EquatableArray<string>.Empty, L);

    public static GrammarAnalysis Analyze(params RuleModel[] rules) => Analyze(true, rules);

    public static GrammarAnalysis Analyze(bool withSpecialTokens, params RuleModel[] rules)
    {
        var tokens = TokenNames.Select((n, i) => Token(n, (ushort)i, TokenKind.Literal, n)).ToList();
        tokens.Add(Token("Id", 5, TokenKind.Pattern, null, keywords: false));
        if (withSpecialTokens)
        {
            tokens.Add(Token("EndOfInput", 6, TokenKind.EndOfInput, null));
            tokens.Add(Token("Error", 7, TokenKind.Error, null));
        }
        var lexer = new LexerModel("Tok", "Lex", tokens.ToEquatableArray(), EquatableArray.Create(""), EquatableArray<BracketModel>.Empty);
        return new GrammarAnalysis(new GrammarModel("Test", "TestParser", lexer, rules.ToEquatableArray(), rules[0].Name));
    }

    private static TokenModel Token(string name, ushort value, TokenKind kind, string? text, bool keywords = false) =>
        new(name, value, kind, text, kind == TokenKind.Pattern ? @"\G\w+" : null, null, "",
            kind == TokenKind.Pattern ? CharSet.Word : CharSet.Empty, keywords, null, false, L);
}
