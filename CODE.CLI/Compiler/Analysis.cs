using Antlr4.Runtime;
using System.Text.RegularExpressions;
using static CODE.Compiler.CodeParser;

namespace CODE.Compiler;

public record Location(string File, int Line, int Column);
public record Diagnostic(Location At, string Message)
{
    public override string ToString() => $"{At.File}({At.Line},{At.Column}): error CODE001: {Message}";
}

class Errors(string file, List<Diagnostic> errors) : BaseErrorListener, IAntlrErrorListener<int>
{
    public override void SyntaxError(TextWriter output, IRecognizer recognizer, IToken token,
        int line, int column, string message, RecognitionException e)
        => errors.Add(new(new(file, line, column + 1), message));
    public void SyntaxError(TextWriter output, IRecognizer recognizer, int token,
        int line, int column, string message, RecognitionException e)
        => errors.Add(new(new(file, line, column + 1), message));
}

public sealed partial class Compilation
{
    public List<Diagnostic> Errors { get; } = [];
    public Function Entry { get; private set; } = null!;
    readonly HashSet<string> spaces = ["main", "struct"];
    readonly Dictionary<string, ClassDef> classes = [];
    readonly List<(string File, DeclContext Node, string Scope, ClassDef? Owner, bool Library)> signatures = [];
    readonly Dictionary<Function, ChainContext[]> chains = [];
    readonly Dictionary<ClassDef, FieldContext[]> initializers = [];
    readonly Dictionary<Function, StatementContext[]> definitions = [];
    readonly Dictionary<string, Kind> types = Enum.GetValues<Kind>().Where(k => k < Kind.Ptr).ToDictionary(k => k.ToString().ToLowerInvariant());
    readonly HashSet<Function> library = [];
    internal bool IsLibrary(Function f) => library.Contains(f);
    string file = "";
    string activeSource = "";
    Location At(ParserRuleContext node) => new(file, node.Start.Line, node.Start.Column + 1);
    void Error(ParserRuleContext node, string message) => Errors.Add(new(At(node), message));

