using static CODE.Compiler.CodeParser;

namespace CODE.Compiler;

public sealed partial class Compilation
{
    enum Access { Private, Protected, Public, Global }
    record Policy(Access Own, Access Contents);
    readonly Dictionary<string, Policy> policies = new()
    {
        [""] = new(Access.Public, Access.Public),
        ["main"] = new(Access.Global, Access.Public),
        ["struct"] = new(Access.Global, Access.Global)
    };
    readonly Dictionary<string, List<Function>> groups = [];
    readonly Dictionary<(string, FunctionContext), string> overloadKeys = [];
    readonly Dictionary<Function, string> functionKeys = [];
    string AccessKey(Function fn) => functionKeys.GetValueOrDefault(fn, fn.Name);

    void RegisterFunction(string name, FunctionContext syntax, AccessContext access, bool member)
    {
        // Lookup sees the most accessible overload. Binding checks each
        // individual signature before it can enter overload resolution.
        var key = name + "#" + overloadKeys.Count;
        overloadKeys.Add((name, syntax), key);
        var rule = Register(key, access, member);
        if (groups.TryAdd(name, [])) Register(name, access, member);
        else if (rule.Own > policies[name].Own)
        {
            policies[name] = rule;
            if (!member && rule.Own == Access.Global && !exported.TryAdd(Short(name), name) &&
                !groups.ContainsKey(exported[Short(name)])) Error(access, "Duplicate global " + Short(name));
        }
    }
    readonly Dictionary<string, string> exported = new() { ["main"] = "main", ["struct"] = "struct" };
    readonly Dictionary<string, Alias> aliases = [];
    readonly Dictionary<string, List<string>> suffixes = [];
    void IndexSuffixes(string fullName)
    {
        if (fullName.Contains('#')) return;
        var name = fullName;
        int dot;
        while ((dot = name.IndexOf('.')) >= 0)
        {
            name = name[(dot + 1)..];
            if (!suffixes.TryGetValue(name, out var entries)) suffixes.Add(name, entries = []);
            entries.Add(fullName);
        }
    }
    readonly HashSet<string> resolving = [];
    readonly string defaultSpace;
    static string Short(string name) => name[(name.LastIndexOf('.') + 1)..];
    static bool Within(string scope, string parent) => scope == parent || scope.StartsWith(parent + ".", StringComparison.Ordinal);
    Policy Register(string name, AccessContext syntax, bool member = false, bool force = false, bool reopen = false)
    {
        var container = Parent(name);
        var inherited = policies[container].Contents;
        if (syntax.ChildCount > 2) Error(syntax, "Expected at most two visibility modifiers");
        Access Read(int i) => force ? Access.Global : syntax.ChildCount > i ?
            Enum.Parse<Access>(syntax.GetChild(i).GetText(), true) : inherited;
        var own = Read(0);
        if (!member && own == Access.Protected) own = Access.Private;
        var rule = new Policy(own, Read(1));
        if (policies.TryGetValue(name, out var old))
        {
            if (!reopen || syntax.ChildCount != 0 && old != rule)
                Error(syntax, syntax.Parent is FieldContext ? "Invalid or duplicate field " + name : "Duplicate or conflicting visibility for " + name);
            return old;
        }
        policies.Add(name, rule);
        IndexSuffixes(name);
        if (own == Access.Global && !member && !name.Contains('#') && !exported.TryAdd(Short(name), name) &&
            !(groups.ContainsKey(name) && groups.ContainsKey(exported[Short(name)])))
            Error(syntax, "Duplicate global " + Short(name));
        return rule;
    }
    bool Accessible(string name, string caller)
    {
        if (name == "" || !policies.TryGetValue(name, out var rule)) return true;
        if (hiddenDependencies.Count != 0 && hiddenDependencies.TryGetValue(name.Split('#')[0],out var origin) && binding && activeSource != origin)
            return false;
        var parent = Parent(name);
        if (rule.Own == Access.Global) return true;
        if (rule.Own == Access.Public) return Accessible(parent, caller);
        if (Within(caller, parent) || Within(caller, name)) return true;
        if (rule.Own == Access.Protected)
            for (var scope = caller; scope != ""; scope = Parent(scope))
                if (classes.TryGetValue(scope, out var cls) && cls.Root != null &&
                    cls.Root.Tree().Any(v => v.Class.Name == parent)) return true;
        return false;
    }
    void Check(string name, string caller, Location at)
    {
        if (hiddenDependencies.Count != 0 && hiddenDependencies.TryGetValue(name.Split('#')[0], out var origin) && origin != at.File)
            throw new BindingError(new(at, "Inaccessible template dependency " + name));
        if (!Accessible(name, caller)) throw new BindingError(new(at, $"Inaccessible declaration {name} from {caller}"));
    }

