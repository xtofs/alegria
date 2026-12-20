using System;
using System.Collections.Generic;
using System.Linq;
using Alegria.Grammar;
using IR = Alegria.Grammar;

namespace Alegria.Generator;

/// <summary>
/// Emits the typed layer of section 11 into <c>&lt;Parser&gt;.Syntax.g.cs</c>: one wrapper class per
/// node kind with a property per <c>.As("Name")</c> label, one interface per hidden or Pratt rule
/// (the "common base" of a choice of rules), the parser's <c>Wrap</c> factory, and the visitor,
/// walker and rewriter.
/// </summary>
/// <remarks>
/// Labels are not recorded in the tree. Each wrapper carries the shape of its node's children
/// (the rule body as child kinds, with labels) and finds a labelled child by matching the
/// children against it at run time (<c>Alegria.SyntaxShape</c>). Hidden rules are inlined into
/// that shape, other rules are one child node, a Pratt rule is one child of any of its node kinds.
/// </remarks>
internal sealed class SyntaxEmitter
{
    private const string Rt = "global::Alegria.";

    private readonly ParserTarget _target;
    private readonly GrammarAnalysis _analysis;
    private readonly CodeWriter _w = new();
    private readonly Dictionary<string, List<string>> _prattKinds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Sh>> _kindShapes = new(StringComparer.Ordinal);
    private readonly List<Group> _groups = new();

    private SyntaxEmitter(ParserTarget target, GrammarAnalysis analysis)
    {
        _target = target;
        _analysis = analysis;
    }

    public static string Emit(ParserTarget target, GrammarAnalysis analysis) => new SyntaxEmitter(target, analysis).Emit();

    private GrammarModel Grammar => _analysis.Grammar;

    private string P => _target.ClassName;

    /// <summary>Prefix of the visitor, walker and rewriter: the parser name without a trailing "Parser".</summary>
    private string Prefix => P.Length > "Parser".Length && P.EndsWith("Parser", StringComparison.Ordinal) ? P.Substring(0, P.Length - "Parser".Length) : P;

    // ---- shapes ---------------------------------------------------------------------------

    private abstract class Sh { }

    private sealed class ShElem : Sh
    {
        public readonly List<string> Tokens = new();
        public readonly List<string> Nodes = new();
        public string? Text;
    }

    private sealed class ShSeq : Sh
    {
        public ShSeq(List<Sh> items) => Items = items;
        public List<Sh> Items { get; }
    }

    private sealed class ShChoice : Sh
    {
        public ShChoice(List<Sh> alternatives) => Alternatives = alternatives;
        public List<Sh> Alternatives { get; }
    }

    private sealed class ShMany : Sh
    {
        public ShMany(Sh body) => Body = body;
        public Sh Body { get; }
    }

    private sealed class ShOptional : Sh
    {
        public ShOptional(Sh body) => Body = body;
        public Sh Body { get; }
    }

    private sealed class ShSeparated : Sh
    {
        public ShSeparated(Sh element, Sh separator) { Element = element; Separator = separator; }
        public Sh Element { get; }
        public Sh Separator { get; }
    }

    private sealed class ShLabel : Sh
    {
        public ShLabel(string name, Sh body, string? group) { Name = name; Body = body; Group = group; }
        public string Name { get; }
        public Sh Body { get; }
        public string? Group { get; } // hidden or Pratt rule the label refers to, preferred as its type
    }

    private static readonly Sh Empty = new ShSeq(new List<Sh>());

    private sealed class Group
    {
        public Group(string rule, HashSet<string> members) { Rule = rule; Members = members; }
        public string Rule { get; }
        public string Interface => "I" + Rule + "Syntax";
        public HashSet<string> Members { get; }
    }