    public Compilation(IEnumerable<(string Path, string Text)> sources, string? mode, string project,
        IEnumerable<(string Path, string Text)>? standard = null, string defaultNamespace = "main", string? targetName = null, string[]? exports = null, Modules? modules = null)
    {

        Modules = modules;
        target = NativeTarget.Select(targetName);
        types.Add("Pointer", Kind.Ptr);
        defaultSpace = defaultNamespace;
        if (string.IsNullOrEmpty(defaultSpace) || !Regex.IsMatch(defaultSpace, @"^[A-Za-z_][A-Za-z_0-9]*(\.[A-Za-z_][A-Za-z_0-9]*)*$") || defaultSpace.Split('.')[0] == "struct")
        {
            Errors.Add(new(new(project, 1, 1), "Invalid default namespace"));
            return;
        }
        for (var s = defaultSpace; s != ""; s = Parent(s))
        {
            if (policies.TryAdd(s, new(Access.Public, Access.Public))) IndexSuffixes(s);
            spaces.Add(s);
        }
        StatementContext[] top = [];
        Location start = new(project, 1, 1);
        var typeNames = types.Keys.ToHashSet();
        var inputs = new List<(string Path, bool Library, CommonTokenStream Tokens, Errors Listener)>();
        void Scan((string Path, string Text) source, bool lib)
        {
            file = source.Path;
            var listener = new Errors(file, Errors);
            var lexer = new CodeLexer(new AntlrInputStream(source.Text));
            lexer.RemoveErrorListeners();
            lexer.AddErrorListener(listener);
            var tokens = new CommonTokenStream(lexer);
            tokens.Fill();
            var all = tokens.GetTokens();
            for (int i = 1; i < all.Count; i++)
                if (all[i].Type == CodeParser.ID && all[i - 1].Text is "class" or "struct" or "union" or "enum" or "def")
                    typeNames.Add(all[i].Text);
            inputs.Add((source.Path, lib, tokens, listener));
        }
        var interfaces = new List<(string File, DeclContext Declaration)>();
        void Discover(string path, bool lib, CommonTokenStream tokens, Errors listener)
        {
            file = path;
            var parser = new CodeParser(tokens) { TypeNames = typeNames };
            int before = Errors.Count;
            foreach (var token in tokens.GetTokens().Where(t => t.Type == CodeLexer.BDSM_BLOCK))
                if (!token.Text.TrimEnd().EndsWith("<<EOF", StringComparison.Ordinal))
                    Errors.Add(new(new(file, token.Line, 1), "Unterminated BDSM block. Expected <<EOF"));
            // The context-independent fast path is sufficient for most files.
            // Retry with the full grammar context before issuing any diagnostics.
            parser.Interpreter.PredictionMode = Antlr4.Runtime.Atn.PredictionMode.SLL;
            parser.ErrorHandler = new BailErrorStrategy();
            parser.RemoveErrorListeners();
            UnitContext unit;
            try { unit = parser.unit(); }
            catch (Antlr4.Runtime.Misc.ParseCanceledException)
            {
                tokens.Seek(0);
                parser = new CodeParser(tokens) { TypeNames = typeNames };
                parser.RemoveErrorListeners();
                parser.AddErrorListener(listener);
                unit = parser.unit();
            }
            foreach (var token in tokens.GetTokens().Where(t => t.Type == CodeLexer.DATA_BLOCK)) ReadData(token);
            if (Errors.Count != before) return;
            if (!target.Hosted)
            {
                CheckProfile(unit);
                if (unit.statement().Length > 0) Error(unit.statement(0), "Top-level statements require a hosted target");
                if (Errors.Count != before) return;
            }
            foreach (var d in unit.decl())
            {
                Declare(d, "", lib);
                if (!lib && modules != null && (modules.Building || modules.Imports.Count > 0)) interfaces.Add((path,d));
            }
            if (unit.statement().Length == 0) return;
            if (lib || mode == "Standard" || modules?.Building == true || Imported(path))
                Error(unit.statement(0), "Top-level statements require a Freeball application");
            else if (top.Length > 0)
            {
                const string message = "Only one Freeball application file can have top-level statements";
                Errors.Add(new(start, message));
                Error(unit.statement(0), message);
            }
            else
            {
                top = unit.statement();
                start = At(top[0]);
            }
        }
        if (modules != null)
            foreach (var (path, meta) in modules.Imports)
                Scan((path, string.Join("\n", meta.Declarations)), false);
        foreach (var source in sources) Scan(source, false);
        foreach (var source in standard ?? []) Scan(source, true);
        foreach (var input in inputs) Discover(input.Path, input.Library, input.Tokens, input.Listener);
        if (Errors.Count > 0) return;

        foreach (var key in enumInitializers.Keys)
            try { EnumValue(key.Enum,key.Name,start); } catch (BindingError e) { Errors.Add(e.Diagnostic); }
        foreach (var (key, a) in aliases.ToArray())
            try { ResolveAlias(key, a.Scope, a.At); }
            catch (BindingError e) { Errors.Add(e.Diagnostic); }
        if (Errors.Count != 0) return;
        foreach (var record in records.Values)
            try { Layout(record); } catch (BindingError e) { Errors.Add(e.Diagnostic); }
        if (Errors.Count > 0) return;
        foreach (var item in interfaces)
        {
            file = item.File;
            CollectInterface(item.Declaration,"");
        }
        // Resolve all field and function signatures after every class name is indexed.
        foreach (var signature in signatures)
        {
            file = signature.File;
            DeclareMembers(signature.Node, signature.Scope, signature.Owner, signature.Library);
        }
        if (Errors.Count != 0) return;
        BuildHierarchies();
        if (Errors.Count > 0) return;
        binding = true;

        Entry = new(defaultSpace + ".#entry", start, Kind.Void, [], null, null);
        mode ??= top.Length > 0 ? "Freeball" : "Standard";
        try { if (modules != null) BindModules(modules); }
        catch (BindingError error) { Errors.Add(error.Diagnostic); return; }
        if (modules?.Building == true) Entry.Calls.UnionWith(modules.Boundaries);
        else if (!target.Hosted) NativeRoots(mode, exports, start);
        else if (mode == "Standard")
        {
            var program = classes.GetValueOrDefault(defaultSpace + ".Program");
            var mains = program?.Root.Methods("main").Where(m => m.Method.Parameters.Length == 0 &&
                m.Method.Result == Kind.Void && !library.Contains(m.Method)).ToArray();
            if (program == null || mains?.Length != 1)
                Errors.Add(new(start, "Expected class Program with void main()"));
            else
            {
                try
                {
                    var receiver = new Binder(this, Entry).ConstructObject(start, program, []);
                    var main = mains[0];
                    Entry.VirtualCalls.Add(main.Method);
                    Entry.Body.Add(new Evaluate(new Invoke(main.Method, [], new Adjust(receiver, main.Path), true)));
                }
                catch (BindingError e) { Errors.Add(e.Diagnostic); }
            }
        }
        else if (mode == "Freeball" && top.Length > 0) definitions.Add(Entry, top);
        else Errors.Add(new(start, "Expected Standard or Freeball with top-level statements"));

        // Binding a body can request more concrete signatures and bodies.
        var initialized = new HashSet<ClassDef>();
        var bound = new HashSet<Function>();
        while (true)
        {
            try { ExpandOverrides(); }
            catch (BindingError error) { Errors.Add(error.Diagnostic); return; }
            var pending = definitions.Keys.Where(f => !bound.Contains(f)).ToArray();
            var fields = initializers.Keys.Where(c => !initialized.Contains(c)).ToArray();
            if (pending.Length + fields.Length == 0) break;
            foreach (var cls in fields)
            {
                initialized.Add(cls);
                if (Shared.Contains(cls) && Imported(cls.Initialize.At.File)) continue;
                activeSource = cls.Initialize.At.File;
                bodyDepth = classDepth.GetValueOrDefault(cls);
                environment = classArguments.GetValueOrDefault(cls) ?? [];
                try { new Binder(this, cls.Initialize).Initialize(cls, initializers[cls]); }
                catch (BindingError e) { Errors.Add(e.Diagnostic); if (classes.Values.Any(c => c.Root == null)) return; }
            }
            foreach (var fn in pending)
            {
                bound.Add(fn);
                if (fn.Symbol != null && Imported(fn.At.File)) continue;
                activeSource = fn.At.File;
                bodyDepth = functionDepth.GetValueOrDefault(fn, fn.Owner == null ? 0 : classDepth.GetValueOrDefault(fn.Owner));
                environment = functionArguments.GetValueOrDefault(fn) ?? (fn.Owner == null ? [] : classArguments.GetValueOrDefault(fn.Owner) ?? []);
                try { new Binder(this, fn).Bind(definitions[fn]); }
                catch (BindingError e) { Errors.Add(e.Diagnostic); if (classes.Values.Any(c => c.Root == null)) return; }
            }
        }
        foreach (var resolve in projections)
            try { resolve(); } catch (BindingError e) { Errors.Add(e.Diagnostic); }
        foreach (var (actual, required, at) in requirements)
            if (actual.Tag != Kind.Object || required.Tag != Kind.Object || !Formula.Of(actual).Implies(Formula.Of(required)))
                Errors.Add(new(at, $"Generic argument {actual} does not satisfy constraint {required}"));
        foreach (var (formula, at) in constraints)
            if (!formula.Alternatives().Any()) Errors.Add(new(at, "Contradictory constraint " + formula));
    }

