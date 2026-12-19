using System;
using System.Collections.Generic;

namespace Alegria;

/// <summary>
/// The shape of a node's children as the grammar describes them, with the <c>.As("Name")</c>
/// labels in it (section 11). Typed wrappers find their labelled children by matching the
/// node's children against this shape; the parser and the tree know nothing of labels.
/// </summary>
/// <remarks>
/// <para>
/// Generated code builds one shape per node kind, once, from the factory methods below. Matching
/// walks the children left to right like a small LL(1) parser over child kinds: a choice takes
/// the first alternative whose FIRST set contains the current child and that matches cleanly
/// (falling back to the alternative that got furthest), loops run while their body can start.
/// </para>
/// <para>
/// Broken trees still match: error nodes are skipped, missing tokens are ordinary children (they
/// have a kind), and an element that is absent is simply not found, so its property returns null
/// or a missing token. Matching never throws.
/// </para>
/// </remarks>
public abstract class SyntaxShape
{
    private const int NodeBit = 0x10000;

    private protected SyntaxShape(int[] first, bool nullable)
    {
        First = first;
        Nullable = nullable;
    }

    // Child codes the shape can start with: token kinds as they are, node kinds with NodeBit set. Sorted.
    private protected int[] First { get; }

    private protected bool Nullable { get; }

    /// <summary>Matches nothing; the shape of nodes without labels.</summary>
    public static SyntaxShape Empty { get; } = new SeqShape(Array.Empty<SyntaxShape>());

    /// <summary>One token of one of the <paramref name="kinds"/>.</summary>
    public static SyntaxShape Token(params ushort[] kinds) => new ElementShape(Codes(kinds, 0), null);

    /// <summary>A token of <paramref name="kind"/> with the text <paramref name="text"/> (<c>Contextual("get")</c>).</summary>
    public static SyntaxShape Contextual(ushort kind, string text) =>
        new ElementShape(new int[] { kind }, text ?? throw new ArgumentNullException(nameof(text)));

    /// <summary>One child node of one of the <paramref name="kinds"/>.</summary>
    public static SyntaxShape Node(params ushort[] kinds) => new ElementShape(Codes(kinds, NodeBit), null);

    /// <summary>The <paramref name="items"/> one after the other.</summary>
    public static SyntaxShape Seq(params SyntaxShape[] items) => new SeqShape(items);

    /// <summary>One of the <paramref name="alternatives"/>.</summary>
    public static SyntaxShape Choice(params SyntaxShape[] alternatives) => new ChoiceShape(alternatives);

    /// <summary>Zero or more <paramref name="body"/>s (<c>Many</c> and <c>OneOrMore</c>).</summary>
    public static SyntaxShape Many(SyntaxShape body) => new ManyShape(body);

    /// <summary>An optional <paramref name="body"/>.</summary>
    public static SyntaxShape Optional(SyntaxShape body) => new OptionalShape(body);

    /// <summary>Elements with separators between them (<c>SeparatedBy</c>).</summary>
    public static SyntaxShape Separated(SyntaxShape element, SyntaxShape separator) => new SeparatedShape(element, separator);

    /// <summary>Everything <paramref name="body"/> matches belongs to label <paramref name="label"/>.</summary>
    public static SyntaxShape Label(int label, SyntaxShape body) => new LabelShape(label, body);

    /// <summary>Matches the children of <paramref name="node"/> against this shape.</summary>
    /// <param name="node">The node.</param>
    /// <param name="labelCount">Number of labels (label ids are 0 to <paramref name="labelCount"/> - 1).</param>
    public SyntaxShapeMatch Match(SyntaxNode node, int labelCount)
    {
        ArgumentNullException.ThrowIfNull(node);
        var matcher = new Matcher(node.Green);
        Run(matcher);
        return matcher.Result(node, labelCount);
    }

    // Returns true when the shape matched cleanly (no required element absent).
    private protected abstract bool Run(Matcher m);

