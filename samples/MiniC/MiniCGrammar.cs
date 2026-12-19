using System.Text.RegularExpressions;
using Alegria;
using static Demo.MiniC.MiniCToken;
using TokenAttribute = Alegria.TokenAttribute<Demo.MiniC.MiniCToken>;

namespace Demo.MiniC;

/// <summary>
/// MiniC tokens: a small C-like language with functions, structs, statements, a full operator
/// table and interpolated strings. Strings use lexer modes: <c>"</c> enters mode Str, <c>${</c>
/// goes back to the default mode for an expression, and <c>}</c> returns to the string.
/// </summary>
public enum MiniCToken : ushort
{
    // Punctuation
    [Literal("(")] LParen, [Literal(")")] RParen,
    [Literal("{")] LBrace,
    [Literal("}"), PopMode] RBrace,
    [Literal(","), ] Comma, [Literal(";")] Semi, [Literal(":")] Colon, [Literal(".")] Dot,
    [Literal("->")] Arrow,

    // Operators
    [Literal("=")] Assign,
    [Literal("||")] OrOr, [Literal("&&")] AndAnd,
    [Literal("==")] EqEq, [Literal("!=")] NotEq,
    [Literal("<")] Lt, [Literal(">")] Gt, [Literal("<=")] Le, [Literal(">=")] Ge,
    [Literal("+")] Plus, [Literal("-")] Minus, [Literal("*")] Star, [Literal("/")] Slash, [Literal("%")] Percent,
    [Literal("!")] Bang,

    // Keywords
    [Keyword("fn")] Fn, [Keyword("let")] Let, [Keyword("struct")] Struct,
    [Keyword("if")] If, [Keyword("else")] Else, [Keyword("while")] While, [Keyword("return")] Return,
    [Keyword("true")] True, [Keyword("false")] False,
    [Keyword("int")] IntType, [Keyword("bool")] BoolType, [Keyword("string")] StringType,

    // Values
    [Pattern(Keywords = true)] Ident,
    [Pattern] Number,

    // Strings, in mode Str
    [Literal("\""), PushMode("Str")] Quote,
    [Mode("Str"), Pattern] StrText,
    [Mode("Str"), Pattern] StrEscape,
    [Mode("Str"), Literal("${"), PushMode("")] InterpStart,
    [Mode("Str"), Literal("\""), PopMode] QuoteEnd,
    // A line break ends an unterminated string: trivia, so the parser just reports the missing quote.
    [Mode("Str"), Trivia, PopMode] StrNewline,

    // Trivia
    [Trivia] Whitespace,
    [Trivia] LineComment,
    [Trivia] BlockComment,

    [EndOfInput] EndOfInput,
    [ErrorToken] Error,
}

/// <summary>The MiniC lexer declaration.</summary>
[Lexer<MiniCToken>]
[Brackets("(", ")")]
[Brackets("{", "}")]
public partial class MiniCLexer
{
    [Token(Ident)] [GeneratedRegex(@"\G[A-Za-z_][A-Za-z0-9_]*")] private static partial Regex IdentRegex();
    [Token(Number)] [GeneratedRegex(@"\G[0-9]+")] private static partial Regex NumberRegex();
    [Token(StrText)] [GeneratedRegex(@"\G(?:[^""\\$\r\n]|\$(?!\{))+")] private static partial Regex StrTextRegex();
    [Token(StrEscape)] [GeneratedRegex(@"\G\\[^\r\n]")] private static partial Regex StrEscapeRegex();
    [Token(StrNewline)] [GeneratedRegex(@"\G\r?\n")] private static partial Regex StrNewlineRegex();
    [Token(Whitespace)] [GeneratedRegex(@"\G\s+")] private static partial Regex WhitespaceRegex();
    [Token(LineComment)] [GeneratedRegex(@"\G//[^\n]*")] private static partial Regex LineCommentRegex();
    [Token(BlockComment)] [GeneratedRegex(@"\G/\*(?:[^*]|\*(?!/))*(?:\*/)?")] private static partial Regex BlockCommentRegex();
}

/// <summary>The MiniC grammar. It exercises recovery (section 10), Pratt expressions, left recursion and lexer modes.</summary>
[Parser<MiniCLexer>]
public partial class MiniCParser : Grammar<MiniCToken>
{
    static Rule Program => Many(Decl) + EndOfInput;

    static Rule Decl => Hidden(FnDecl | StructDecl | VarDecl).Label("declaration");

    static Rule FnDecl => Token(Fn) + Token(Ident, "Name") + Token(LParen) + ParamList.As("Params") + Token(RParen)
                        + Optional(Token(Arrow) + Type.As("Result")) + Block.As("Body");
    static Rule ParamList => SeparatedBy(Param, Token(Comma)).As("Items");
    static Rule Param => Token(Ident, "Name") + Token(Colon) + Type.As("Type");
    static Rule Type => Hidden(Token(IntType) | Token(BoolType) | Token(StringType) | Token(Ident)).Label("type");

    static Rule StructDecl => Token(Struct) + Token(Ident, "Name") + Token(LBrace) + Many(Field).As("Fields") + Token(RBrace);
    static Rule Field => Token(Ident, "Name") + Token(Colon) + Type.As("Type") + Token(Semi);

    static Rule VarDecl => Token(Let) + Token(Ident, "Name") + Optional(Token(Colon) + Type.As("Type"))
                         + Token(Assign) + Expr.As("Value") + Token(Semi);

    static Rule Block => Token(LBrace) + Many(Stmt).As("Statements") + Token(RBrace);

    static Rule Stmt => Hidden(VarDecl | IfStmt | WhileStmt | ReturnStmt | Block | ExprStmt).Label("statement").SyncAt(Semi);
    static Rule IfStmt => Token(If) + Token(LParen) + Expr.As("Condition") + Token(RParen) + Block.As("Then")
                        + Optional(Token(Else) + (IfStmt | Block).As("Else"));
    static Rule WhileStmt => Token(While) + Token(LParen) + Expr.As("Condition") + Token(RParen) + Block.As("Body");
    static Rule ReturnStmt => Token(Return) + Optional(Expr.As("Value")) + Token(Semi);
    static Rule ExprStmt => Expr.As("Expression") + Token(Semi);

    static Rule Expr => Pratt(
        primary: Token(Number) | Token(True) | Token(False) | StringLit | Access
               | Node("ParenExpr", Token(LParen) + Expr.As("Value") + Token(RParen)),
        Prefix(Minus, power: 70),
        Prefix(Bang, power: 70),
        InfixLeft(power: 60, Star, Slash, Percent),
        InfixLeft(power: 50, Plus, Minus),
        InfixLeft(power: 40, Lt, Gt, Le, Ge),
        InfixLeft(power: 30, EqEq, NotEq),
        InfixLeft(power: 20, AndAnd),
        InfixLeft(power: 10, OrOr),
        InfixRight(power: 5, Assign)).Label("expression");

    // Calls and member access, left-recursive: f(x).y(z)
    static Rule Access => Access + Token(Dot) + Token(Ident, "Member")
                         | Access + Token(LParen) + ArgList.As("Args") + Token(RParen)
                         | Token(Ident, "Name");
    static Rule ArgList => Optional(SeparatedBy(Expr, Token(Comma)).As("Items"));

    static Rule StringLit => Token(Quote) + Many(Token(StrText) | Token(StrEscape) | Interpolation).As("Parts") + Token(QuoteEnd);
    static Rule Interpolation => Token(InterpStart) + Expr.As("Value") + Token(RBrace);
}