    string[] LookupNames(string scope, string name, Location at, Func<string, bool> valid)
    {
        for (var s = scope; ; s = Parent(s))
        {
            var key = Join(s, name);
            if (valid(key))
            {
                Check(key, scope, at);
                return [key];
            }
            if (s == "") break;
        }
        var matches = (suffixes.GetValueOrDefault(name) ?? []).Where(valid).ToArray();
        var visible = matches.Where(k => Accessible(k, scope)).ToArray();
        var global = visible.Where(k => policies[k].Own == Access.Global).ToArray();
        if (visible.Length == 0 && matches.Length > 0) Check(matches[0], scope, at);
        return global.Length > 0 ? global : visible;
    }

    sealed class Alias(string scope, MacroContext node, Location at)
    {
        public string Scope => scope;
        public MacroContext Node => node;
        public Location At => at;
        public string? Target;
        public CodeType? Type;
        public Constant? Literal;
        public string? Raw;
    }
    void AddAlias(string scope, MacroContext node, AccessContext access)
    {
        var key = Join(scope, MacroName(node));
        if (scope.Contains("#block") && access.ChildCount > 0) Error(node, "Local aliases are block scoped");
        Register(key, access, classes.ContainsKey(scope));
        var alias = new Alias(scope, node, At(node));
        if (node.DATA_BLOCK() is { } block) alias.Raw = dataBlocks[block.Symbol].Text;
        if (!aliases.TryAdd(key, alias)) Error(node, "Duplicate declaration " + key);
    }
    Alias ResolveAlias(string key, string caller, Location at)
    {
        Check(key, caller, at);
        var a = aliases[key];
        if (!resolving.Add(key)) throw new BindingError(new(at, "Circular alias " + key));
        try
        {
            if (a.Target == null && a.Type == null && a.Literal == null && a.Raw == null)
            {
                if (a.Node.expr() is { } expression) a.Literal = EvaluateConstant(expression, a.Scope, a.At);
                else
                {
                    var spec = a.Node.spec();
                    var raw = spec.GetText();
                    if (AmbiguousConstant(spec,a.Scope,a.At) is { } folded) a.Literal = folded;
                    else if (raw.IndexOfAny(['!', '&', '|', '(', '<', '[']) >= 0 || types.ContainsKey(raw))
                        a.Type = ResolveType(spec, a.Scope, a.At);
                    else
                    {
                        var target = ExpandName(a.Scope, raw, a.At, out var nested);
                        if (nested != null)
                        {
                            a.Type = nested.Type;
                            a.Literal = nested.Literal;
                            a.Raw = nested.Raw;
                            a.Target = nested.Target;
                        }
                        else
                        {
                            var found = LookupNames(a.Scope, target, a.At, k => spaces.Contains(k) || classes.ContainsKey(k) || groups.ContainsKey(k) || templates.ContainsKey(k) || enums.ContainsKey(k));
                            if (found.Length != 1) throw new BindingError(new(a.At, (found.Length == 0 ? "Invalid alias target " : "Ambiguous alias target ") + target));
                            a.Target = found[0];
                        }
                    }
                }
            }
            if (a.Target != null) Check(a.Target, caller, at);
            if (a.Type is { Tag: Kind.Object } t)
                foreach (var cls in Formula.Of(t).Names()) Check(cls.Name, caller, at);
            return a;
        }
        finally { resolving.Remove(key); }
    }
    string ExpandName(string scope, string name, Location at, out Alias? exact)
    {
        exact = null;
        for (var prefix = name; prefix != ""; prefix = Parent(prefix))
        {
            string? key = null;
            bool shadowed = false;
            for (var s = scope; ; s = Parent(s))
            {
                var k = Join(s, prefix);
                if (aliases.ContainsKey(k)) { key = k; break; }
                if (policies.ContainsKey(k)) { shadowed = true; break; }
                if (s == "") break;
            }
            if (shadowed) continue;
            if (key == null && exported.TryGetValue(prefix, out var g) && aliases.ContainsKey(g)) key = g;
            if (key == null)
            {
                var matches = (suffixes.GetValueOrDefault(prefix) ?? []).Where(k => aliases.ContainsKey(k) && spaces.Contains(Parent(k))
                    && Accessible(k, scope)).ToArray();
                if (matches.Length > 1) throw new BindingError(new(at, "Ambiguous alias " + prefix));
                key = matches.SingleOrDefault();
            }
            if (key == null) continue;
            var a = ResolveAlias(key, scope, at);
            if (prefix == name) exact = a;
            return (a.Target ?? prefix) + name[prefix.Length..];
        }
        return name;
    }
}
