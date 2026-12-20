using System.Text.RegularExpressions;
using Alegria;
using static Demo.Json.JsonToken;
using TokenAttribute = Alegria.TokenAttribute<Demo.Json.JsonToken>;

namespace Demo.Json;

/// <summary>JSON tokens (RFC 8259).</summary>
public enum JsonToken : ushort
{
    [Literal("{")] LBrace, [Literal("}")] RBrace, [Literal("[")] LBracket, [Literal("]")] RBracket,
    [Literal(":")] Colon, [Literal(",")] Comma,
    [Literal("true")] True, [Literal("false")] False, [Literal("null")] Null,
    [Pattern] String,
    [Pattern] Number,
    [Trivia] Whitespace,
    [EndOfInput] EndOfInput,
    [ErrorToken] Error,
}

/// <summary>The JSON lexer declaration. Regexes use no capture groups (section 17, rule 3).</summary>
[Lexer<JsonToken>]
[Brackets("{", "}")]
[Brackets("[", "]")]
public partial class JsonLexer
{
    [Token(JsonToken.String)]
    [GeneratedRegex(@"\G""(?:[^""\\\u0000-\u001F]|\\[""\\/bfnrt]|\\u[0-9a-fA-F]{4})*""")]
    private static partial Regex String();

    [Token(JsonToken.Number)]
    [GeneratedRegex(@"\G-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?")]
    private static partial Regex Number();

    [Token(JsonToken.Whitespace)]
    [GeneratedRegex(@"\G[ \t\r\n]+")]
    private static partial Regex Whitespace();
}

/// <summary>The JSON grammar in the internal DSL. The build generates JsonParser from it; the interpreter can run it too.</summary>
[Parser<JsonLexer>]
public partial class JsonParser : Grammar<JsonToken>
{
    static Rule Document => Value.As("Value") + EndOfInput;
    static Rule Value    => Hidden(Object | Array | Token(String) | Token(Number) | Token(True) | Token(False) | Token(Null)).Label("value");
    static Rule Object   => Token(LBrace) + SeparatedBy(Member, Token(Comma)).As("Members") + Token(RBrace);
    static Rule Member   => Token(String, "Key") + Token(Colon) + Value.As("Value");
    static Rule Array    => Token(LBracket) + SeparatedBy(Value, Token(Comma)).As("Items") + Token(RBracket);
}
