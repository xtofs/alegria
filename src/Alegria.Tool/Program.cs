using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Alegria.Tool;

internal static class Program
{
    private const string Usage = """
        usage:
          alegria parse <grammar.dll> [<input-file> | - | --text "<source>"] [--parser <TypeName>] [--quiet]

        parse   Loads a grammar assembly, finds a parser (a public type with a public static
                SyntaxTree Parse(string) method), parses the input and prints the tree and the
                diagnostics. Reads standard input when the input is '-' or missing.
                Exit code: 0 without diagnostics, 1 with diagnostics, 2 on usage errors.

        eject, dump-ir and trace arrive in the grammar-file front-end milestone (M10).
        """;

    private static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            Console.WriteLine(Usage);
            return args.Length == 0 ? 2 : 0;
        }
        return args[0] switch
        {
            "parse" => Parse(args.AsSpan(1)),
            _ => Fail($"unknown command '{args[0]}'"),
        };
    }

    private static int Parse(ReadOnlySpan<string> args)
    {
        string? assemblyPath = null, inputPath = null, text = null, parserName = null;
        bool quiet = false;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--parser" when i + 1 < args.Length: parserName = args[++i]; break;
                case "--text" when i + 1 < args.Length: text = args[++i]; break;
                case "--quiet": quiet = true; break;
                default:
                    if (assemblyPath == null) assemblyPath = args[i];
                    else if (inputPath == null) inputPath = args[i];
                    else return Fail($"unexpected argument '{args[i]}'");
                    break;
            }
        }
        if (assemblyPath == null)
            return Fail("missing grammar assembly");
        if (!File.Exists(assemblyPath))
            return Fail($"assembly not found: {assemblyPath} (build the sample first)");

        Assembly assembly = Assembly.LoadFrom(Path.GetFullPath(assemblyPath));
        var parsers = FindParsers(assembly);
        if (parsers.Count == 0)
            return Fail($"no type in {assembly.GetName().Name} has a public static SyntaxTree Parse(string) method");

        MethodInfo parse;
        if (parserName != null)
        {
            parse = parsers.FirstOrDefault(p => p.DeclaringType!.Name == parserName || p.DeclaringType!.FullName == parserName)!;
            if (parse == null)
                return Fail($"no parser named '{parserName}'. Available: {string.Join(", ", parsers.Select(p => p.DeclaringType!.Name))}");
        }
        else if (parsers.Count == 1)
        {
            parse = parsers[0];
        }
        else
        {
            return Fail($"several parsers found, pick one with --parser: {string.Join(", ", parsers.Select(p => p.DeclaringType!.Name))}");
        }

        string name, source;
        if (text != null)
        {
            (name, source) = ("<text>", text);
        }
        else if (inputPath is null or "-")
        {
            (name, source) = ("<stdin>", Console.In.ReadToEnd());
        }
        else if (File.Exists(inputPath))
        {
            (name, source) = (inputPath, File.ReadAllText(inputPath));
        }
        else
        {
            return Fail($"input file not found: {inputPath}");
        }

        var tree = (SyntaxTree)parse.Invoke(null, [source])!;
        if (!quiet)
        {
            tree.WriteTo(Console.Out);
        }
        if (tree.Diagnostics.Count > 0)
        {
            Console.WriteLine();
        }
        foreach (Diagnostic d in tree.Diagnostics)
        {
            Console.WriteLine(d.Format(name, source));
        }
        if (quiet && tree.Diagnostics.Count == 0)
        {
            Console.WriteLine("ok");
        }
        return tree.Diagnostics.Count == 0 ? 0 : 1;
    }

    private static List<MethodInfo> FindParsers(Assembly assembly)
    {
        var result = new List<MethodInfo>();
        Type[] types;
        try { types = assembly.GetExportedTypes(); }
        catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray()!; }
        foreach (Type type in types)
        {
            MethodInfo? m = type.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static, [typeof(string)]);
            if (m != null && m.ReturnType == typeof(SyntaxTree))
                result.Add(m);
        }
        return result.OrderBy(m => m.DeclaringType!.FullName, StringComparer.Ordinal).ToList();
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine("alegria: " + message);
        Console.Error.WriteLine("run 'alegria --help' for usage");
        return 2;
    }
}
