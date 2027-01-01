using static CODE.Compiler.CodeParser;

namespace CODE.Compiler;

public sealed partial class Compilation
{
    record Template(DeclContext Syntax, bool Library, string File);
    record GenericFunction(FunctionContext Syntax, string Scope, ClassDef? Owner, string File);
    readonly Dictionary<string, Template> templates = [];
    readonly Dictionary<string, MacroContext> genericAliases = [];
    readonly Dictionary<string, GenericFunction> genericFunctions = [];
    readonly Dictionary<string, CodeType> instances = [];
    readonly Dictionary<string, Function> specialized = [];
    readonly Dictionary<ClassDef, Dictionary<string, CodeType>> classArguments = [];
    readonly Dictionary<ClassDef, string> origins = [];
    readonly Dictionary<Function, Dictionary<string, CodeType>> functionArguments = [];
    readonly List<(CodeType, CodeType, Location)> requirements = [];
    Dictionary<string, CodeType> environment = [];
    // Track specialization depth across the pending body queue as well as
    // synchronous signature resolution. Re-entering a cached type is safe.
    readonly Dictionary<Function, int> functionDepth = [];
    readonly Dictionary<ClassDef, int> classDepth = [];
    int depth, serial, bodyDepth;
    readonly Dictionary<string, int> methodSuffixes = [];
    readonly List<(ClassDef Owner, string Name, CodeType[] Args, Location At)> virtualFamilies = [];
    readonly HashSet<(ClassDef, int)> expanded = [];

    void ExpandOverrides()
    {
        for (int i = 0; i < virtualFamilies.Count; i++)
        {
            var family = virtualFamilies[i];
            foreach (var cls in classes.Values.ToArray())
            {
                var key = Join(cls.Name, family.Name);
                if (cls == family.Owner || !genericFunctions.TryGetValue(key, out var template) ||
                    !cls.Root.Tree().Any(v => v.Class == family.Owner) || !expanded.Add((cls, i))) continue;
                Specialize(key, template, family.Args, [], family.At);
            }
        }
    }
    bool binding;
    readonly HashSet<string> resolvingAliases = [];

    static BindingError Problem(Location at, string message) => new(new(at, message));
    static CodeType ArrayOf(CodeType type, Location at) => type == Kind.Void ?
        throw Problem(at, "An array cannot contain void") : new ArrayDef(type).Type;

    CodeType ResolveAtom(AtomContext atom, string scope, Location at)
    {
        if (atom.atom() is { } child)
        {
            var t = ResolveAtom(child, scope, at);
            if (t.Tag != Kind.Object) throw Problem(at, "Boolean constraints require class types");
            return new Formula.Not(Formula.Of(t)).AsType();
        }
        var type = atom.nativeConvention() is { } convention ? NativeFunction(atom.callback(), convention.GetText()[6..], scope, at) : atom.callback() is { } callback ? CallbackType(callback, scope, at) : atom.spec() is { } nested ? ResolveType(nested, scope, at) : NamedType(atom.path(), atom.typeArgs(), scope, at);

        foreach (var dimension in atom.dimensions()) type = ArrayOf(type, at);
        return type;
    }

