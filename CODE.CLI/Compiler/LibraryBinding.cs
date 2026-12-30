using Antlr4.Runtime.Tree;
using System.Text.RegularExpressions;
using static CODE.Compiler.CodeParser;

namespace CODE.Compiler;

public sealed partial class Compilation
{
    internal Modules? Modules { get; }
    internal bool Imported(string file) => Modules?.Imports.ContainsKey(file) == true;
    readonly HashSet<string> collected = [];
    internal readonly HashSet<ClassDef> Shared = [];

    // Serialize only the declaration grammar. Empty blocks distinguish implementations
    // from abstract slots. Constructor chains and field initializers live in the binary.
    static string Declaration(IParseTree node)
    {
        if (node is BlockContext) return "{}";
        if (node is ITerminalNode) return node.GetText();
        var parts = new List<string>();
        for (int i = 0; i < node.ChildCount; i++)
        {
            var child = node.GetChild(i);
            if (node is FieldContext && child.GetText() == "=") return string.Join(" ",parts) + ";";
            if (node is ConstructorContext && child.GetText() == ":") return string.Join(" ",parts) + "{}";
            parts.Add(Declaration(child));
        }
        return string.Join(" ", parts);
    }

    void CollectInterface(DeclContext d, string scope)
    {
        if (Imported(file)) return;
        if (d.path() != null)
        {
            foreach (var child in d.decl()) CollectInterface(child, Join(scope,d.path().GetText()));
            return;
        }
        var m = Modules!.Output;
        if (scope == "") scope = defaultSpace;
        var id = d.ID() ?? d.nativeDecl()?.ID() ?? d.function().FirstOrDefault()?.ID() ?? d.macro().FirstOrDefault()?.ID();
        if (id == null) return;
        string key = Join(d.shape?.Text == "struct" ? "struct" : scope,id.GetText());
        if (Modules.Identities.Contains(key)) throw new InvalidDataException("Conflicting imported identity " + key);
        if (m == null || !m.Exports.Contains(key)) return;
        if (d.parameters() != null || d.function().Any(f => f.parameters() != null || f.external() != null) ||
            d.macro().Any(a => a.parameters() != null || a.DATA_BLOCK() != null))
            throw new InvalidDataException("Generic, inline data and external exports are unsupported for " + key);
        if (d.ID() == null && d.function().Length == 1 && groups.ContainsKey(key) &&
            !Accessible(overloadKeys[(key,d.function(0))],"")) return;
        collected.Add(key);
        string text = Declaration(d);
        for (string current = scope; current != ""; current = Parent(current))
        {
            var rule = policies[current];
            string access = rule == new Policy(Access.Public, Access.Public) ? "" :
                $"{rule.Own} {rule.Contents} ".ToLowerInvariant();
            text = $"{access}namespace {Short(current)} {{ {text} }}";
        }
        m.Declarations.Add(text);
    }

    void BindModules(Modules modules)
    {
        foreach (var (path,m) in modules.Imports) BindInterface(m,path);
        foreach (var cls in classes.Values)
            if (!Imported(cls.Initialize.At.File) && cls.Bases.Any(b => Imported(b.Class.Initialize.At.File)))
                throw new InvalidDataException("Subclassing imported classes is unsupported in ABI 1");
        if (modules.Output is { } output)
        {
            BindInterface(output,null);
            foreach (var (key,symbol) in output.NativeExports)
            {
                if (!output.Exports.Contains(key) || !groups.TryGetValue(key,out var group) ||
                    group.Where(f => f.Owner == null && Accessible(AccessKey(f),"")).ToArray() is not [var fn])
                    throw new InvalidDataException("Expected one unambiguous exported namespace function for " + key);
                if (!Regex.IsMatch(symbol,@"\A[A-Za-z_][A-Za-z_0-9]*\z") || symbol.StartsWith("CODE_") ||
                    symbol is "main" or "_fltused" || !modules.Native.TryAdd(symbol,fn))
                    throw new InvalidDataException("Invalid or duplicate native export " + symbol);
                foreach (var t in fn.Parameters.Select(p => p.Type).Append(fn.Result))
                    if (t.Counted || t.Tag == Kind.Ref || t.Element?.Element.Counted == true)
                        throw new InvalidDataException("Unsupported native export type " + t);
            }
            if (modules.GenerateHeader) modules.Header = NativeHeader.Generate(modules.Native);
        }
    }