    private void BuildModel()
    {
        foreach (RuleModel r in Grammar.Rules)
            if (r.Body is Pratt p)
                _prattKinds[r.Name] = PrattKinds(r.Name, p);

        foreach (RuleModel r in Grammar.Rules)
        {
            if (r.Body is Pratt pratt)
                AddPrattShapes(r, pratt);
            else if (!r.ProducesNoNode)
                AddShape(r.Name, r.Body is LeftRecursive lr
                    ? new ShChoice(new List<Sh> { new ShSeq(new List<Sh> { Node(r.Name), Build(lr.Tail) }), Build(lr.Seed) })
                    : Build(r.Body));
            foreach (InlineNode n in InlineNodes(r.Body))
                AddShape(n.Kind, Build(n.Body));
        }

        foreach (RuleModel r in Grammar.Rules)
        {
            HashSet<string>? members = null;
            if (r.Body is Pratt)
                members = new HashSet<string>(_prattKinds[r.Name], StringComparer.Ordinal);
            else if ((r.Flags & RuleFlags.Hidden) != 0)
                members = new HashSet<string>(Kinds(Build(r.Body)).Nodes, StringComparer.Ordinal);
            if (members is { Count: > 0 })
                _groups.Add(new Group(r.Name, members));
        }
    }

    private void AddShape(string kind, Sh shape)
    {
        if (!_kindShapes.TryGetValue(kind, out List<Sh>? list))
            _kindShapes[kind] = list = new List<Sh>();
        list.Add(shape);
    }

    private List<string> PrattKinds(string rule, Pratt p)
    {
        var kinds = new List<string>();
        foreach (Expr alt in GrammarAnalysis.PrattAlternatives(p))
            if (GrammarAnalysis.Unlabel(alt) is InlineNode n && !kinds.Contains(n.Kind))
                kinds.Add(n.Kind);
        if (p.Operators.Any(o => o.Kind == PrattOperatorKind.Prefix)) kinds.Add(PrattNodeKinds.Prefix(rule));
        if (p.Operators.Any(o => o.Kind == PrattOperatorKind.Postfix)) kinds.Add(PrattNodeKinds.Postfix(rule));
        if (p.Operators.Any(o => o.Kind is PrattOperatorKind.InfixLeft or PrattOperatorKind.InfixRight)) kinds.Add(PrattNodeKinds.Binary(rule));
        if (GrammarAnalysis.PrattAlternatives(p).Any(a => GrammarAnalysis.Unlabel(a) is not InlineNode)) kinds.Add(PrattNodeKinds.Primary(rule));
        return kinds;
    }

    private void AddPrattShapes(RuleModel rule, Pratt p)
    {
        List<string> operand = _prattKinds[rule.Name];
        ShElem Operand() => Nodes(operand);
        ShElem Operators(Func<PrattOperatorKind, bool> which)
        {
            var e = new ShElem();
            foreach (PrattOperator op in p.Operators)
                if (which(op.Kind))
                    foreach (string t in op.Tokens)
                        if (!e.Tokens.Contains(t)) e.Tokens.Add(t);
            return e;
        }

        if (operand.Contains(PrattNodeKinds.Prefix(rule.Name)))
            AddShape(PrattNodeKinds.Prefix(rule.Name), new ShSeq(new List<Sh>
            {
                new ShLabel("Operator", Operators(k => k == PrattOperatorKind.Prefix), null),
                new ShLabel("Operand", Operand(), rule.Name),
            }));
        if (operand.Contains(PrattNodeKinds.Binary(rule.Name)))
            AddShape(PrattNodeKinds.Binary(rule.Name), new ShSeq(new List<Sh>
            {
                new ShLabel("Left", Operand(), rule.Name),
                new ShLabel("Operator", Operators(k => k is PrattOperatorKind.InfixLeft or PrattOperatorKind.InfixRight), null),
                new ShLabel("Right", Operand(), rule.Name),
            }));
        if (operand.Contains(PrattNodeKinds.Postfix(rule.Name)))
            AddShape(PrattNodeKinds.Postfix(rule.Name), new ShSeq(new List<Sh>
            {
                new ShLabel("Operand", Operand(), rule.Name),
                new ShLabel("Operator", Operators(k => k == PrattOperatorKind.Postfix), null),
            }));

        List<Expr> primaries = GrammarAnalysis.PrattAlternatives(p).Where(a => GrammarAnalysis.Unlabel(a) is not InlineNode).ToList();
        if (primaries.Count > 0)
        {
            Sh choice = Choice(primaries.Select(Build).ToList());
            // Without labels of its own, a primary gets one: Value, the whole primary.
            bool labelled = primaries.Any(a => Walk(a).Any(e => e is Labeled));
            AddShape(PrattNodeKinds.Primary(rule.Name), labelled ? choice : new ShLabel("Value", choice, null));
        }
    }