    CodeType NamedType(PathContext path, TypeArgsContext? args, string scope, Location at, Value[]? values = null)
    {
        var raw = path.GetText();
        if (environment.TryGetValue(raw, out var parameter) && args == null) return parameter;
        var name = ExpandName(scope, raw, at, out var alias);
        if (args == null && alias?.Type is { } t) return t;
        if (name == "Pointer" && args != null)
        {
            if (args.spec().Length != 1) throw Problem(at, "Pointer requires one element type");
            return Pointer(ResolveType(args.spec(0), scope, at), at);
        }
        if (args == null && types.TryGetValue(name, out var kind)) return kind;
        var found = LookupNames(scope, name, at, k => templates.ContainsKey(k) || genericAliases.ContainsKey(k) || classes.ContainsKey(k) || enums.ContainsKey(k) || records.ContainsKey(k));
        if (name != raw && policies.ContainsKey(name)) found = [name];
        if (found.Length != 1) throw Problem(at, (found.Length == 0 ? "Unknown type " : "Ambiguous type ") + name);
        var key = found[0];
        Check(key, scope, at);
        if (!templates.ContainsKey(key) && !genericAliases.ContainsKey(key))
        {
            if (args != null) throw Problem(at, "Not a generic type " + key);
            if (records.TryGetValue(key, out var record)) return record.Type;
            if (enums.TryGetValue(key, out var enumeration)) return enumeration.Type;
            if (classes.TryGetValue(key, out var cls)) return cls.Type;
            throw Problem(at, "Expected type " + key);
        }
        var arguments = args?.spec().Select(s => ResolveType(s, scope, at)).ToArray();
        if (arguments == null && values != null && templates.TryGetValue(key, out var template))
        {
            var options = template.Syntax.constructor().Select(c => Infer(template.Syntax.parameters(), c.param(), values)).OfType<CodeType[]>().DistinctBy(Key).ToArray();
            if (options.Length == 1) arguments = options[0];
        }
        if (arguments == null) throw Problem(at, "Cannot infer type arguments for " + key);
        return Instantiate(key, arguments, at);
    }

    static string Key(CodeType[] args) => string.Join(",", args.Select(t => t.ToString()));
    CodeType[]? Infer(ParametersContext parameters, ParamContext[] formal, Value[] actual)
    {
        if (formal.Length != actual.Length) return null;
        var names = parameters.parameter().Select(p => p.ID().GetText()).ToArray();
        var inferred = new Dictionary<string, CodeType>();
        bool Match(SpecContext spec, CodeType type)
        {
            if (spec.term().Length != 1 || spec.term(0).atom().Length != 1) return true;
            var atom = spec.term(0).atom(0);
            foreach (var dim in atom.dimensions())
            {
                if (type.Array == null) return false;
                type = type.Array.Element;
            }
            if (atom.callback() is { } callback)
            {
                if (type.Class?.Callable is not { } function) return false;
                return callback.callbackParam().Length == function.Parameters.Length &&
                    callback.callbackParam().Zip(function.Parameters).All(p =>
                        (p.First.modifier != null) == (p.Second.Type.Tag == Kind.Ref) && Match(p.First.spec(), p.Second.Type.Referent)) &&
                    Match(callback.spec(), function.Result);
            }
            if (atom.path() == null) return true;
            var id = atom.path().GetText();
            if (id == "Pointer" && atom.typeArgs()?.spec().Length == 1) return type.Tag == Kind.Pointer && Match(atom.typeArgs().spec(0), type.Element!.Element);
            if (names.Contains(id)) return inferred.TryAdd(id, type) || inferred[id] == type;
            if (atom.typeArgs() != null)
            {
                if (type.Class == null || !classArguments.TryGetValue(type.Class, out var map)) return false;
                var parts = atom.typeArgs().spec();
                return parts.Length == map.Count && parts.Zip(map.Values).All(p => Match(p.First, p.Second));
            }
            return true;
        }
        for (int i = 0; i < actual.Length; i++)
            if ((formal[i].modifier != null) != (actual[i].Type.Tag == Kind.Ref) || !Match(formal[i].spec(), actual[i].Type.Referent)) return null;
        return names.All(inferred.ContainsKey) ? names.Select(n => inferred[n]).ToArray() : null;
    }

    void BindArguments(ParametersContext parameters, CodeType[] args, string scope, Location at)
    {
        var list = parameters.parameter();
        if (list.Length != args.Length || args.Contains(Kind.Void)) throw Problem(at, "Invalid generic type arguments");
        for (int i = 0; i < args.Length; i++)
            if (!environment.TryAdd(list[i].ID().GetText(), args[i])) throw Problem(at, "Duplicate type parameter");
        for (int i = 0; i < args.Length; i++)
        {
            if (list[i].spec() is { } spec) requirements.Add((args[i], ResolveType(spec, scope, at), at));
            else if (list[i].category?.Text == "native" && args[i].Signature == null)
                throw Problem(at, "Expected native function signature for " + list[i].ID().GetText());
            else if (list[i].category?.Text == "enum" && args[i].Enum == null)
                throw Problem(at, "Expected enumeration type for " + list[i].ID().GetText());
        }
    }

