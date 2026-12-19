using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;

namespace ParserGen;

[InlineArray(8)]
internal struct TokenSetBits
{
    private ulong _element0;
}

/// <summary>
/// An immutable set of token kinds in the range 0..511, stored as 512 bits inline.
/// Pass it as <c>in TokenSet</c>. Generated code builds every set once into a
/// <c>static readonly</c> field, so no set is built at parse time.
/// </summary>
public readonly struct TokenSet : IEquatable<TokenSet>
{
    /// <summary>Number of token kinds a set can hold. Grammars with more kinds get PG0105.</summary>
    public const int Capacity = 512;

    private readonly TokenSetBits _bits;

    private TokenSet(TokenSetBits bits) => _bits = bits;

    /// <summary>The empty set.</summary>
    public static TokenSet Empty => default;

    /// <summary>Creates a set containing <paramref name="kinds"/>.</summary>
    public static TokenSet Of(params ushort[] kinds) => Of((ReadOnlySpan<ushort>)kinds);

    /// <summary>Creates a set containing <paramref name="kinds"/>.</summary>
    public static TokenSet Of(ReadOnlySpan<ushort> kinds)
    {
        TokenSetBits bits = default;
        foreach (ushort kind in kinds)
        {
            if (kind >= Capacity)
                throw new ArgumentOutOfRangeException(nameof(kinds), kind, $"Token kinds must be below {Capacity}.");
            bits[kind >> 6] |= 1UL << (kind & 63);
        }
        return new TokenSet(bits);
    }

    /// <summary>True when the set contains <paramref name="kind"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Contains(ushort kind) => kind < Capacity && (_bits[kind >> 6] & (1UL << (kind & 63))) != 0;

    /// <summary>True when the set is empty.</summary>
    public bool IsEmpty
    {
        get
        {
            for (int i = 0; i < 8; i++)
                if (_bits[i] != 0) return false;
            return true;
        }
    }

    /// <summary>Number of kinds in the set.</summary>
    public int Count
    {
        get
        {
            int n = 0;
            for (int i = 0; i < 8; i++)
                n += BitOperations.PopCount(_bits[i]);
            return n;
        }
    }

    /// <summary>Returns a set that also contains <paramref name="kind"/>.</summary>
    public TokenSet With(ushort kind) => this | Of(kind);

    /// <summary>Union.</summary>
    public static TokenSet operator |(in TokenSet left, in TokenSet right)
    {
        TokenSetBits bits = default;
        for (int i = 0; i < 8; i++)
            bits[i] = left._bits[i] | right._bits[i];
        return new TokenSet(bits);
    }

    /// <summary>Intersection.</summary>
    public static TokenSet operator &(in TokenSet left, in TokenSet right)
    {
        TokenSetBits bits = default;
        for (int i = 0; i < 8; i++)
            bits[i] = left._bits[i] & right._bits[i];
        return new TokenSet(bits);
    }

    /// <summary>The kinds in the set, in ascending order. Allocates; meant for messages and tests.</summary>
    public ushort[] ToArray()
    {
        var result = new List<ushort>();
        for (int i = 0; i < 8; i++)
        {
            ulong word = _bits[i];
            while (word != 0)
            {
                int bit = BitOperations.TrailingZeroCount(word);
                result.Add((ushort)(i * 64 + bit));
                word &= word - 1;
            }
        }
        return result.ToArray();
    }

    /// <inheritdoc/>
    public bool Equals(TokenSet other)
    {
        for (int i = 0; i < 8; i++)
            if (_bits[i] != other._bits[i]) return false;
        return true;
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is TokenSet other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        for (int i = 0; i < 8; i++)
            hash.Add(_bits[i]);
        return hash.ToHashCode();
    }

    /// <summary>Equality operator.</summary>
    public static bool operator ==(TokenSet left, TokenSet right) => left.Equals(right);

    /// <summary>Inequality operator.</summary>
    public static bool operator !=(TokenSet left, TokenSet right) => !left.Equals(right);

    /// <inheritdoc/>
    public override string ToString()
    {
        var sb = new StringBuilder("{");
        foreach (ushort kind in ToArray())
        {
            if (sb.Length > 1) sb.Append(", ");
            sb.Append(kind);
        }
        return sb.Append('}').ToString();
    }
}
