using static CODE.Compiler.CodeParser;

namespace CODE.Compiler;

// Membership and the address of a particular subobject are separate facts.
public abstract record Formula
{
    public sealed record Named(ClassDef Type) : Formula
    {
        public override string ToString() => Type.Name;
    }
    public sealed record Not(Formula Operand) : Formula
    {
        public override string ToString() => "!" + Operand;
    }
    public sealed record Pair(Formula Left, Formula Right, bool And) : Formula
    {
        public override string ToString() => $"({Left}{(And ? "&" : "|")}{Right})";
    }

    public static Formula Of(CodeType type) => type.Constraint ?? new Named(type.Class!);
    public CodeType AsType() => this is Named n ? n.Type.Type : new(Kind.Object, null, this);
    public bool Matches(ClassDef actual) => this switch
    {
        Named n => actual.Root.Tree().Any(v => v.Class == n.Type),
        Not n => !n.Operand.Matches(actual),
        Pair p => p.And ? p.Left.Matches(actual) && p.Right.Matches(actual) :
            p.Left.Matches(actual) || p.Right.Matches(actual),
        _ => false
    };

    // Enumerate conjunctions lazily, pushing negations through the tree.
    public record struct Fact(ClassDef Type, bool Negative);
    IEnumerable<Fact[]> Expand(bool negative)
    {
        if (this is Named n) return [new Fact[] { new(n.Type, negative) }];
        if (this is Not neg) return neg.Operand.Expand(!negative);
        var pair = (Pair)this;
        var left = pair.Left.Expand(negative);
        var right = pair.Right.Expand(negative);
        return pair.And == negative ? left.Concat(right) :
            left.SelectMany(a => right.Select(b => a.Concat(b).Distinct().ToArray()));
    }
    public record Alternative(ClassDef[] Types, Fact[] Facts)
    {
        public bool Matches(ClassDef cls) => Facts.All(f => new Named(f.Type).Matches(cls) != f.Negative);
    }
    public IEnumerable<Alternative> Alternatives()
    {
        foreach (var clause in Expand(false))
        {
            var positive = clause.Where(f => !f.Negative).Select(f => f.Type).ToArray();
            if (clause.Any(f => f.Negative && positive.Any(c => new Named(f.Type).Matches(c)))) continue;
            yield return new(positive.Where(c => !positive.Any(d => d != c && new Named(c).Matches(d))).ToArray(), clause);
        }
    }
    public bool Implies(Formula target) => !new Pair(this, new Not(target), true).Alternatives().Any();
    public IEnumerable<ClassDef> Names() => this switch
    {
        Named n => [n.Type],
        Not n => n.Operand.Names(),
        Pair p => p.Left.Names().Union(p.Right.Names()),
        _ => []
    };
}

public sealed partial class Compilation
{
    CodeType ResolveType(SpecContext syntax, string scope, Location at)
    {
        CodeType Atom(AtomContext atom)
        {
            if (atom.spec() is { } nested) return ResolveType(nested, scope, at);
            if (atom.atom() is { } child) return new Formula.Not(Object(Atom(child))).AsType();
            var name = ExpandName(scope, atom.path().GetText(), at, out var alias);
            if (alias?.Type is { } t) return t;
            if (types.TryGetValue(name, out var kind)) return kind;
            return ResolveClass(scope, atom.path().GetText(), at).Type;
        }
        Formula Object(CodeType t) => t.Tag == Kind.Object ? Formula.Of(t) :
            throw new BindingError(new(at, "Boolean constraints require class types"));
        CodeType Combine(IEnumerable<CodeType> parts, bool and) =>
            parts.Aggregate((a, b) => new Formula.Pair(Object(a), Object(b), and).AsType());
        var result = Combine(syntax.term().Select(t => Combine(t.atom().Select(Atom), true)), false);
        if (result.Constraint is { } constraint) constraints.TryAdd(constraint, at);
        return result;
    }
    readonly Dictionary<Formula, Location> constraints = [];
}
