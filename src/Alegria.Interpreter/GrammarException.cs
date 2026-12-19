using System;
using System.Collections.Generic;
using System.Linq;
using Alegria.Grammar;

namespace Alegria.Interpreter;

/// <summary>The grammar analysis found errors, so the grammar cannot be interpreted.</summary>
public sealed class GrammarException : Exception
{
    /// <summary>Creates the exception from the analysis diagnostics.</summary>
    public GrammarException(string grammar, IReadOnlyList<GrammarDiagnostic> diagnostics)
        : base($"Grammar '{grammar}' has errors:" + Environment.NewLine +
               string.Join(Environment.NewLine, diagnostics.Select(d => "  " + d)))
    {
        Diagnostics = diagnostics;
    }

    /// <summary>All diagnostics of the analysis, errors first.</summary>
    public IReadOnlyList<GrammarDiagnostic> Diagnostics { get; }
}