    void BindInterface(Interface m, string? path)
    {
        bool Local(string source) => path == null ? !Imported(source) : path == source;
        var layout = new List<string>();
        void CheckType(CodeType type)
        {
            if (type.Signature is { } callback)
            {
                CheckType(callback.Contract.Result);
                foreach (var p in callback.Contract.Parameters) CheckType(p.Type);
            }
            if (type.Element != null) CheckType(type.Element.Element);
            if (type.Array != null) CheckType(type.Array.Element);
            var name = type.Class?.Name ?? type.Record?.Name ?? type.Enum?.Name;
            if (type.Constraint != null || name != null && !m.Exports.Contains(name) && !Modules!.Identities.Contains(name))
                throw new InvalidDataException("Unsupported generic, constrained or unlisted interface type " + type);
        }
        void Bind(Function f)
        {
            if (!Local(f.At.File)) throw new InvalidDataException("Conflicting imported symbol " + f.Name);
            CheckType(f.Result);
            foreach (var p in f.Parameters) CheckType(p.Type);
            string id = $"{f.Name} {f.Signature} -> {f.Result}";
            layout.Add($"{id} slot {f.Slot} contract {f.Contract}");
            if (f.Contract) return;
            var symbol = "CODE_1_" + Modules.Hash(m.Name + "/" + id)[..32];
            if (path != null) f.Symbol = symbol;
            else
            {
                f.Boundary = symbol;
                Modules!.Boundaries.Add(f);
            }
        }
        foreach (var key in m.Exports)
        {
            if (!policies.ContainsKey(key) || !Accessible(key,"") || path == null && !collected.Contains(key))
                throw new InvalidDataException("Unknown, inaccessible or unsupported export " + key);
            if (classes.TryGetValue(key,out var cls))
            {
                Shared.Add(cls);
                foreach (var b in cls.Bases)
                {
                    CheckType(b.Class.Type);
                    layout.Add($"{key} base {b.Class.Name} as {b.Alias}");
                }
                foreach (var field in cls.Fields)
                {
                    CheckType(field.Type);
                    layout.Add($"{key} field {field.Index} {field.Name} {field.Type}");
                }
                foreach (var f in cls.Constructors.Concat(cls.Methods)) Bind(f);
                if (cls.Missing.Count == 0)
                {
                    Entry.Allocations.Add(cls);
                    foreach (var v in cls.Root.Tree()) Entry.VirtualCalls.UnionWith(v.Class.Methods);
                }
            }
            else if (groups.TryGetValue(key,out var functions))
            {
                foreach (var f in functions.Where(f => Accessible(AccessKey(f),""))) Bind(f);
            }
            else if (records.TryGetValue(key,out var record))
            {
                layout.Add($"{key} size {record.Size} align {record.Alignment}");
                foreach (var (name,field) in record.Fields)
                {
                    CheckType(field.Type);
                    layout.Add($"{key} {name} {field.Type} at {field.Offset}");
                }
            }
            else if (aliases.TryGetValue(key,out var alias))
            {
                if (alias.Type is { } t) CheckType(t);
                if (alias.Target is { } targetName && !m.Exports.Contains(targetName) && !Modules!.Identities.Contains(targetName))
                    throw new InvalidDataException("Export the alias target " + targetName);
                layout.Add($"{key} alias {alias.Target ?? alias.Type?.ToString() ?? alias.Literal?.GetText()}");
            }
            else if (!enums.ContainsKey(key))
                throw new InvalidDataException("Unsupported library declaration " + key);
        }
        if (path == null) m.Layout.AddRange(layout);
        else if (!layout.SequenceEqual(m.Layout)) throw new InvalidDataException("Incompatible class layout or signature " + path);
    }
}
