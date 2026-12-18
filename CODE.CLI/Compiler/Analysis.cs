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
    readonly HashSet<string> classes = [];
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

    readonly Dictionary<string, Kind> types = Enum.GetValues<Kind>().ToDictionary(k => k.ToString().ToLowerInvariant());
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

        Entry = new("main.#entry", start, Kind.Void, [], null, false);
        mode ??= top.Length > 0 ? "Freeball" : "Standard";
        if (mode == "Standard")
        {
            if (!functions.TryGetValue("main.Program.main", out var main) || !main.Instance ||
                main.Result != Kind.Void || main.Parameters.Length != 0 || library.Contains(main))
                Errors.Add(new(start, "Expected class Program with void main()"));
            else
            {
                Entry.Calls.Add(main);
                Entry.Body.Add(new Evaluate(new Invoke(main, [])));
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

    public IEnumerable<Function> Reachable()
    {
        var seen = new HashSet<Function>();
        var pending = new Stack<Function>();
        pending.Push(Entry);
        while (pending.TryPop(out var fn))
        {
            if (!seen.Add(fn)) continue;
            yield return fn;
            foreach (var child in fn.Calls) pending.Push(child);
        }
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
                if (functions.ContainsKey(scope) || classes.Contains(scope)) Error(d, $"Duplicate symbol {scope}");
                spaces.Add(scope);
            }
            foreach (var nested in d.decl()) Declare(nested, scope, lib);
            return;
        }
        if (scope == "") scope = "main";
        bool instance = d.ID() != null;
        if (instance)
        {
            bool global = scope == "struct";
            scope = Join(scope, d.ID().GetText());
            Index(d, scope, true, global);
            if (spaces.Contains(scope) || functions.ContainsKey(scope) || !classes.Add(scope))
                Error(d, $"Duplicate symbol {scope}");
        }
        foreach (var f in d.function())
        {
            var name = Join(scope, f.ID().GetText());
            if (types.ContainsKey(f.ID().GetText())) Error(f, "Function name conflicts with a primitive conversion");
            Kind TypeOf(PathContext t)
            {
                if (!types.TryGetValue(t.GetText(), out var kind)) Error(t, $"Unknown type {t.GetText()}");
                return kind;
            }
            var parameters = f.param().Select(p => new Parameter(p.ID().GetText(), TypeOf(p.path()))).ToArray();
            if (parameters.Any(p => p.Type == Kind.Void) || parameters.DistinctBy(p => p.Name).Count() != parameters.Length)
                Error(f, "Void or duplicate parameter");
            Import? import = null;
            if (f.external() is { } ext)
            {
                var names = ext.STRING().Select(t => t.GetText().Trim('"')).ToArray();
                if (f.block() != null || instance || names.Any(n => !Regex.IsMatch(n, @"^[A-Za-z0-9_][A-Za-z0-9_.-]*$"))
                    || !Regex.IsMatch(names[^1], @"^[A-Za-z_][A-Za-z0-9_]*$"))
                    Error(f, "Invalid external declaration or native name");
                import = new(names[0], names.Length == 3 ? names[1] : names[0], ext.convention.Text, names[^1]);
            }
            else if (f.block() == null) Error(f, "Expected a function body");
            var fn = new Function(name, At(f), TypeOf(f.path()), parameters, import, instance);
            if (classes.Contains(name) || spaces.Contains(name) || !functions.TryAdd(name, fn))
                Error(f, $"Duplicate symbol {name}");
            if (!instance) Index(f, name, false, d.Start.Text == "global" || scope == "struct");
            if (lib) library.Add(fn);
            if (f.block() != null) definitions.Add(fn, f.block().statement());
        }
    }

    sealed class BindingError(Diagnostic diagnostic) : Exception(diagnostic.Message)
    {
        public Diagnostic Diagnostic => diagnostic;
    }

}