    private ShElem Node(string kind)
    {
        var e = new ShElem();
        e.Nodes.Add(kind);
        return e;
    }

    private static ShElem Nodes(IEnumerable<string> kinds)
    {
        var e = new ShElem();
        e.Nodes.AddRange(kinds);
        return e;
    }

    private static ShElem Token(string name)
    {
        var e = new ShElem();
        e.Tokens.Add(name);
        return e;
    }

    private static Sh Choice(List<Sh> alternatives)
    {
        if (alternatives.Count == 1)
            return alternatives[0];
        // A choice of single tokens or single nodes is one element: Token(A) | Token(B) -> S.Token(A, B).
        if (alternatives.All(a => a is ShElem { Text: null }))
        {
            var merged = new ShElem();
            foreach (ShElem e in alternatives.Cast<ShElem>())
            {
                foreach (string t in e.Tokens) if (!merged.Tokens.Contains(t)) merged.Tokens.Add(t);
                foreach (string n in e.Nodes) if (!merged.Nodes.Contains(n)) merged.Nodes.Add(n);
            }
            return merged;
        }
        return new ShChoice(alternatives);
    }

    private Sh Build(Expr e) => Build(e, new HashSet<string>(StringComparer.Ordinal));

    private Sh Build(Expr e, HashSet<string> hidden)
    {
        switch (e)
        {
            case TokenRef t:
                return Token(t.Name);
            case Contextual c:
                if (_analysis.KeywordsToken is null) return Empty;
                ShElem contextual = Token(_analysis.KeywordsToken.Name);
                contextual.Text = c.Text;
                return contextual;
            case IR.EndOfInput:
                return Token(_analysis.EndOfInputToken.Name);
            case RuleRef r:
            {
                RuleModel rule = _analysis.Rule(r.Name);
                if (rule.Body is Pratt)
                    return Nodes(_prattKinds[rule.Name]);
                if ((rule.Flags & RuleFlags.Hidden) == 0)
                    return Node(rule.Name);
                if (!hidden.Add(rule.Name))
                    return Empty; // a hidden rule that reaches itself without a node in between
                Sh inlined = Build(rule.Body, hidden);
                hidden.Remove(rule.Name);
                return inlined;
            }
            case InlineNode n:
                return Node(n.Kind);
            case Seq s:
            {
                List<Sh> items = s.Items.Select(x => Build(x, hidden)).Where(x => !ReferenceEquals(x, Empty)).ToList();
                return items.Count == 1 ? items[0] : new ShSeq(items);
            }
            case IR.Choice c:
                return Choice(c.Alternatives.Select(x => Build(x, hidden)).ToList());
            case Repeat r:
                return new ShMany(Build(r.Body, hidden));
            case IR.Optional o:
                return new ShOptional(Build(o.Body, hidden));
            case Separated s:
                return new ShSeparated(Build(s.Element, hidden), Build(s.Separator, hidden));
            case Labeled l:
                return new ShLabel(l.Name, Build(l.Body, hidden), GroupHint(l.Body));
            case Try t:
                return Build(t.Body, hidden);
            default: // Predicate (consumes nothing), External (hand-written, unknown shape)
                return Empty;
        }
    }

    private string? GroupHint(Expr e)
    {
        while (true)
        {
            switch (e)
            {
                case Labeled l: e = l.Body; continue;
                case IR.Optional o: e = o.Body; continue;
                case Try t: e = t.Body; continue;
                case Repeat r: e = r.Body; continue;
                case Separated s: e = s.Element; continue;
                case RuleRef r:
                    RuleModel rule = _analysis.Rule(r.Name);
                    return rule.Body is Pratt || (rule.Flags & RuleFlags.Hidden) != 0 ? rule.Name : null;
                default:
                    return null;
            }
        }
    }

    private static IEnumerable<InlineNode> InlineNodes(Expr e) => Walk(e).OfType<InlineNode>();

    private static IEnumerable<Expr> Walk(Expr e)
    {
        yield return e;
        foreach (Expr child in GrammarAnalysis.Children(e))
            foreach (Expr x in Walk(child))
                yield return x;
    }

