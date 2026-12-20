using System;
using System.IO;
using Alegria.Interpreter;
using Demo.Calc;
using Demo.Json;
using Xunit;

namespace Alegria.Tests.Runtime;

public class ParsePipelineTests
{
    private int _reads, _lexes, _parses;

    // A Calc pipeline that counts how often each stage runs.
    private ParsePipeline Counting(string source) =>
        new(new SourceInput("<test>", () => { _reads++; return source; }),
            s => { _lexes++; return CalcLexer.Lex(s); },
            (TokenBuffer tokens, out EventBuffer events) => { _parses++; return CalcParser.Parse(tokens, out events); },
            CalcParser.SyntaxInfo);

    [Fact]
    public void Nothing_runs_until_a_stage_is_read()
    {
        ParsePipeline pipeline = Counting("print 1;");
        Assert.Equal("nothing yet", pipeline.Stages);
        Assert.NotNull(pipeline.Info);
        Assert.Equal((0, 0, 0), (_reads, _lexes, _parses));
    }

    [Fact]
    public void Reading_the_tokens_does_not_parse()
    {
        ParsePipeline pipeline = Counting("print 1;");
        Assert.Equal(4, pipeline.Tokens.Count); // print, 1, ;, end of input
        Assert.Equal((1, 1, 0), (_reads, _lexes, _parses));
        Assert.Equal("source, tokens", pipeline.Stages);
    }

    [Fact]
    public void Each_stage_runs_once_and_later_reads_reuse_it()
    {
        ParsePipeline pipeline = Counting("let x = 1; print x;");
        SyntaxTree tree = pipeline.Tree;
        Assert.Same(tree, pipeline.Tree);
        Assert.Same(tree.Tokens, pipeline.Tokens);
        Assert.Same(pipeline.Events, pipeline.Events);
        Assert.Same(tree.Diagnostics, pipeline.Diagnostics);
        Assert.Equal((1, 1, 1), (_reads, _lexes, _parses));
        Assert.Equal("source, tokens, tree", pipeline.Stages);
    }

    [Fact]
    public void Events_are_the_parsers_event_buffer()
    {
        ParsePipeline pipeline = CalcParser.Pipeline("print 1;");
        string dump = pipeline.Events.Dump(pipeline.Info.NodeKindName, pipeline.Info.TokenKindName,
            i => pipeline.Tokens.TextOf(i).ToString());
        Assert.StartsWith("0: Start Program\n1: Start PrintStmt\n2: Token Print #0 \"print\"\n", dump);
    }

    [Fact]
    public void Then_adds_a_lazy_stage_that_shares_the_earlier_ones()
    {
        ParsePipeline pipeline = Counting("print 1 + 2;");
        int transforms = 0;
        ParsePipeline<int> count = pipeline.Then(tree => { transforms++; return tree.Root.Green.ChildCount; });
        ParsePipeline<string> text = count.Then(n => $"{n} children");
        Assert.Equal((0, 0), (_parses, transforms));
        Assert.Equal("nothing yet", text.Stages);

        Assert.Equal("2 children", text.Result); // PrintStmt, EndOfInput
        Assert.Equal("2 children", text.Result);
        Assert.Equal(2, count.Result);
        Assert.Same(pipeline, text.Parse);
        Assert.Equal((1, 1), (_parses, transforms));
        Assert.Equal("source, tokens, tree, result", count.Stages);
    }

    [Fact]
    public void Format_gives_name_line_and_column()
    {
        ParsePipeline pipeline = CalcParser.Pipeline(SourceInput.FromText("print 1;\nprint 2", "two.calc"));
        Diagnostic d = Assert.Single(pipeline.Diagnostics);
        Assert.Equal("two.calc(2,8): error AL1002: " + d.Message, pipeline.Format(d));
    }

    [Fact]
    public void A_missing_file_fails_when_the_source_is_read_not_before()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".calc");
        ParsePipeline pipeline = CalcParser.Pipeline(SourceInput.FromFile(path));
        Assert.Equal(path, pipeline.Input.Name);
        Assert.Throws<FileNotFoundException>(() => pipeline.Tree);
        Assert.Equal("nothing yet", pipeline.Stages);
    }

    [Fact]
    public void A_file_and_a_reader_are_read_when_needed()
    {
        string path = Path.GetTempFileName();
        try
        {
            ParsePipeline pipeline = CalcParser.Pipeline(SourceInput.FromFile(path));
            File.WriteAllText(path, "print 3;");
            Assert.Equal("print 3;", pipeline.Source);
        }
        finally
        {
            File.Delete(path);
        }
        ParsePipeline fromReader = CalcParser.Pipeline(SourceInput.FromReader(new StringReader("print 4;")));
        Assert.Equal("<stdin>", fromReader.Input.Name);
        Assert.Empty(fromReader.Diagnostics);
    }

    [Fact]
    public void The_interpreter_gives_the_same_pipeline_as_the_generated_parser()
    {
        const string source = """{ "a": [1, true], "b": }""";
        ParsePipeline generated = JsonParser.Pipeline(source);
        ParsePipeline interpreted = GrammarInterpreter.Create<JsonParser>().Pipeline(SourceInput.FromText(source));
        var expected = new StringWriter();
        var actual = new StringWriter();
        generated.Tree.Dump(expected);
        interpreted.Tree.Dump(actual);
        Assert.Equal(expected.ToString(), actual.ToString());
        Assert.Equal(generated.Diagnostics, interpreted.Diagnostics);
    }

    [Theory]
    [InlineData("", 0, 1, 1)]
    [InlineData("ab\ncd", 1, 1, 2)]
    [InlineData("ab\ncd", 3, 2, 1)]
    [InlineData("ab\ncd", 5, 2, 3)]
    [InlineData("ab\n", 99, 2, 1)]
    public void Line_positions_are_one_based(string text, int offset, int line, int column) =>
        Assert.Equal(new LinePosition(line, column), LinePosition.Of(text, offset));
}