    // Close the call graph over both reachable allocation sites and virtual
    // slots. An implementation can itself discover new classes and calls.
    public HashSet<Function> UsedSlots { get; } = [];
    public IEnumerable<Function> Reachable()
    {
        var seen = new HashSet<Function>();
        var paths = new List<View>();
        var allocated = new HashSet<ClassDef>();
        var pending = new Stack<Function>();
        pending.Push(Entry);
        UsedSlots.Clear();
        while (pending.TryPop(out var fn))
        {
            if (!seen.Add(fn)) continue;
            foreach (var child in fn.Calls) pending.Push(child);
            foreach (var cls in fn.Allocations.Where(allocated.Add))
                foreach (var path in cls.Root.Tree())
                {
                    paths.Add(path);
                    foreach (var (slot, impl) in path.Dispatch)
                        if (UsedSlots.Contains(slot)) pending.Push(impl.Method);
                }
            foreach (var slot in fn.VirtualCalls.Where(UsedSlots.Add))
                foreach (var path in paths)
                    if (path.Dispatch.TryGetValue(slot, out var impl)) pending.Push(impl.Method);
        }
        return seen;
    }

    static string Join(string scope, string name) => scope.Length == 0 ? name : scope + "." + name;
    static string Parent(string name)
    {
        int dot = name.LastIndexOf('.');
        return dot < 0 ? "" : name[..dot];
    }