    private static (List<string> Tokens, List<string> Nodes) Kinds(Sh shape)
    {
        var tokens = new List<string>();
        var nodes = new List<string>();
        Collect(shape);
        return (tokens, nodes);

        void Collect(Sh s)
        {
            switch (s)
            {
                case ShElem e:
                    foreach (string t in e.Tokens) if (!tokens.Contains(t)) tokens.Add(t);
                    foreach (string n in e.Nodes) if (!nodes.Contains(n)) nodes.Add(n);
                    break;
                case ShSeq q: q.Items.ForEach(Collect); break;
                case ShChoice c: c.Alternatives.ForEach(Collect); break;
                case ShMany m: Collect(m.Body); break;
                case ShOptional o: Collect(o.Body); break;
                case ShSeparated p: Collect(p.Element); Collect(p.Separator); break;
                case ShLabel l: Collect(l.Body); break;
            }
        }
    }

    // ---- labels ---------------------------------------------------------------------------

    private sealed class Label
    {
        public Label(string name, int id) { Name = name; Id = id; }
        public string Name { get; }
        public int Id { get; }
        public int Occurrences;
        public bool Optional, List, Separated;
        public readonly List<string> Tokens = new();
        public readonly List<string> Nodes = new();
        public readonly List<string> Groups = new();
    }

    private static List<Label> Labels(Sh shape)
    {
        var labels = new List<Label>();
        Visit(shape, optional: false, list: false);
        return labels;

        void Visit(Sh s, bool optional, bool list)
        {
            switch (s)
            {
                case ShLabel l:
                {
                    Label? label = labels.FirstOrDefault(x => x.Name == l.Name);
                    if (label == null) labels.Add(label = new Label(l.Name, labels.Count));
                    label.Occurrences++;
                    label.Optional |= optional;
                    label.List |= list;
                    Sh body = l.Body is ShOptional o ? o.Body : l.Body;
                    if (body is ShSeparated sep)
                    {
                        label.List = label.Separated = true;
                        body = sep.Element;
                    }
                    else if (body is ShMany)
                    {
                        label.List = true;
                    }
                    (List<string> tokens, List<string> nodes) = Kinds(body);
                    foreach (string t in tokens) if (!label.Tokens.Contains(t)) label.Tokens.Add(t);
                    foreach (string n in nodes) if (!label.Nodes.Contains(n)) label.Nodes.Add(n);
                    if (l.Group != null && !label.Groups.Contains(l.Group)) label.Groups.Add(l.Group);
                    Visit(l.Body, optional, list);
                    break;
                }
                case ShSeq q: foreach (Sh x in q.Items) Visit(x, optional, list); break;
                case ShChoice c: foreach (Sh x in c.Alternatives) Visit(x, true, list); break;
                case ShMany m: Visit(m.Body, true, true); break;
                case ShOptional o: Visit(o.Body, true, list); break;
                case ShSeparated p: Visit(p.Element, true, true); Visit(p.Separator, true, true); break;
            }
        }
    }

    private enum Category { Token, Node, Element }

    private static Category CategoryOf(Label l) =>
        l.Nodes.Count == 0 && l.Tokens.Count > 0 ? Category.Token
        : l.Tokens.Count == 0 && l.Nodes.Count > 0 ? Category.Node
        : Category.Element;

    /// <summary>C# type of a node set: the wrapper class, the smallest group interface containing it, or SyntaxWrapper.</summary>
    private string NodeType(List<string> nodes, List<string> hints, out bool concrete)
    {
        concrete = nodes.Count == 1;
        if (concrete)
            return nodes[0] + "Syntax";
        foreach (string hint in hints)
        {
            Group? g = _groups.FirstOrDefault(x => x.Rule == hint);
            if (g != null && nodes.All(g.Members.Contains)) return g.Interface;
        }
        Group? smallest = _groups.Where(g => nodes.All(g.Members.Contains)).OrderBy(g => g.Members.Count).FirstOrDefault();
        return smallest?.Interface ?? Rt + "SyntaxWrapper";
    }

    // ---- emission -------------------------------------------------------------------------