    CodeType Instantiate(string key, CodeType[] args, Location at)
    {
        var id = key + "<" + Key(args) + ">";
        if (instances.TryGetValue(id, out var existing)) return existing;
        if (depth + bodyDepth >= 48 || id.Length > 8192) throw Problem(at, "Recursive generic specialization " + key);
        var saved = environment;
        var previous = file;
        int errors = Errors.Count;
        depth++;
        try
        {
            environment = [];
            if (genericAliases.TryGetValue(key, out var alias))
            {
                if (!resolvingAliases.Add(key)) throw Problem(at, "Circular generic alias " + key);
                try
                {
                    BindArguments(alias.parameters(), args, Parent(key), at);
                    if (alias.spec() == null) throw Problem(at, "Expected generic type alias");
                    return instances[id] = ResolveType(alias.spec(), Parent(key), at);
                }
                finally { resolvingAliases.Remove(key); }
            }
            var template = templates[key];
            RequireAvailable(template.File, id, at);
            var decl = template.Syntax;
            file = template.File;
            var concrete = key + "$" + (Modular ? Modules.Hash(id)[..24] : (serial++).ToString());
            Declare(decl, Parent(key), template.Library, concrete);
            var cls = classes[concrete];
            instances[id] = cls.Type;
            origins[cls] = key;
            classDepth[cls] = bodyDepth + depth;
            classArguments[cls] = environment;
            BindArguments(decl.parameters(), args, concrete, at);
            DeclareMembers(decl, concrete, cls, template.Library);
            if (Errors.Count != errors) throw Problem(at, "Invalid specialization " + key);
            return cls.Type;
        }
        finally
        {
            environment = saved;
            file = previous;
            if (--depth == 0 && binding && Errors.Count == errors) BuildHierarchies();
        }
    }

    Function Specialize(string key, GenericFunction template, CodeType[]? explicitArgs, Value[] values, Location at)
    {
        var f = template.Syntax;
        var args = explicitArgs ?? Infer(f.parameters(), f.param(), values) ?? throw Problem(at, "Cannot infer type arguments for " + key);
        var id = key + "<" + Key(args) + ">";
        if (specialized.TryGetValue(id, out var cached)) return cached;
        RequireAvailable(template.File, id, at);
        if (bodyDepth >= 48 || id.Length > 8192) throw Problem(at, "Recursive generic specialization " + key);
        var saved = environment;
        try
        {
            environment = template.Owner != null && classArguments.TryGetValue(template.Owner, out var map) ? new(map) : [];
            BindArguments(f.parameters(), args, template.Scope, at);
            var parameters = f.param().Select(p => new Parameter(p.ID().GetText(), ResolveType(p.spec(), template.Scope, at).ByRef(p.modifier != null))).ToArray();
            if (f.block() == null || parameters.Any(p => p.Type.Referent == Kind.Void || p.Name is "this" or "base") || parameters.DistinctBy(p => p.Name).Count() != parameters.Length)
                throw Problem(at, "Invalid generic function " + key);
            var location = new Location(template.File, f.Start.Line, f.Start.Column + 1);
            if (!methodSuffixes.TryGetValue(Key(args), out int suffix)) methodSuffixes.Add(Key(args), suffix = serial++);
            var fn = new Function(key + "$g" + (Modular ? Modules.Hash(Key(args))[..24] : suffix.ToString()), location, ResolveType(f.spec(), template.Scope, at), parameters, null, template.Owner);
            functionDepth[fn] = bodyDepth + 1;
            if (template.Owner != null)
            {
                fn.Slot = template.Owner.Methods.Count + 1;
                template.Owner.Methods.Add(fn);
                functionKeys[fn] = overloadKeys[(key, f)];
                BuildHierarchies();
            }
            specialized.Add(id, fn);
            functionArguments[fn] = environment;
            definitions.Add(fn, f.block().statement());
            return fn;
        }
        finally { environment = saved; }
    }