    void Declare(DeclContext d, string scope, bool lib, string? concrete = null)
    {
        if (d.path() is { } path)
        {
            foreach (var part in path.GetText().Split('.'))
            {
                scope = Join(scope, part);
                Register(scope, d.access(), reopen: spaces.Contains(scope));
                spaces.Add(scope);
            }
            foreach (var nested in d.decl()) Declare(nested, scope, lib);
            return;
        }
        if (scope == "") scope = defaultSpace;
        if (d.nativeDecl() is { } native)
        {
            var key = Join(scope, native.ID().GetText());
            Register(key, d.access());
            records.TryAdd(key, new NativeRecord(key, native, At(d), scope));
            return;
        }
        ClassDef? owner = null;
        if (d.ID() != null)
        {
            if (d.enumItem().Length != 0) { DeclareEnum(d, scope); return; }
            bool data = d.shape.Text == "struct";
            scope = concrete ?? Join(data ? "struct" : scope, d.ID().GetText());
            Register(scope, d.access(), force: data);
            if (d.parameters() != null && concrete == null)
            {
                templates.TryAdd(scope, new(d, lib, file));
                return;
            }
            owner = new ClassDef(scope, At(d)) { IsStruct = data };
            if (lib) library.Add(owner.Initialize);
            if (!classes.TryAdd(scope, owner)) Error(d, "Duplicate symbol " + scope);
            foreach (var field in d.field())
            {
                var rule = Register(Join(scope, field.ID().GetText()), field.access(), true);
                if (rule.Own == Access.Global && policies[scope].Own != Access.Global)
                    Error(field, "Global field requires global class");
            }
            foreach (var ctor in d.constructor()) Register(Join(scope, "#decl" + ctor.Start.TokenIndex), ctor.access(), true);
        }
        foreach (var m in d.macro())
        {
            var access = owner == null ? d.access() : m.access();
            if (m.parameters() == null) AddAlias(scope, m, access);
            else
            {
                var key = Join(scope, m.ID().GetText());
                Register(key, access, owner != null);
                genericAliases.TryAdd(key, m);
            }
        }
        foreach (var f in d.function())
        {
            var key = Join(scope, f.ID().GetText());
            RegisterFunction(key, f, owner == null ? d.access() : f.access(), owner != null);
            if (f.parameters() != null && !genericFunctions.TryAdd(key, new(f, scope, owner, file)))
                Error(f, "Duplicate generic function " + key);
        }
        if (concrete == null) signatures.Add((file, d, scope, owner, lib));
    }

