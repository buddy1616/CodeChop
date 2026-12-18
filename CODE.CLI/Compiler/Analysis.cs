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
    readonly Dictionary<string, Function> functions = [];
    readonly HashSet<string> spaces = ["main", "struct"];
    readonly Dictionary<string, ClassDef> classes = [];
    readonly List<(string File, DeclContext Node, string Scope, ClassDef? Owner, bool Library)> signatures = [];
    readonly Dictionary<Function, ChainContext[]> chains = [];
    readonly Dictionary<ClassDef, FieldContext[]> initializers = [];
    readonly Dictionary<Function, StatementContext[]> definitions = [];
    readonly Dictionary<(bool IsClass, string Name), string> globals = [];
    readonly Dictionary<(bool IsClass, string Name), List<string>> candidates = [];

    // Index suffixes once so import-free calls do not scan every symbol.
    void Index(ParserRuleContext node, string fullName, bool isClass, bool global)
    {
        var name = fullName;
        int dot;
        while ((dot = name.IndexOf('.')) >= 0)
        {
            name = name[(dot + 1)..];
            var key = (isClass, name);
            if (!candidates.TryGetValue(key, out var matches)) candidates.Add(key, matches = []);
            matches.Add(fullName);
        }
        if (global && !globals.TryAdd((isClass, name), fullName))
            Error(node, $"Duplicate global {name}");
    }

    readonly Dictionary<string, Kind> types = Enum.GetValues<Kind>().Where(k => k != Kind.Object).ToDictionary(k => k.ToString().ToLowerInvariant());
    readonly HashSet<Function> library = [];
    string file = "";
    Location At(ParserRuleContext node) => new(file, node.Start.Line, node.Start.Column + 1);
    void Error(ParserRuleContext node, string message) => Errors.Add(new(At(node), message));

    public Compilation(IEnumerable<(string Path, string Text)> sources, string? mode, string project,
        IEnumerable<(string Path, string Text)>? standard = null)
    {
        StatementContext[] top = [];
        Location start = new(project, 1, 1);
        void Discover((string Path, string Text) source, bool lib)
        {
            file = source.Path;
            var listener = new Errors(file, Errors);
            var lexer = new CodeLexer(new AntlrInputStream(source.Text));
            lexer.RemoveErrorListeners();
            lexer.AddErrorListener(listener);
            var parser = new CodeParser(new CommonTokenStream(lexer));
            parser.RemoveErrorListeners();
            parser.AddErrorListener(listener);
            int before = Errors.Count;
            var unit = parser.unit();
            if (Errors.Count != before) return;
            foreach (var d in unit.decl()) Declare(d, "", lib);
            if (unit.statement().Length == 0) return;
            if (lib || mode == "Standard")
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
        foreach (var source in sources) Discover(source, false);
        foreach (var source in standard ?? []) Discover(source, true);
        if (Errors.Count > 0) return;

        // Resolve all field and function signatures after every class name is indexed.
        foreach (var signature in signatures)
        {
            file = signature.File;
            DeclareMembers(signature.Node, signature.Scope, signature.Owner, signature.Library);
        }
        if (Errors.Count != 0) return;
        BuildHierarchies();
        if (Errors.Count > 0) return;
        foreach (var (cls, fields) in initializers)
        {
            try { new Binder(this, cls.Initialize).Initialize(cls, fields); }
            catch (BindingError e) { Errors.Add(e.Diagnostic); }
        }

        Entry = new("main.#entry", start, Kind.Void, [], null, null);
        mode ??= top.Length > 0 ? "Freeball" : "Standard";
        if (mode == "Standard")
        {
            var program = classes.GetValueOrDefault("main.Program");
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

        foreach (var (fn, body) in definitions)
        {
            try { new Binder(this, fn).Bind(body); }
            catch (BindingError e) { Errors.Add(e.Diagnostic); }
        }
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

    void Declare(DeclContext d, string scope, bool lib)
    {
        if (d.path() is { } path)
        {
            foreach (var part in path.GetText().Split('.'))
            {
                scope = Join(scope, part);
                if (functions.ContainsKey(scope) || classes.ContainsKey(scope)) Error(d, $"Duplicate symbol {scope}");
                spaces.Add(scope);
            }
            foreach (var nested in d.decl()) Declare(nested, scope, lib);
            return;
        }
        if (scope == "") scope = "main";
        ClassDef? owner = null;
        if (d.ID() != null)
        {
            bool global = scope == "struct";
            scope = Join(scope, d.ID().GetText());
            Index(d, scope, true, global);
            owner = new ClassDef(scope, At(d));
            if (spaces.Contains(scope) || functions.ContainsKey(scope) || !classes.TryAdd(scope, owner))
                Error(d, $"Duplicate symbol {scope}");
        }
        signatures.Add((file, d, scope, owner, lib));
    }

    ClassDef ResolveClass(string scope, string name, Location location)
    {
        for (; ; scope = Parent(scope))
        {
            if (classes.TryGetValue(Join(scope, name), out var cls)) return cls;
            if (scope == "") break;
        }
        if (globals.TryGetValue((true, name), out var global)) return classes[global];
        var found = candidates.GetValueOrDefault((true, name)) ?? [];
        if (found.Count == 1) return classes[found[0]];
        throw new BindingError(new(location, found.Count == 0 ? $"Unknown type {name}" : $"Ambiguous type {name}"));
    }

    void DeclareMembers(DeclContext d, string scope, ClassDef? owner, bool lib)
    {
        CodeType TypeOf(PathContext t)
        {
            if (types.TryGetValue(t.GetText(), out var kind)) return kind;
            try { return ResolveClass(scope, t.GetText(), At(t)).Type; }
            catch (BindingError e) { Errors.Add(e.Diagnostic); return Kind.Void; }
        }

        Parameter[] Parameters(ParamContext[] parameters)
        {
            var args = parameters.Select(p => new Parameter(p.ID().GetText(), TypeOf(p.path()))).ToArray();
            if (args.Any(p => p.Type == Kind.Void || p.Name is "this" or "base") || args.DistinctBy(p => p.Name).Count() != args.Length)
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
                    var cls = ResolveClass(Parent(scope), parent.path().GetText(), At(parent));
                    if (alias is "base" or "this" || alias != null && owner.Bases.Any(b => b.Alias == alias))
                        Error(parent, "Invalid or duplicate superclass alias");
                    owner.Bases.Add(new(cls, alias, owner.Bases.Count));
                }
                catch (BindingError e) { Errors.Add(e.Diagnostic); }
            }
            foreach (var field in d.field())
            {
                string name = field.ID().GetText();
                var type = TypeOf(field.path());
                if (type == Kind.Void || name is "this" or "base" || owner.Bases.Any(b => b.Alias == name) || owner.Fields.Any(f => f.Name == name))
                    Error(field, $"Invalid or duplicate field {name}");
                owner.Fields.Add(new(owner, owner.Fields.Count, name, type));
            }
            initializers.Add(owner, d.field());
            void Constructor(Location at, Parameter[] args, StatementContext[] body, ChainContext[] chain)
            {
                if (owner.Constructors.Any(other => other.Parameters.Select(p => p.Type).SequenceEqual(args.Select(p => p.Type))))
                    Errors.Add(new(at, $"Duplicate constructor for {scope}"));
                var fn = new Function(scope + ".#ctor" + owner.Constructors.Count, at, Kind.Void, args, null, owner);
                owner.Constructors.Add(fn);
                chains.Add(fn, chain);
                definitions.Add(fn, body);
            }
            foreach (var ctor in d.constructor())
            {
                if (ctor.ID().GetText() != d.ID().GetText()) Error(ctor, "Constructor name must match class");
                Constructor(At(ctor), Parameters(ctor.param()), ctor.block().statement(), ctor.chain());
            }
            if (owner.Constructors.Count == 0) Constructor(At(d), [], [], []);
        }

        foreach (var f in d.function())
        {
            var id = f.ID().GetText();
            var name = Join(scope, id);
            if (types.ContainsKey(id)) Error(f, "Function name conflicts with a primitive conversion");
            var parameters = Parameters(f.param());
            var result = TypeOf(f.path());
            Import? import = null;
            if (f.external() is { } ext)
            {
                var names = ext.STRING().Select(t => t.GetText().Trim('"')).ToArray();
                if (f.block() != null || owner != null || result.Class != null || parameters.Any(p => p.Type.Class != null) || names.Any(n => !Regex.IsMatch(n, @"^[A-Za-z0-9_][A-Za-z0-9_.-]*$"))
                    || !Regex.IsMatch(names[^1], @"^[A-Za-z_][A-Za-z0-9_]*$"))
                    Error(f, "Invalid external declaration or native name");
                import = new(names[0], names.Length == 3 ? names[1] : names[0], ext.convention.Text, names[^1]);
            }
            else if (f.block() == null && owner == null) Error(f, "Expected a function body");
            var fn = new Function(name, At(f), result, parameters, import, owner)
            { Contract = f.block() == null && import == null };
            if (owner != null)
            {
                if (owner.Fields.Any(field => field.Name == id) || owner.Methods.Any(m => m.Signature == fn.Signature))
                    Error(f, $"Duplicate member {fn.Signature}");
                fn.Slot = owner.Methods.Count + 1;
                owner.Methods.Add(fn);
            }
            else
            {
                if (classes.ContainsKey(name) || spaces.Contains(name) || !functions.TryAdd(name, fn))
                    Error(f, $"Duplicate symbol {name}");
                Index(f, name, false, d.Start.Text == "global" || scope == "struct");
            }
            if (lib) library.Add(fn);
            if (f.block() != null) definitions.Add(fn, f.block().statement());
        }
    }

    sealed class BindingError(Diagnostic diagnostic) : Exception(diagnostic.Message)
    {
        public Diagnostic Diagnostic => diagnostic;
    }

}