    private string Emit()
    {
        BuildModel();
        IReadOnlyList<string> kinds = _analysis.NodeKinds;

        _w.Line("// <auto-generated/>");
        _w.Line($"// Generated by Alegria from the rules of {P}: typed wrappers, visitor, walker and rewriter (section 11).");
        _w.Line("// Do not edit; change the grammar instead.");
        _w.Line("#nullable enable");
        _w.Line($"using K = {_target.TokenEnum};");
        _w.Line("using S = global::Alegria.SyntaxShape;");
        _w.Line();
        if (_target.Namespace.Length > 0)
        {
            _w.Line("namespace " + _target.Namespace);
            _w.Open();
        }

        EmitWrapFactory(kinds);
        foreach (Group g in _groups)
            EmitGroup(g, kinds);
        foreach (string kind in kinds)
            EmitWrapper(kind);
        EmitVisitor(kinds);
        EmitWalker(kinds);
        EmitRewriter(kinds);

        if (_target.Namespace.Length > 0)
            _w.Close();
        return _w.ToString();
    }

    private void EmitWrapFactory(IReadOnlyList<string> kinds)
    {
        _w.Line($"partial class {P}");
        _w.Open();
        _w.Line("/// <summary>");
        _w.Line("/// The typed wrapper of <paramref name=\"node\"/> (cached on the node), or null for null or a kind");
        _w.Line("/// this grammar does not have. Use <c>node.As&lt;T&gt;()</c> when the wrapper type is known.");
        _w.Line("/// </summary>");
        _w.Line($"public static {Rt}SyntaxWrapper? Wrap({Rt}SyntaxNode? node) => node is null ? null : (SyntaxKind)node.Kind switch");
        _w.Open();
        _w.Line($"SyntaxKind.Error => node.As<{Rt}ErrorSyntax>(),");
        foreach (string kind in kinds)
            _w.Line($"SyntaxKind.{kind} => node.As<{kind}Syntax>(),");
        _w.Line("_ => null,");
        _w.Dedent();
        _w.Line("};");
        _w.Close();
    }

    private void EmitGroup(Group g, IReadOnlyList<string> kinds)
    {
        _w.Line();
        string members = string.Join(", ", kinds.Where(g.Members.Contains).Select(k => $"<see cref=\"{k}Syntax\"/>"));
        _w.Line($"/// <summary>The node kinds of <c>{g.Rule}</c>: {members}.</summary>");
        _w.Line($"public interface {g.Interface} : {Rt}ISyntaxWrapper");
        _w.Open();
        _w.Close();
    }

    private void EmitWrapper(string kind)
    {
        Sh shape = _kindShapes.TryGetValue(kind, out List<Sh>? shapes) ? Choice(shapes) : Empty;
        List<Label> labels = Labels(shape);
        string cls = kind + "Syntax";
        var bases = new List<string> { Rt + "SyntaxWrapper", $"{Rt}ISyntaxWrapper<{cls}>" };
        bases.AddRange(_groups.Where(g => g.Members.Contains(kind)).Select(g => g.Interface));

        _w.Line();
        _w.Line($"/// <summary>Typed view of a <c>{kind}</c> node of <see cref=\"{P}\"/>.</summary>");
        _w.Line($"public sealed partial class {cls} : {string.Join(", ", bases)}");
        _w.Open();
        _w.Line($"private static readonly {Rt}SyntaxShape __Shape = {ShapeCode(shape, labels)};");
        _w.Line();
        _w.Line($"private {cls}({Rt}SyntaxNode syntax) : base(syntax) {{ }}");
        _w.Line();
        _w.Line($"static bool {Rt}ISyntaxWrapper<{cls}>.CanWrap(ushort kind) => kind == (ushort){P}.SyntaxKind.{kind};");
        _w.Line();
        _w.Line($"static {cls} {Rt}ISyntaxWrapper<{cls}>.Create({Rt}SyntaxNode node) => new(node);");
        _w.Line();
        _w.Line("/// <inheritdoc/>");
        _w.Line($"protected override {Rt}SyntaxShape Shape => __Shape;");
        _w.Line();
        _w.Line("/// <inheritdoc/>");
        _w.Line($"protected override int LabelCount => {labels.Count};");
        foreach (Label label in labels)
            EmitProperty(label);
        _w.Close();
    }