    void ValidateSignature(string key, CodeType type, Location at)
    {
        // Member access on a specialization is already bounded by the
        // visibility of its arguments. Check them where that type escapes.
        if (classes.TryGetValue(Parent(key), out var owner) && classArguments.ContainsKey(owner)
            && environment.Values.Contains(type)) return;
        if (type.Tag == Kind.Ref) { ValidateSignature(key, type.Referent, at); return; }
        if (type.Array != null) { ValidateSignature(key, type.Array.Element, at); return; }
        if (type.Enum != null && !Accessible(type.Enum.Name, Boundary(policies, key))) Errors.Add(new(at, "Signature exposes inaccessible type " + type));
        if (type.Tag != Kind.Object) return;
        static string Boundary(Dictionary<string, Policy> rules, string name)
        {
            while (name != "" && rules.TryGetValue(name, out var policy))
            {
                if (policy.Own == Access.Global) return "";
                if (policy.Own != Access.Public) return Parent(name);
                name = Parent(name);
            }
            return "";
        }
        foreach (var cls in Formula.Of(type).Names())
        {
            if (!Accessible(cls.Name, Boundary(policies, key)))
                Errors.Add(new(at, "Signature exposes inaccessible type " + cls.Name));
            if (classArguments.TryGetValue(cls, out var arguments))
                foreach (var argument in arguments.Values) ValidateSignature(key, argument, at);
        }
    }