    sealed partial class Binder
    {
        Value? GenericCall(Antlr4.Runtime.ParserRuleContext node, string name, Value? receiver, Value[] values, TypeArgsContext? explicitTypes, bool inherited)
        {
            bool direct = inherited || receiver is Adjust { Qualified: true };
            string key;
            if (receiver != null)
            {
                if (receiver.Type.Class is not { } cls) return null;
                IEnumerable<View> Matches(View view)
                {
                    if ((!inherited || view.Parent != null) && index.genericFunctions.ContainsKey(Join(view.Class.Name, name))) yield return view;
                    else foreach (var child in view.Children)
                        foreach (var match in Matches(child)) yield return match;
                }
                var paths = Matches(cls.Root).ToArray();
                if (paths.Length == 0) return null;
                if (paths.Length > 1) throw Ambiguous(At(node), name, paths.Select(p => p.Label));
                var path = paths[0];
                key = Join(path.Class.Name, name);
                if (path.Parent != null) receiver = new Adjust(receiver, path);
            }
            else
            {
                // An ordinary declaration in lexical scope shadows unrelated namespace templates.
                for (var scope = scopeName; ; scope = Parent(scope))
                {
                    string local = Join(scope, name);
                    if (index.groups.ContainsKey(local))
                    {
                        if (!index.genericFunctions.ContainsKey(local)) return null;
                        break;
                    }
                    if (scope == "") break;
                }
                var keys = index.LookupNames(scopeName, name, At(node), k => index.genericFunctions.TryGetValue(k, out var g) && g.Owner == null);
                if (keys.Length == 0) return null;
                if (keys.Length > 1) throw Fail(node, "Ambiguous generic function " + name);
                key = keys[0];
                // Exact ordinary overloads win over inferred namespace templates.
                if (explicitTypes == null && index.groups[key].Any(f =>
                    index.Accessible(index.AccessKey(f), scopeName) &&
                    f.Parameters.Select(p => p.Type).SequenceEqual(values.Select(v => v.Type))))
                    return null;
            }
            index.Check(key, scopeName, At(node));
            var types = explicitTypes?.spec().Select(s => index.ResolveType(s, scopeName, At(s))).ToArray();
            var template = index.genericFunctions[key];
            index.Check(index.overloadKeys[(key, template.Syntax)], scopeName, At(node));
            var target = index.Specialize(key, template, types, values, At(node));
            if (target.Parameters.Length != values.Length) throw Fail(node, "Wrong argument count for " + key);
            bool dynamic = receiver != null && !direct;
            // Only distributed method instantiations have slots in already
            // allocated objects. Open methods are compiled in the caller.
            if (dynamic && template.Owner is { } owner && index.Shared.Contains(owner) &&
                !index.closedMethods.Contains(target))
            {
                if (index.classes.Values.Any(c => c != owner && c.Root.Tree().Any(v => v.Class == owner) &&
                    index.genericFunctions.ContainsKey(Join(c.Name, name))))
                    throw Fail(node, "Cross-module generic overrides require a closed method specialization: " + key);
                dynamic = false;
            }
            if (dynamic)
            {
                fn.VirtualCalls.Add(target);
                var args = template.Syntax.parameters().parameter().Select(p => index.functionArguments[target][p.ID().GetText()]).ToArray();
                index.virtualFamilies.Add((template.Owner!, name, args, At(node)));
            }
            else fn.Calls.Add(target);
            return new Invoke(target, Arguments(At(node), target, values), receiver, dynamic);
        }
    }
}
