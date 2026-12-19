using System;
using Xunit;

namespace ParserGen.Tests.Runtime;

public class TokenSetTests
{
    [Fact]
    public void Empty_set_contains_nothing()
    {
        TokenSet set = TokenSet.Empty;
        Assert.True(set.IsEmpty);
        Assert.Equal(0, set.Count);
        Assert.False(set.Contains(0));
        Assert.False(set.Contains(511));
    }

    [Fact]
    public void Contains_covers_word_boundaries_and_the_last_kind()
    {
        TokenSet set = TokenSet.Of(0, 63, 64, 127, 128, 511);
        foreach (ushort k in new ushort[] { 0, 63, 64, 127, 128, 511 })
            Assert.True(set.Contains(k));
        foreach (ushort k in new ushort[] { 1, 62, 65, 126, 129, 510 })
            Assert.False(set.Contains(k));
        Assert.Equal(6, set.Count);
        Assert.Equal(new ushort[] { 0, 63, 64, 127, 128, 511 }, set.ToArray());
    }

    [Fact]
    public void Kinds_beyond_capacity_are_never_contained()
    {
        Assert.False(TokenSet.Of(1).Contains(512));
        Assert.False(TokenSet.Of(1).Contains(ushort.MaxValue));
        Assert.Throws<ArgumentOutOfRangeException>(() => TokenSet.Of(512));
    }

    [Fact]
    public void Union_and_intersection()
    {
        TokenSet a = TokenSet.Of(1, 2, 300);
        TokenSet b = TokenSet.Of(2, 3, 300, 400);
        Assert.Equal(TokenSet.Of(1, 2, 3, 300, 400), a | b);
        Assert.Equal(TokenSet.Of(2, 300), a & b);
        Assert.True((TokenSet.Of(1) & TokenSet.Of(2)).IsEmpty);
        Assert.Equal(TokenSet.Of(1, 2, 300, 7), a.With(7));
    }

    [Fact]
    public void Equality_and_hash_code_follow_contents()
    {
        Assert.Equal(TokenSet.Of(5, 9), TokenSet.Of(9, 5));
        Assert.Equal(TokenSet.Of(5, 9).GetHashCode(), TokenSet.Of(9, 5).GetHashCode());
        Assert.NotEqual(TokenSet.Of(5), TokenSet.Of(6));
        Assert.Equal("{5, 9}", TokenSet.Of(9, 5).ToString());
    }
}