    private void EmitProperty(Label l)
    {
        Category category = CategoryOf(l);
        bool concrete = false;
        string element = category switch
        {
            Category.Token => Rt + "SyntaxToken",
            Category.Node => NodeType(l.Nodes, l.Groups, out concrete),
            _ => Rt + "SyntaxElement",
        };
        string what = string.Join(" or ", l.Tokens.Concat(l.Nodes));
        if (what.Length == 0) what = "nothing the grammar can produce";
        string type, getter;
        if (l.List)
        {
            string convert = category switch
            {
                Category.Token => "static e => e.AsToken",
                Category.Element => "static e => e",
                _ when concrete => $"static e => e.AsNode!.As<{element}>()!",
                _ => $"static e => ({P}.Wrap(e.AsNode!) as {element})!",
            };
            type = l.Separated ? $"{Rt}SeparatedSyntaxList<{element}>" : $"{Rt}SyntaxList<{element}>";
            getter = (l.Separated ? "GetSeparatedList" : "GetList") + $"<{element}>({l.Id}, {convert})";
            what = (l.Separated ? "separated list of " : "list of ") + what;
        }
        else if (category == Category.Token)
        {
            bool required = l.Occurrences == 1 && !l.Optional;
            type = required ? element : element + "?";
            getter = required ? $"GetToken({l.Id}, (ushort)K.{l.Tokens[0]})" : $"GetOptionalToken({l.Id})";
            if (required) what += "; a missing token if absent";
        }
        else if (category == Category.Node)
        {
            type = element + "?";
            getter = concrete ? $"GetNode({l.Id})?.As<{element}>()" : element == Rt + "SyntaxWrapper"
                ? $"{P}.Wrap(GetNode({l.Id}))"
                : $"{P}.Wrap(GetNode({l.Id})) as {element}";
        }
        else
        {
            type = element + "?";
            getter = $"GetElement({l.Id})";
        }
        _w.Line();
        _w.Line($"/// <summary><c>{l.Name}</c>: {what}.</summary>");
        _w.Line($"public {type} {l.Name} => {getter};");
    }

    private string ShapeCode(Sh shape, List<Label> labels)
    {
        switch (shape)
        {
            case ShElem e when e.Text != null:
                return $"S.Contextual((ushort)K.{e.Tokens[0]}, {RegexLexerEmitter.StringLiteral(e.Text)})";
            case ShElem e when e.Nodes.Count == 0:
                return "S.Token(" + string.Join(", ", e.Tokens.Select(t => "(ushort)K." + t)) + ")";
            case ShElem e when e.Tokens.Count == 0:
                return "S.Node(" + string.Join(", ", e.Nodes.Select(n => $"(ushort){P}.SyntaxKind.{n}")) + ")";
            case ShElem e:
                return "S.Choice(S.Token(" + string.Join(", ", e.Tokens.Select(t => "(ushort)K." + t)) + "), "
                       + "S.Node(" + string.Join(", ", e.Nodes.Select(n => $"(ushort){P}.SyntaxKind.{n}")) + "))";
            case ShSeq q when q.Items.Count == 0:
                return "S.Empty";
            case ShSeq q when q.Items.Count == 1:
                return ShapeCode(q.Items[0], labels);
            case ShSeq q:
                return "S.Seq(" + string.Join(", ", q.Items.Select(x => ShapeCode(x, labels))) + ")";
            case ShChoice c:
                return "S.Choice(" + string.Join(", ", c.Alternatives.Select(x => ShapeCode(x, labels))) + ")";
            case ShMany m:
                return "S.Many(" + ShapeCode(m.Body, labels) + ")";
            case ShOptional o:
                return "S.Optional(" + ShapeCode(o.Body, labels) + ")";
            case ShSeparated p:
                return "S.Separated(" + ShapeCode(p.Element, labels) + ", " + ShapeCode(p.Separator, labels) + ")";
            case ShLabel l:
                return $"S.Label({labels.First(x => x.Name == l.Name).Id}, {ShapeCode(l.Body, labels)})";
            default:
                return "S.Empty";
        }
    }

    // ---- visitor, walker, rewriter -----------------------------------------------------------

    private IEnumerable<(string Kind, string Wrapper, string Method)> Dispatch(IReadOnlyList<string> kinds) =>
        new[] { ("Error", Rt + "ErrorSyntax", "VisitError") }.Concat(kinds.Select(k => (k, k + "Syntax", "Visit" + k)));

    private void EmitSwitch(IReadOnlyList<string> kinds, string call, string defaultCall)
    {
        _w.Line($"switch (({P}.SyntaxKind)node.Syntax.Kind)");
        _w.Open();
        foreach ((string kind, string wrapper, string method) in Dispatch(kinds))
            _w.Line($"case {P}.SyntaxKind.{kind}: {string.Format(call, method, $"node.Syntax.As<{wrapper}>()!")}");
        _w.Line($"default: {defaultCall}");
        _w.Close();
    }

