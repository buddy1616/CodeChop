using Antlr4.Runtime;
using System.Text.Json;

namespace CODE.Compiler;

public record Location(string File, int Line, int Column);
public record Diagnostic(Location At, string Message)
{
    public override string ToString() => $"{At.File}({At.Line},{At.Column}): error CODE001: {Message}";
}

public abstract record Statement(Location At);
public record Local(Location At, string Type, string Name, string Construct) : Statement(At);
public record Call(Location At, string? Receiver, string? Construct, string Name,
    string? Literal, string? Argument) : Statement(At);
public record Method(Location At, string Owner, string Name, string? Parameter, Statement[] Body)
{
    public string Key => Owner + "." + Name;
}
public record Unit(string File, (string Name, Location At)[] Classes, Method[] Methods, Statement[] Top);

class Errors(string file, List<Diagnostic> errors) : BaseErrorListener, IAntlrErrorListener<int>
{
    public override void SyntaxError(TextWriter output, IRecognizer recognizer, IToken token,
        int line, int column, string message, RecognitionException e)
        => errors.Add(new(new(file, line, column + 1), message));
    public void SyntaxError(TextWriter output, IRecognizer recognizer, int token,
        int line, int column, string message, RecognitionException e)
        => errors.Add(new(new(file, line, column + 1), message));
}

public static class Syntax
{
    public static Unit? Parse(string file, string text, List<Diagnostic> errors)
    {
        var listener = new Errors(file, errors);
        var lexer = new CodeLexer(new AntlrInputStream(text));
        lexer.RemoveErrorListeners();
        lexer.AddErrorListener(listener);
        var parser = new CodeParser(new CommonTokenStream(lexer));
        parser.RemoveErrorListeners();
        parser.AddErrorListener(listener);
        var count = errors.Count;
        var root = parser.unit();
        if (errors.Count != count) return null;

        Location At(ParserRuleContext c) => new(file, c.Start.Line, c.Start.Column + 1);
        Statement Convert(CodeParser.StatementContext s)
        {
            if (s.construction() is { } ctor)
                return new Local(At(s), s.Start.Text, s.ID().Last().GetText(), ctor.ID().GetText());
            var c = s.call();
            return new Call(At(s), c.receiver?.Text, c.construction()?.ID().GetText(), c.name.Text,
                c.STRING() is { } str ? JsonSerializer.Deserialize<string>(str.GetText()) : null,
                c.argument?.Text);
        }
        Method Read(CodeParser.MethodContext m, string owner) =>
            new(At(m), owner, m.ID(0).GetText(), m.ID(1)?.GetText(), m.statement().Select(Convert).ToArray());
        return new(file, root.typeDecl().Select(t => (t.ID().GetText(), At(t))).ToArray(),
            root.typeDecl().SelectMany(t => t.method().Select(m => Read(m, t.ID().GetText())))
                .Concat(root.method().Select(m => Read(m, ""))).ToArray(),
            root.statement().Select(Convert).ToArray());
    }
}

public record BoundCall(string Target, string? Literal, bool ForwardParameter);
public class Compilation
{
    public List<Diagnostic> Errors { get; } = [];
    public Dictionary<string, Method> Symbols { get; } = [];
    public Dictionary<string, List<BoundCall>> Bodies { get; } = [];
    readonly HashSet<string> classes = ["Console"];

    public Compilation(IEnumerable<(string Path, string Text)> sources, string? mode, string project)
    {
        var units = sources.Select(s => Syntax.Parse(s.Path, s.Text, Errors)).OfType<Unit>().ToList();
        if (Errors.Count > 0) return;
        mode ??= units.Any(u => u.Top.Length > 0) ? "Freeball" : "Standard";
        var start = new Location(project, 1, 1);
        foreach (var u in units)
        {
            foreach (var (name, at) in u.Classes)
                if (!classes.Add(name)) Errors.Add(new(at, $"Duplicate class {name}"));
            foreach (var m in u.Methods)
                if (!Symbols.TryAdd(m.Key, m)) Errors.Add(new(m.At, $"Duplicate method {m.Key}"));
            if (u.Top.Length == 0) continue;
            if (mode != "Freeball" || Symbols.ContainsKey(".#entry"))
                Errors.Add(new(u.Top[0].At, "Only one Freeball file can have top-level statements"));
            else Symbols.Add(".#entry", new(u.Top[0].At, "", "#entry", null, u.Top));
        }
        if (mode == "Standard")
            Symbols.Add(".#entry", new(start, "", "#entry", null,
                [new Call(start, null, "Program", "Main", null, null)]));
        else if (mode != "Freeball" || !Symbols.ContainsKey(".#entry"))
            Errors.Add(new(start, "Expected Standard or Freeball with top-level statements"));
        foreach (var m in Symbols.Values) Bind(m);
    }

    void Bind(Method m)
    {
        var locals = new Dictionary<string, string>();
        var body = Bodies[m.Key] = [];
        foreach (var s in m.Body)
        {
            void Error(string message) => Errors.Add(new(s.At, message));
            if (s is Local l)
            {
                if (!classes.Contains(l.Construct) || l.Construct == "Console" ||
                    (l.Type != "var" && l.Type != l.Construct))
                    Error($"Cannot construct {l.Construct} as {l.Type}");
                if (l.Name == m.Parameter || !locals.TryAdd(l.Name, l.Construct))
                    Error($"Duplicate local {l.Name}");
                continue;
            }
            var c = (Call)s;
            if (c.Argument != null && c.Argument != m.Parameter) Error($"Unknown string {c.Argument}");
            string owner = c.Construct ?? m.Owner;
            if (c.Construct == "Console") Error("Console is a namespace");
            if (c.Receiver != null)
                owner = locals.GetValueOrDefault(c.Receiver) ??
                    (c.Receiver == "Console" && m.Parameter != "Console" ? "Console" : "?");
            var key = owner + "." + c.Name;
            if (c.Receiver == null && c.Construct == null && !Symbols.ContainsKey(key)) key = "." + c.Name;
            bool hasArg = c.Literal != null || c.Argument != null;
            if (key == StandardLibrary.ConsoleApi.WriteLine)
            {
                if (!hasArg) Error("Console.WriteLine expects a string");
            }
            else if (!Symbols.TryGetValue(key, out var target))
                Error($"Unknown method {c.Receiver ?? owner}.{c.Name}");
            else if ((target.Parameter != null) != hasArg) Error($"Wrong argument count for {key}");
            body.Add(new(key, c.Literal, c.Argument != null));
        }
    }
}
