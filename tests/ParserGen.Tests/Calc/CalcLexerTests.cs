using System.Linq;
using Demo.Calc;
using Xunit;

namespace ParserGen.Tests.Calc;

public class CalcLexerTests
{
    private static CalcToken[] Kinds(string source)
    {
        TokenBuffer t = CalcLexer.Lex(source);
        return t.Kinds.ToArray().Select(k => (CalcToken)k).ToArray();
    }

    [Fact]
    public void Lexes_literals_keywords_numbers_and_identifiers()
    {
        Assert.Equal(
            new[] { CalcToken.Let, CalcToken.Ident, CalcToken.Assign, CalcToken.Number, CalcToken.Star,
                    CalcToken.LParen, CalcToken.Number, CalcToken.Minus, CalcToken.Ident, CalcToken.RParen,
                    CalcToken.Semi, CalcToken.EndOfInput },
            Kinds("let x = 3.5*(2 - letter);"));
    }

    [Fact]
    public void Keywords_are_reclassified_only_on_whole_words()
    {
        Assert.Equal(new[] { CalcToken.Print, CalcToken.Ident, CalcToken.Ident, CalcToken.Let, CalcToken.EndOfInput },
            Kinds("print printer _let let"));
    }

    [Fact]
    public void Longest_match_prefers_a_comment_over_slash()
    {
        TokenBuffer t = CalcLexer.Lex("1 / 2 // half");
        Assert.Equal(new[] { CalcToken.Number, CalcToken.Slash, CalcToken.Number, CalcToken.EndOfInput },
            t.Kinds.ToArray().Select(k => (CalcToken)k));
        Assert.Equal(2, t.LeadingTrivia(3).Length);
        Assert.Equal(CalcToken.Comment, (CalcToken)t.LeadingTrivia(3)[1].Kind);
    }

    [Fact]
    public void Unrecognised_characters_become_one_error_token_per_run()
    {
        TokenBuffer t = CalcLexer.Lex("1 $$# 2 @");
        Assert.Equal(new[] { CalcToken.Number, CalcToken.Error, CalcToken.Number, CalcToken.Error, CalcToken.EndOfInput },
            t.Kinds.ToArray().Select(k => (CalcToken)k));
        Assert.True(t[1].IsError);
        Assert.Equal("$$#", t.TextOf(1).ToString());
        Assert.Collection(t.Diagnostics,
            d => { Assert.Equal("PG1001", d.Id); Assert.Equal(new TextSpan(2, 3), d.Span); },
            d => { Assert.Equal("PG1001", d.Id); Assert.Equal(new TextSpan(8, 1), d.Span); });
    }

    [Fact]
    public void Non_ascii_whitespace_and_digits_reach_the_patterns_through_the_default_branch()
    {
        // U+00A0 no-break space is \s; U+0663 ARABIC-INDIC DIGIT THREE is \d.
        Assert.Equal(new[] { CalcToken.Number, CalcToken.Number, CalcToken.EndOfInput }, Kinds("1 ٣"));
    }

    [Fact]
    public void Empty_input_yields_only_end_of_input()
    {
        TokenBuffer t = CalcLexer.Lex("");
        Assert.Equal(1, t.Count);
        Assert.Equal(CalcToken.EndOfInput, (CalcToken)t[0].Kind);
    }
}
