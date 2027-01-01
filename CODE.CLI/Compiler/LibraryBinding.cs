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
    readonly Dictionary<IParseTree,string> interfaceValues = [];
    string Declaration(IParseTree node, bool open)
    {
        if (interfaceValues.TryGetValue(node, out var constant)) return constant;
        if (open && (node is DeclContext { } d && d.parameters() != null ||
            node is FunctionContext f && f.parameters() != null))
        {
            var syntax = (Antlr4.Runtime.ParserRuleContext)node;
            return syntax.Start.InputStream.GetText(new Antlr4.Runtime.Misc.Interval(syntax.Start.StartIndex,syntax.Stop.StopIndex));
        }
        if (node is BlockContext) return "{}";
        if (node is ITerminalNode) return node.GetText();
        var parts = new List<string>();
        for (int i = 0; i < node.ChildCount; i++)
        {
            var child = node.GetChild(i);
            if (node is FieldContext && child.GetText() == "=") return string.Join(" ",parts) + ";";
            if (node is ConstructorContext && child.GetText() == ":") return string.Join(" ",parts) + "{}";
            parts.Add(Declaration(child, open));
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
        if (m == null || !m.Exports.Contains(key) && !m.TemplateDependencies.Contains(key)) return;
        if (d.function().Any(f => f.external() != null) ||
            d.macro().Any(a => a.parameters() != null || a.DATA_BLOCK() != null))
            throw new InvalidDataException("Inline data and external exports are unsupported for " + key);
        if (d.ID() == null && d.function().Length == 1 && groups.ContainsKey(key) &&
            !m.TemplateDependencies.Contains(key) && !Accessible(overloadKeys[(key,d.function(0))],"")) return;
        collected.Add(key);
        // Consumers need the evaluated value even when its dependencies are private.
        foreach (var macro in d.macro())
        {
            if (macro.ID() == null) continue;
            var name = Join(d.ID() == null ? scope : key, macro.ID().GetText());
            if (aliases.GetValueOrDefault(name)?.Literal is { } value)
                interfaceValues[(IParseTree?)macro.expr() ?? macro.spec()] = EncodeConstant(value);
        }
        foreach (var item in d.enumItem())
            if (item.expr() is { } expression) interfaceValues[expression] = enums[key].Values[item.ID().GetText()].ToString();
        if (d.nativeDecl() is { } record)
        {
            if (record.expr() is { } pack) interfaceValues[pack] = records[key].Pack!.Value.ToString();
            foreach (var field in record.nativeField())
                if (field.expr() is { } length)
                {
                    var resolved = records[key].Fields[field.ID().GetText()];
                    interfaceValues[length] = (field.width != null ? resolved.Width : resolved.Type.Length).ToString();
                }
        }
        string text = Declaration(d, m.ExportGenericTemplates);
        for (string current = scope; current != ""; current = Parent(current))
        {
            var rule = policies[current];
            string access = rule == new Policy(Access.Public, Access.Public) ? "" :
                $"{rule.Own} {rule.Contents} ".ToLowerInvariant();
            text = $"{access}namespace {Short(current)} {{ {text} }}";
        }
        m.Declarations.Add(text);
    }

    static string EncodeConstant(Constant value)
    {
        var data = value.Data;
        return value.Type.Tag switch
        {
            // CODE accepts literal Unicode but only a small set of escape sequences.
            Kind.String => "\"" + data.Replace("\\","\\\\").Replace("\"","\\\"")
                .Replace("\n","\\n").Replace("\r","\\r").Replace("\t","\\t") + "\"",
            Kind.Float or Kind.Double => BitConverter.Int64BitsToDouble(Convert.ToInt64(data,16))
                .ToString("R", System.Globalization.CultureInfo.InvariantCulture) + (value.Type == Kind.Float ? "f" : "d"),
            Kind.Long => data + "L", Kind.Uint => data + "U", Kind.Ulong => data + "UL",
            Kind.Enum => "(" + value.Type.Enum!.Name + ")" + data,
            Kind.Char or Kind.Byte or Kind.Sbyte or Kind.Short or Kind.Ushort or Kind.Nint or Kind.Nuint =>
                "(" + value.Type.Tag.ToString().ToLowerInvariant() + ")" + data,
            _ => data
        };
    }

    void BindModules(Modules modules)
    {
        foreach (var (path,m) in modules.Imports)
            foreach (var key in m.TemplateDependencies) hiddenDependencies.Add(key, path);
        foreach (var (path,m) in modules.Imports) BindInterface(m,path);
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
        interfacesBound = true;
        foreach (var (id, type) in instances)
            if (type.Class is { } cls && origins.ContainsKey(cls))
                RequireAvailable(cls.Initialize.At.File, id, cls.Initialize.At);
    }

    void BindInterface(Interface m, string? path)
    {
        bool Local(string source) => path == null ? !Imported(source) : path == source;
        var layout = new List<string>();
        var closed = PrepareSpecializations(m, path);
        void CheckType(CodeType type)
        {
            if (type.Signature is { } callback)
            {
                CheckType(callback.Contract.Result);
                foreach (var p in callback.Contract.Parameters) CheckType(p.Type);
            }
            if (type.Element != null) CheckType(type.Element.Element);
            if (type.Array != null) CheckType(type.Array.Element);
            if (type.Class?.Callable is { } contract)
            {
                // A callback can be invoked exclusively by another module.
                Entry.VirtualCalls.Add(contract);
                CheckType(contract.Result);
                foreach (var arg in contract.Parameters) CheckType(arg.Type);
                return;
            }
            if (type.Class is { } weak && IsWeak(weak))
            {
                CheckType(classArguments[weak]["T"]);
                Shared.Add(weak);
                Entry.Allocations.Add(weak);
                Entry.VirtualCalls.UnionWith(weak.Methods);
                return;
            }
            if (type.Class is { } standard && library.Contains(standard.Initialize) && standard.Name.StartsWith("Exceptions.")) return;
            if (type.Class is { } instance && origins.TryGetValue(instance, out var origin) &&
                (m.Exports.Contains(origin) || Modules!.Identities.Contains(origin)))
            {
                if (!closed.Contains(instance.Name) && !Shared.Contains(instance))
                    throw new InvalidDataException("List generic interface types as explicit specializations: " + origin);
                return;
            }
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
            var symbol = "CODE_3_" + Modules.Hash(m.Name + "/" + id)[..32];
            if (path != null)
            {
                f.Symbol = symbol;
                if (Modules!.Output != null && Modules.Embedded.GetValueOrDefault(m.Name) == Modules.Output.Name)
                    Modules.Forwarded.Add(symbol);
            }
            else
            {
                f.Boundary = symbol;
                Modules!.Boundaries.Add(f);
            }
        }
        foreach (var key in m.Exports.Concat(m.TemplateDependencies).Concat(closed))
        {
            bool dependency = m.TemplateDependencies.Contains(key);
            if (dependency && (!groups.ContainsKey(key) || classes.ContainsKey(Parent(key)) || m.Exports.Contains(key)))
                throw new InvalidDataException("Template dependencies must be separate namespace functions " + key);
            if (!policies.ContainsKey(key) || !dependency && !Accessible(key,"") || path == null && !collected.Contains(key) && !closed.Contains(key))
                throw new InvalidDataException("Unknown, inaccessible or unsupported export " + key);
            if (templates.ContainsKey(key)) continue;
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
                Entry.VirtualCalls.UnionWith(cls.Methods);
                if (cls.Missing.Count == 0)
                {
                    Entry.Allocations.Add(cls);
                    foreach (var v in cls.Root.Tree()) Entry.VirtualCalls.UnionWith(v.Class.Methods);
                }
            }
            else if (groups.TryGetValue(key,out var functions))
            {
                foreach (var f in functions.Where(f => dependency || Accessible(AccessKey(f),""))) Bind(f);
            }
            else if (records.TryGetValue(key,out var record))
            {
                layout.Add($"{key} size {record.Size} align {record.Alignment}");
                foreach (var (name,field) in record.Fields)
                {
                    CheckType(field.Type);
                    var bits = field.Width == 0 ? "" : $" bit {field.Shift} width {field.Width}";
                    layout.Add($"{key} {name} {field.Type} at {field.Offset}{bits}");
                }
            }
            else if (aliases.TryGetValue(key,out var alias))
            {
                if (alias.Type is { } t) CheckType(t);
                if (alias.Target is { } targetName && !m.Exports.Contains(targetName) && !Modules!.Identities.Contains(targetName))
                    throw new InvalidDataException("Export the alias target " + targetName);
                layout.Add($"{key} alias {alias.Target ?? alias.Type?.ToString() ?? alias.Literal?.Type + "=" + alias.Literal?.Data}");
            }
            else if (!enums.ContainsKey(key))
                throw new InvalidDataException("Unsupported library declaration " + key);
        }
        if (path == null) m.Layout.AddRange(layout);
        else if (!layout.SequenceEqual(m.Layout)) throw new InvalidDataException("Incompatible class layout or signature " + path);
    }
}