    void DeclareMembers(DeclContext d, string scope, ClassDef? owner, bool lib)
    {
        CodeType TypeOf(SpecContext t)
        {
            if (types.TryGetValue(t.GetText(), out var kind)) return kind;
            try { return ResolveType(t, scope, At(t)); }
            catch (BindingError e)
            {
                if (depth != 0) throw;
                Errors.Add(e.Diagnostic);
                return Kind.Void;
            }
        }

        Parameter[] Parameters(ParamContext[] parameters)
        {
            var args = parameters.Select(p => new Parameter(p.ID().GetText(), TypeOf(p.spec()).ByRef(p.modifier != null))).ToArray();
            if (args.Any(p => p.Type.Referent == Kind.Void || p.Name is "this" or "base") || args.DistinctBy(p => p.Name).Count() != args.Length)
                Error(d, "Invalid or duplicate parameter");
            return args;
        }

        if (owner != null)
        {
            foreach (var parent in d.superclass())
            {
                var alias = parent.ID()?.GetText();
                try
                {
                    var cls = NamedType(parent.path(), parent.typeArgs(), scope, At(parent)).Class ?? throw new BindingError(new(At(parent), "Expected superclass"));
                    if (alias is "base" or "this" || alias != null && owner.Bases.Any(b => b.Alias == alias))
                        Error(parent, "Invalid or duplicate superclass alias");
                    owner.Bases.Add(new(cls, alias, owner.Bases.Count));
                }
                catch (BindingError e) { Errors.Add(e.Diagnostic); }
            }
            foreach (var field in d.field())
            {
                string name = field.ID().GetText();
                var type = TypeOf(field.spec());
                if (type == Kind.Void || name is "this" or "base" || owner.Bases.Any(b => b.Alias == name) || owner.Fields.Any(f => f.Name == name))
                    Error(field, $"Invalid or duplicate field {name}");
                ValidateSignature(Join(scope, name), type, At(field));
                owner.Fields.Add(new(owner, owner.Fields.Count, name, type));
            }
            initializers.Add(owner, d.field());
            void Constructor(Location at, Parameter[] args, StatementContext[] body, ChainContext[] chain, string? accessKey = null)
            {
                if (owner.Constructors.Any(other => other.Parameters.Select(p => p.Type).SequenceEqual(args.Select(p => p.Type))))
                    Errors.Add(new(at, $"Duplicate constructor for {scope}"));
                var fn = new Function(scope + ".#ctor" + owner.Constructors.Count, at, Kind.Void, args, null, owner);
                if (accessKey != null)
                {
                    policies[fn.Name] = policies[accessKey];
                    foreach (var p in args) ValidateSignature(fn.Name, p.Type, at);
                }
                if (lib) library.Add(fn);
                owner.Constructors.Add(fn);
                chains.Add(fn, chain);
                definitions.Add(fn, body);
            }
            foreach (var ctor in d.constructor())
            {
                if (ctor.ID().GetText() != d.ID().GetText()) Error(ctor, "Constructor name must match class");
                Constructor(At(ctor), Parameters(ctor.param()), ctor.block().statement(), ctor.chain(), Join(scope, "#decl" + ctor.Start.TokenIndex));
            }
            if (owner.Constructors.Count == 0) Constructor(At(d), [], [], []);
        }

        foreach (var f in d.function())
        {
            if (f.parameters() != null) continue;
            var id = f.ID().GetText();
            var name = Join(scope, id);
            if (types.ContainsKey(id)) Error(f, "Function name conflicts with a primitive conversion");
            var parameters = Parameters(f.param());
            var result = TypeOf(f.spec());
            if (f.variadic != null && (f.external()?.convention.Text != "cdecl" || result.Record != null || parameters.Any(p => p.Type.Record != null)))
                Error(f, "Variadic functions require a scalar cdecl import");
            Import? import = null;
            if (f.external() is { } ext)
            {
                var names = ext.STRING().Select(t => t.GetText().Trim('"')).ToArray();
                if (f.block() != null || owner != null || result.Tag is Kind.Object or Kind.Array || parameters.Any(p => p.Type.Tag is Kind.Object or Kind.Array || p.Type.Tag == Kind.Ref && !(lib && scope == "ThreadHost" && p.Type.Referent == Kind.Int)) || names.Any(n => !Regex.IsMatch(n, @"^[A-Za-z0-9_][A-Za-z0-9_.-]*$"))
                    || !Regex.IsMatch(names[^1], @"^[A-Za-z_][A-Za-z0-9_]*$"))
                    Error(f, "Invalid external declaration or native name");
                if (ext.convention.Text == "&" && (parameters.Length != 0 || result.Tag != Kind.Pointer))
                    Error(f, "A data export requires a parameterless typed pointer accessor");
                import = new(names[0], names.Length == 3 ? names[1] : names[0], ext.convention.Text, names[^1], f.variadic != null);
            }
            else if (f.block() == null && owner == null) Error(f, "Expected a function body");
            var fn = new Function(name, At(f), result, parameters, import, owner)
            { Contract = f.block() == null && import == null };
            var access = overloadKeys[(name, f)];
            functionKeys[fn] = access;
            if (owner != null)
            {
                if (owner.Fields.Any(field => field.Name == id) || owner.Methods.Any(m => m.Signature == fn.Signature))
                    Error(f, $"Duplicate member {fn.Signature}");
                fn.Slot = owner.Methods.Count + 1;
                owner.Methods.Add(fn);
            }
            else
            {
                var global = policies[access].Own == Access.Global;
                if (groups[name].Any(other => other.Signature == fn.Signature)) Error(f, "Duplicate symbol " + name);
                else if (global && groups.Any(pair => pair.Key != name && !classes.ContainsKey(Parent(pair.Key)) &&
                    pair.Value.Any(other => policies[AccessKey(other)].Own == Access.Global && other.Signature == fn.Signature)))
                    Error(f, "Duplicate global " + id);
                if (groups[name].Count > 0) fn.Slot = groups[name].Count;
            }
            groups[name].Add(fn);
            ValidateSignature(access, result, At(f));
            foreach (var p in parameters) ValidateSignature(access, p.Type, At(f));
            if (lib) library.Add(fn);
            if (f.block() != null) definitions.Add(fn, f.block().statement());
        }
    }

    sealed class BindingError(Diagnostic diagnostic) : Exception(diagnostic.Message)
    {
        public Diagnostic Diagnostic => diagnostic;
    }

}
