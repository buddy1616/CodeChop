namespace CODE.Compiler;

public record Super(ClassDef Class, string? Alias, int Index)
{
    public string Label => Alias ?? Class.Name.Split('.').Last();
}

public record MethodChoice(View Path, Function Method);

// A view is an occurrence, not a class. Two occurrences of one declaration
// have different parents, offsets and potentially different final overrides.
public sealed class View
{
    public ClassDef Class { get; }
    public View? Parent { get; }
    public Super? Edge { get; }
    public View[] Children { get; }
    public string Label => Parent == null ? Class.Name : Parent.Label + "." + Edge!.Label;
    public string Id => Parent == null ? Class.Name : Parent.Id + "." + Edge!.Index;
    public Dictionary<Function, MethodChoice> Dispatch { get; } = [];

    public View(ClassDef cls, View? parent = null, Super? edge = null)
    {
        Class = cls;
        Parent = parent;
        Edge = edge;
        Children = cls.Bases.Select(b => new View(b.Class, this, b)).ToArray();
    }

    public IEnumerable<View> Tree()
    {
        yield return this;
        foreach (var child in Children)
            foreach (var path in child.Tree()) yield return path;
    }

    public IEnumerable<View> Fields(string name, bool inherited = false)
    {
        if (!inherited && Class.Fields.Any(f => f.Name == name)) yield return this;
        else foreach (var child in Children)
            foreach (var path in child.Fields(name)) yield return path;
    }

    public IEnumerable<MethodChoice> Methods(string name, bool inherited = false)
    {
        var local = Class.Methods.Where(m => !inherited && m.MethodName == name).ToArray();
        foreach (var method in local) yield return new(this, method);
        var others = Children.SelectMany(c => c.Methods(name))
            .Where(m => !local.Any(f => f.Signature == m.Method.Signature));
        foreach (var group in others.GroupBy(m => m.Method.Signature))
        {
            var implementations = group.Where(m => !m.Method.Contract).ToArray();
            if (implementations.Length > 0)
            {
                foreach (var candidate in implementations) yield return candidate;
            }
            else
            {
                foreach (var candidate in group) yield return candidate;
            }
        }
    }

    // Override only along this occurrence's ancestry. A contract with no
    // implementation on that path can be fulfilled by a unique sibling.
    public MethodChoice? Implementation(Function declaration, out string failure)
    {
        failure = Label + "." + declaration.Signature;
        MethodChoice? best = null;
        for (View? path = this; path != null; path = path.Parent)
        {
            var match = path.Class.Methods.Find(m => m.Signature == declaration.Signature);
            if (match != null) best = new(path, match);
        }
        if (best == null || !best.Method.Contract) return best;
        for (var scope = best.Path.Parent; scope != null; scope = scope.Parent)
        {
            var options = scope.Methods(declaration.MethodName)
                .Where(c => c.Method.Signature == declaration.Signature && !c.Method.Contract &&
                    c.Method.Result == declaration.Result).ToArray();
            if (options.Length == 1) return options[0];
            if (options.Length > 1)
            {
                failure += " (Ambiguous implementations from " + string.Join(", ", options.Select(o => o.Path.Label)) +
                    ". Override the method and select a superclass alias.)";
                return null;
            }
        }
        return null;
    }
}

public sealed partial class Compilation
{
    void BuildHierarchies()
    {
        var visiting = new HashSet<ClassDef>();
        var done = new HashSet<ClassDef>();
        bool Visit(ClassDef cls)
        {
            if (done.Contains(cls)) return true;
            if (!visiting.Add(cls))
            {
                Errors.Add(new(cls.Initialize.At, $"Circular inheritance involving {cls.Name}"));
                return false;
            }
            foreach (var edge in cls.Bases) if (!Visit(edge.Class)) return false;
            visiting.Remove(cls);
            done.Add(cls);
            return true;
        }
        foreach (var cls in classes.Values) if (!Visit(cls)) return;
        foreach (var cls in classes.Values)
        {
            cls.Root ??= new View(cls);
            cls.Missing.Clear();
            foreach (var method in cls.Methods)
            {
                foreach (var inherited in cls.Root.Tree().Skip(1).SelectMany(v => v.Class.Methods))
                    if (method.Signature == inherited.Signature && method.Result != inherited.Result)
                        Errors.Add(new(method.At, $"Incompatible return type for {method.Signature} inherited from {inherited.Owner!.Name}"));
            }
            foreach (var view in cls.Root.Tree())
                foreach (var method in view.Class.Methods)
                {
                    var implementation = view.Implementation(method, out var failure);
                    if (implementation == null) cls.Missing.Add(failure);
                    else view.Dispatch[method] = implementation;
                }
        }
    }
}