    private static int[] Codes(ushort[] kinds, int bit)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        var codes = new int[kinds.Length];
        for (int i = 0; i < kinds.Length; i++) codes[i] = kinds[i] | bit;
        Array.Sort(codes);
        return codes;
    }

    private protected static int[] Union(IEnumerable<SyntaxShape> shapes, bool untilNotNullable)
    {
        var set = new SortedSet<int>();
        foreach (SyntaxShape s in shapes)
        {
            set.UnionWith(s.First);
            if (untilNotNullable && !s.Nullable) break;
        }
        var array = new int[set.Count];
        set.CopyTo(array);
        return array;
    }

    private protected sealed class Matcher
    {
        private readonly GreenNode _green;
        private readonly List<(int Label, int Child, bool Separator)> _records = new();
        private readonly List<(int Label, int SeparatorDepth)> _active = new();
        private int _separatorDepth;

        public Matcher(GreenNode green) => _green = green;

        public int Pos;

        public int RecordCount => _records.Count;

        public void Restore(int pos, int records)
        {
            Pos = pos;
            _records.RemoveRange(records, _records.Count - records);
        }

        // Skips error nodes, then tells whether the current child can start a shape with FIRST set `first`.
        public bool At(int[] first)
        {
            SkipErrors();
            return Pos < _green.ChildCount && Array.BinarySearch(first, Code(_green.GetChild(Pos))) >= 0;
        }

        public bool TryElement(int[] codes, string? text)
        {
            if (!At(codes))
                return false;
            if (text != null && (_green.GetChild(Pos) is not GreenToken token || token.Text != text))
                return false;
            foreach ((int label, int depth) in _active)
                _records.Add((label, Pos, _separatorDepth > depth));
            Pos++;
            return true;
        }

        public void PushLabel(int label) => _active.Add((label, _separatorDepth));

        public void PopLabel() => _active.RemoveAt(_active.Count - 1);

        public void EnterSeparator() => _separatorDepth++;

        public void ExitSeparator() => _separatorDepth--;

        public void SkipErrors()
        {
            while (Pos < _green.ChildCount && _green.GetChild(Pos) is GreenNode { Kind: GrammarInfo.ErrorNodeKind })
                Pos++;
        }

        private static int Code(GreenElement e) => e.IsToken ? e.Kind : e.Kind | NodeBit;

        public SyntaxShapeMatch Result(SyntaxNode node, int labelCount)
        {
            SkipErrors();
            int unmatched = 0;
            var used = new bool[_green.ChildCount];
            for (int i = 0; i < Pos; i++) used[i] = true;
            for (int i = 0; i < _green.ChildCount; i++)
                if (!used[i] && !(_green.GetChild(i) is GreenNode { Kind: GrammarInfo.ErrorNodeKind }))
                    unmatched++;

            var children = new int[labelCount][];
            var separators = new bool[labelCount][];
            var counts = new int[labelCount];
            foreach (var r in _records)
                if (r.Label >= 0 && r.Label < labelCount) counts[r.Label]++;
            for (int l = 0; l < labelCount; l++)
            {
                children[l] = counts[l] == 0 ? Array.Empty<int>() : new int[counts[l]];
                separators[l] = counts[l] == 0 ? Array.Empty<bool>() : new bool[counts[l]];
                counts[l] = 0;
            }
            foreach (var r in _records)
            {
                if (r.Label < 0 || r.Label >= labelCount) continue;
                children[r.Label][counts[r.Label]] = r.Child;
                separators[r.Label][counts[r.Label]++] = r.Separator;
            }
            return new SyntaxShapeMatch(node, children, separators, unmatched);
        }
    }

    private sealed class ElementShape : SyntaxShape
    {
        private readonly string? _text;

        public ElementShape(int[] codes, string? text) : base(codes, false) => _text = text;

        private protected override bool Run(Matcher m) => m.TryElement(First, _text);
    }

    private sealed class SeqShape : SyntaxShape
    {
        private readonly SyntaxShape[] _items;

        public SeqShape(SyntaxShape[] items)
            : base(Union(items, untilNotNullable: true), Array.TrueForAll(items, i => i.Nullable)) => _items = items;

        private protected override bool Run(Matcher m)
        {
            bool clean = true;
            foreach (SyntaxShape item in _items)
                clean &= item.Run(m);
            return clean;
        }
    }

    private sealed class ChoiceShape : SyntaxShape
    {
        private readonly SyntaxShape[] _alternatives;

        public ChoiceShape(SyntaxShape[] alternatives)
            : base(Union(alternatives, untilNotNullable: false), Array.Exists(alternatives, a => a.Nullable)) => _alternatives = alternatives;

        private protected override bool Run(Matcher m)
        {
            m.SkipErrors();
            int pos = m.Pos, records = m.RecordCount;
            int best = -1, bestProgress = -1;
            bool bestClean = false;
            for (int i = 0; i < _alternatives.Length; i++)
            {
                SyntaxShape alternative = _alternatives[i];
                if (!alternative.Nullable && !m.At(alternative.First))
                    continue;
                m.Restore(pos, records);
                bool clean = alternative.Run(m);
                int progress = m.Pos - pos;
                if (clean && progress > 0)
                    return true; // first clean alternative that consumed something
                // Otherwise prefer progress, then cleanliness.
                if (progress > bestProgress || (progress == bestProgress && clean && !bestClean))
                {
                    best = i;
                    bestProgress = progress;
                    bestClean = clean;
                }
            }
            m.Restore(pos, records);
            if (best < 0)
                return false;
            return _alternatives[best].Run(m);
        }
    }

    private sealed class ManyShape : SyntaxShape
    {
        private readonly SyntaxShape _body;

        public ManyShape(SyntaxShape body) : base(body.First, true) => _body = body;

        private protected override bool Run(Matcher m)
        {
            bool clean = true;
            while (m.At(_body.First))
            {
                int pos = m.Pos, records = m.RecordCount;
                bool ok = _body.Run(m);
                if (m.Pos == pos)
                {
                    m.Restore(pos, records);
                    break;
                }
                clean &= ok;
            }
            return clean;
        }
    }

    private sealed class OptionalShape : SyntaxShape
    {
        private readonly SyntaxShape _body;

        public OptionalShape(SyntaxShape body) : base(body.First, true) => _body = body;

        private protected override bool Run(Matcher m)
        {
            if (!m.At(_body.First))
                return true;
            int pos = m.Pos, records = m.RecordCount;
            bool clean = _body.Run(m);
            if (m.Pos == pos)
            {
                m.Restore(pos, records);
                return true;
            }
            return clean;
        }
    }

    private sealed class SeparatedShape : SyntaxShape
    {
        private readonly SyntaxShape _element;
        private readonly SyntaxShape _separator;

        public SeparatedShape(SyntaxShape element, SyntaxShape separator)
            : base(Union(new[] { element, separator }, untilNotNullable: false), true)
        {
            _element = element;
            _separator = separator;
        }

        private protected override bool Run(Matcher m)
        {
            bool clean = true;
            while (true)
            {
                m.SkipErrors();
                int pos = m.Pos;
                if (m.At(_element.First))
                    clean &= _element.Run(m);
                if (m.At(_separator.First))
                {
                    m.EnterSeparator();
                    _separator.Run(m);
                    m.ExitSeparator();
                }
                else if (m.Pos == pos || !m.At(_element.First))
                {
                    break; // no separator, and no element right after this one (a missing separator)
                }
                if (m.Pos == pos)
                    break;
            }
            return clean;
        }
    }

    private sealed class LabelShape : SyntaxShape
    {
        private readonly int _label;
        private readonly SyntaxShape _body;

        public LabelShape(int label, SyntaxShape body) : base(body.First, body.Nullable)
        {
            _label = label;
            _body = body;
        }

        private protected override bool Run(Matcher m)
        {
            m.PushLabel(_label);
            bool clean = _body.Run(m);
            m.PopLabel();
            return clean;
        }
    }
}

