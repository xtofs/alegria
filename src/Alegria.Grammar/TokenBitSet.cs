using System;
using System.Collections.Generic;
using System.Text;

namespace Alegria.Grammar;

/// <summary>
/// An immutable set of token kinds 0..511 with value equality, used by analysis. (The runtime has
/// its own <c>TokenSet</c>; this assembly targets netstandard2.0 and cannot reference it.)
/// </summary>
public sealed class TokenBitSet : IEquatable<TokenBitSet>
{
    /// <summary>Number of kinds a set can hold.</summary>
    public const int Capacity = 512;

    private readonly ulong[] _bits;

    private TokenBitSet(ulong[] bits) => _bits = bits;

    /// <summary>The empty set.</summary>
    public static readonly TokenBitSet Empty = new(new ulong[8]);

    /// <summary>Creates a set containing <paramref name="kinds"/>.</summary>
    public static TokenBitSet Of(IEnumerable<ushort> kinds)
    {
        var bits = new ulong[8];
        foreach (ushort k in kinds)
        {
            if (k >= Capacity) throw new ArgumentOutOfRangeException(nameof(kinds), k, "Token kinds must be below 512.");
            bits[k >> 6] |= 1UL << (k & 63);
        }
        return new TokenBitSet(bits);
    }

    /// <summary>Creates a set containing <paramref name="kinds"/>.</summary>
    public static TokenBitSet Of(params ushort[] kinds) => Of((IEnumerable<ushort>)kinds);

    /// <summary>True when the set contains <paramref name="kind"/>.</summary>
    public bool Contains(ushort kind) => kind < Capacity && (_bits[kind >> 6] & (1UL << (kind & 63))) != 0;

    /// <summary>True when the set is empty.</summary>
    public bool IsEmpty
    {
        get
        {
            foreach (ulong w in _bits) if (w != 0) return false;
            return true;
        }
    }

    /// <summary>Union.</summary>
    public TokenBitSet Union(TokenBitSet other)
    {
        var bits = new ulong[8];
        bool same = true;
        for (int i = 0; i < 8; i++)
        {
            bits[i] = _bits[i] | other._bits[i];
            same &= bits[i] == _bits[i];
        }
        return same ? this : new TokenBitSet(bits);
    }

    /// <summary>Intersection.</summary>
    public TokenBitSet Intersect(TokenBitSet other)
    {
        var bits = new ulong[8];
        for (int i = 0; i < 8; i++) bits[i] = _bits[i] & other._bits[i];
        return new TokenBitSet(bits);
    }

    /// <summary>The kinds in ascending order.</summary>
    public ushort[] ToArray()
    {
        var result = new List<ushort>();
        for (int i = 0; i < 8; i++)
            for (int b = 0; b < 64; b++)
                if ((_bits[i] & (1UL << b)) != 0) result.Add((ushort)(i * 64 + b));
        return result.ToArray();
    }

    /// <inheritdoc/>
    public bool Equals(TokenBitSet? other)
    {
        if (other is null) return false;
        for (int i = 0; i < 8; i++) if (_bits[i] != other._bits[i]) return false;
        return true;
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as TokenBitSet);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        int h = 17;
        foreach (ulong w in _bits) h = HashHelper.Combine(h, w.GetHashCode());
        return h;
    }

    /// <inheritdoc/>
    public override string ToString()
    {
        var sb = new StringBuilder("{");
        foreach (ushort k in ToArray()) { if (sb.Length > 1) sb.Append(", "); sb.Append(k); }
        return sb.Append('}').ToString();
    }
}
