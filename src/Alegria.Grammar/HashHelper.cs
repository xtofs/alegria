namespace Alegria.Grammar;

// netstandard2.0 has no System.HashCode.
internal static class HashHelper
{
    public static int Combine(int h1, int h2) => unchecked((h1 * 31) ^ h2);
}