/// <summary>
/// The result of matching a node's children against its <see cref="SyntaxShape"/>: for each label,
/// the children it covers, in source order.
/// </summary>
public sealed class SyntaxShapeMatch
{
    private readonly int[][] _children;
    private readonly bool[][] _separators;

    internal SyntaxShapeMatch(SyntaxNode node, int[][] children, bool[][] separators, int unmatched)
    {
        Node = node;
        _children = children;
        _separators = separators;
        UnmatchedCount = unmatched;
    }

    /// <summary>The node whose children were matched.</summary>
    public SyntaxNode Node { get; }

    /// <summary>
    /// Children, other than error nodes, that the shape did not account for. Zero for every node
    /// of a tree without errors; a debugging aid for broken trees.
    /// </summary>
    public int UnmatchedCount { get; }

    /// <summary>Number of children labelled <paramref name="label"/>.</summary>
    public int Count(int label) => _children[label].Length;

    /// <summary>Index (in <see cref="SyntaxNode.ChildNodesAndTokens"/>) of the <paramref name="i"/>-th child labelled <paramref name="label"/>.</summary>
    public int ChildIndex(int label, int i) => _children[label][i];

    /// <summary>True when that child is a separator of a labelled <c>SeparatedBy</c>.</summary>
    public bool IsSeparator(int label, int i) => _separators[label][i];
}
