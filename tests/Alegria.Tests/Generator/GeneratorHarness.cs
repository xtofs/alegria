extern alias Generator;

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Gen = Generator::Alegria.Generator;

namespace Alegria.Tests.Generator;

/// <summary>Builds compilations of DSL sources and runs the Alegria generator over them.</summary>
internal static class GeneratorHarness
{
    private static readonly Lazy<ImmutableArray<MetadataReference>> References = new(() =>
    {
        var refs = new List<MetadataReference>();
        string tpa = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        foreach (string path in tpa.Split(Path.PathSeparator))
        {
            string name = Path.GetFileNameWithoutExtension(path);
            if (name.StartsWith("System.", StringComparison.Ordinal) || name is "System" or "mscorlib" or "netstandard")
                refs.Add(MetadataReference.CreateFromFile(path));
        }
        refs.Add(MetadataReference.CreateFromFile(typeof(TokenBuffer).Assembly.Location));
        return refs.ToImmutableArray();
    });

    public static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.CSharp12);

    public static string RepoRoot
    {
        get
        {
            string dir = AppContext.BaseDirectory;
            while (!File.Exists(Path.Combine(dir, "Alegria.slnx")))
                dir = Path.GetDirectoryName(dir) ?? throw new InvalidOperationException("repository root not found");
            return dir;
        }
    }

    /// <summary>The hand-written source files of a sample (no generated or obj files).</summary>
    public static IEnumerable<(string Path, string Text)> SampleSources(string sample) =>
        Directory.GetFiles(Path.Combine(RepoRoot, "samples", sample), "*.cs")
            .OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => (f, File.ReadAllText(f)));

    public static CSharpCompilation Compile(IEnumerable<(string Path, string Text)> sources) =>
        CSharpCompilation.Create("GrammarUnderTest",
            sources.Select(s => CSharpSyntaxTree.ParseText(s.Text, ParseOptions, s.Path)),
            References.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    public static CSharpCompilation Compile(params string[] sources)
    {
        var files = sources.Select((s, i) => ($"/src/File{i}_{(uint)s.GetHashCode():x8}.cs", s)).ToArray();
        foreach (var (path, text) in files) Texts[path] = text;
        return Compile(files);
    }

    public static GeneratorDriver Driver() =>
        CSharpGeneratorDriver.Create(
            new[] { new Gen.ParserGenerator().AsSourceGenerator() },
            parseOptions: ParseOptions,
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));

    public static GeneratorRunResult Run(Compilation compilation) =>
        Driver().RunGenerators(compilation).GetRunResult().Results.Single();

    /// <summary>Generator diagnostics only (the compilation of a snippet may have unrelated errors).</summary>
    public static string[] DiagnosticIds(params string[] sources) =>
        Run(Compile(sources)).Diagnostics.Select(d => d.Id).OrderBy(i => i, StringComparer.Ordinal).ToArray();

    public static Microsoft.CodeAnalysis.Diagnostic[] Diagnostics(params string[] sources) => Run(Compile(sources)).Diagnostics.ToArray();

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Texts = new();

    /// <summary>The source text a diagnostic points at (snippet files are recorded by <see cref="Compile(string[])"/>).</summary>
    public static string TextAt(Microsoft.CodeAnalysis.Diagnostic d)
    {
        string text = Texts[d.Location.GetLineSpan().Path];
        return text.Substring(d.Location.SourceSpan.Start, d.Location.SourceSpan.Length);
    }

    public static INamedTypeSymbol Type(Compilation compilation, string metadataName) =>
        compilation.GetTypeByMetadataName(metadataName) ?? throw new InvalidOperationException(metadataName + " not found");
}