    private void EmitWrapOverride()
    {
        _w.Line();
        _w.Line("/// <inheritdoc/>");
        _w.Line($"protected override {Rt}SyntaxWrapper? Wrap({Rt}SyntaxNode node) => {P}.Wrap(node);");
    }

    private void EmitVisitor(IReadOnlyList<string> kinds)
    {
        _w.Line();
        _w.Line("/// <summary>");
        _w.Line($"/// Visitor over the typed wrappers of <see cref=\"{P}\"/>: one <c>VisitX</c> per node kind. The default");
        _w.Line("/// visits the child nodes and returns the last child's result (see <c>AggregateResult</c>).");
        _w.Line("/// </summary>");
        _w.Line("/// <typeparam name=\"TResult\">What each visit returns.</typeparam>");
        _w.Line($"public abstract class {Prefix}SyntaxVisitor<TResult> : {Rt}SyntaxVisitor<TResult>");
        _w.Open();
        _w.Line("/// <inheritdoc/>");
        _w.Line($"public override TResult? Visit({Rt}ISyntaxWrapper? node)");
        _w.Open();
        _w.Line("if (node is null) return DefaultResult;");
        EmitSwitch(kinds, "return {0}({1});", "return DefaultVisit(node);");
        _w.Close();
        EmitWrapOverride();
        foreach (string kind in kinds)
        {
            _w.Line();
            _w.Line($"/// <summary>Visits a <c>{kind}</c> node; the default visits its child nodes.</summary>");
            _w.Line($"public virtual TResult? Visit{kind}({kind}Syntax node) => DefaultVisit(node);");
        }
        _w.Close();
    }

    private void EmitWalker(IReadOnlyList<string> kinds)
    {
        _w.Line();
        _w.Line("/// <summary>");
        _w.Line($"/// Depth-first walker over a <see cref=\"{P}\"/> tree: one <c>VisitX</c> per node kind, plus");
        _w.Line("/// <c>VisitToken</c>. Call the base method from an override to keep descending.");
        _w.Line("/// </summary>");
        _w.Line($"public abstract class {Prefix}SyntaxWalker : {Rt}SyntaxWalker");
        _w.Open();
        _w.Line("/// <inheritdoc/>");
        _w.Line($"public override void Visit({Rt}ISyntaxWrapper? node)");
        _w.Open();
        _w.Line("if (node is null) return;");
        EmitSwitch(kinds, "{0}({1}); break;", "DefaultVisit(node); break;");
        _w.Close();
        EmitWrapOverride();
        foreach (string kind in kinds)
        {
            _w.Line();
            _w.Line($"/// <summary>Visits a <c>{kind}</c> node; the default visits its children.</summary>");
            _w.Line($"public virtual void Visit{kind}({kind}Syntax node) => DefaultVisit(node);");
        }
        _w.Close();
    }

    private void EmitRewriter(IReadOnlyList<string> kinds)
    {
        _w.Line();
        _w.Line("/// <summary>");
        _w.Line($"/// Rewriter over a <see cref=\"{P}\"/> tree: each <c>VisitX</c> returns the node's replacement (itself,");
        _w.Line("/// another node, or null to remove it). Unchanged subtrees are shared with the original tree.");
        _w.Line("/// </summary>");
        _w.Line($"public class {Prefix}SyntaxRewriter : {Rt}SyntaxRewriter");
        _w.Open();
        _w.Line("/// <inheritdoc/>");
        _w.Line($"public override {Rt}ISyntaxWrapper? Visit({Rt}ISyntaxWrapper? node)");
        _w.Open();
        _w.Line("if (node is null) return null;");
        EmitSwitch(kinds, "return {0}({1});", "return DefaultVisit(node);");
        _w.Close();
        EmitWrapOverride();
        foreach (string kind in kinds)
        {
            _w.Line();
            _w.Line($"/// <summary>Rewrites a <c>{kind}</c> node; the default rewrites its children.</summary>");
            _w.Line($"public virtual {Rt}ISyntaxWrapper? Visit{kind}({kind}Syntax node) => DefaultVisit(node);");
        }
        _w.Close();
    }
}
