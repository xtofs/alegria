using System.IO;
using System.Linq;
using Alegria;

namespace Demo.MiniC;

/// <summary>
/// Prints the declarations of a MiniC program, nested as in the source: a
/// <see cref="MiniCSyntaxWalker"/> that overrides only the kinds it cares about.
/// </summary>
/// <remarks>
/// The walker visits every node. An override decides whether to go on into the children: calling
/// the base method does, not calling it skips them. Broken code still has an outline: a missing
/// name is a missing token (<see cref="SyntaxToken.IsMissing"/>), a missing part is null.
/// </remarks>
public sealed class MiniCOutline : MiniCSyntaxWalker
{
    private readonly TextWriter _output;
    private readonly string _source;
    private int _depth;

    /// <summary>Creates an outline of <paramref name="source"/> that writes to <paramref name="output"/>.</summary>
    public MiniCOutline(string source, TextWriter output)
    {
        _source = source;
        _output = output;
    }

    /// <inheritdoc/>
    public override void VisitStructDecl(StructDeclSyntax node)
    {
        string fields = string.Join(", ", node.Fields.Select(f => $"{NameOf(f.Name)}: {NameOf(f.Type)}"));
        Write(node, $"struct {NameOf(node.Name)} {{ {fields} }}");
        // No base call: the fields are already printed.
    }

    /// <inheritdoc/>
    public override void VisitFnDecl(FnDeclSyntax node)
    {
        string parameters = node.Params is { } list
            ? string.Join(", ", list.Items.Select(p => $"{NameOf(p.Name)}: {NameOf(p.Type)}"))
            : "";
        string result = node.Result is { } type ? " -> " + NameOf(type) : "";
        Write(node, $"fn {NameOf(node.Name)}({parameters}){result}");

        _depth++;
        base.VisitFnDecl(node); // on into the body, to find the local variables
        _depth--;
    }

    /// <inheritdoc/>
    public override void VisitVarDecl(VarDeclSyntax node)
    {
        string type = node.Type is { } t ? ": " + NameOf(t) : "";
        Write(node, $"let {NameOf(node.Name)}{type}");
    }

    private void Write(SyntaxWrapper node, string text)
    {
        LinePosition at = LinePosition.Of(_source, node.Span.Start);
        _output.WriteLine($"{at.Line,4}  {new string(' ', 2 * _depth)}{text}");
    }

    private static string NameOf(SyntaxToken token) => token.IsMissing ? "?" : token.Text;
}
