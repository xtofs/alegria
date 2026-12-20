namespace Alegria;

/// <summary>A parser with a static entry point. Generated parsers implement it.</summary>
public interface IParser
{
    /// <summary>Lexes and parses <paramref name="source"/>. Never throws on bad input.</summary>
    static abstract SyntaxTree Parse(string source);
}
