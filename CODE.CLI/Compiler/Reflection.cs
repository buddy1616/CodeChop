using static CODE.Compiler.CodeParser;

namespace CODE.Compiler;

record Descriptor(CodeType Subject, Value? Instance) : Value(Kind.String);

public sealed partial class Compilation
{
    bool IsReflectionLibrary(Function fn) => classes.TryGetValue("Reflection.TypeInfo",out var info) &&
        IsLibrary(info.Initialize) && fn.At.File == info.Initialize.At.File;

    // Specialize dispatch as ordinary checked CODE expressions. The usual binder
    // handles conversions, access checks, virtual dispatch, ARC and reachability.
    StatementContext[] ReflectionBody(Function fn, StatementContext[] fallback)
    {
        if (Parent(fn.Name) != "Reflection" || !IsReflectionLibrary(fn) ||
            !functionArguments.ContainsKey(fn) || !environment.TryGetValue("T",out var type)) return fallback;
        var action = fn.MethodName.Split('$')[0];
        if (action is not ("read" or "write" or "invoke" or "construct") || fn.Owner != null) return fallback;
        var cls = type.Class ?? throw Problem(fn.At, "Reflective operations require a concrete class");
        if (!Accessible(cls.Name,"")) throw Problem(fn.At, "Reflection requires an accessible type");
        var cases = new List<(string Name, string Key, string Path, string Test, string Body)>();
        bool Supported(CodeType t) => t.Tag is not (Kind.Ref or Kind.Record or Kind.NativeFn or Kind.Pointer or Kind.Ptr)
            && t.Class?.Callable == null && (t.Class == null || Accessible(t.Class.Name, ""));
        void Visit(View view, string receiver)
        {
            var owner = view.Class;
            if (action is "read" or "write")
            {
                foreach (var f in owner.Fields.Where(f => Accessible(Join(owner.Name,f.Name),"") && Supported(f.Type)))
                {
                    string access = receiver + "." + f.Name;
                    string body = action == "read" ? $"return Reflection.box({access});" :
                        $"{access} = input.get<{Display(f.Type)}>(); return;";
                    cases.Add((f.Name, f.Name, view.Label, "true", body));
                }
            }
            else
            {
                foreach (var method in (action == "construct" ? owner.Constructors : owner.Methods).ToArray())
                {
                    if (!Accessible(AccessKey(method),"") || method.MethodName.Contains('$') ||
                        !Supported(method.Result) || !method.Parameters.All(p => Supported(p.Type))) continue;
                    var types = method.Parameters.Select(p => Display(p.Type)).ToArray();
                    var test = $"inputs.length == {types.Length}" + string.Concat(types.Select((t,i) => $" && inputs[{i}].holds<{t}>()"));
                    var args = string.Join(",", types.Select((t,i) => $"inputs[{i}].get<{t}>()"));
                    var call = $"{receiver}.{method.MethodName}({args})";
                    var body = action == "construct" ? $"return new T({args});" :
                        method.Result == Kind.Void ? $"{call}; return null;" : $"return Reflection.box({call});";
                    cases.Add((method.MethodName, method.Signature, view.Label, test, body));
                }
            }
            if (action != "construct")
                foreach (var child in view.Children) Visit(child, child.Edge!.Alias is { } alias ? receiver + "." + alias : $"(({Display(child.Class.Type)}){receiver})");
        }
        Visit(cls.Root,"subject");
        var code = new System.Text.StringBuilder();
        foreach (var c in cases)
        {
            var test = c.Test;
            if (action != "construct")
            {
                var key = $"key == \"{c.Path}.{c.Name}\"";
                if (cases.Count(other => other.Key == c.Key) == 1) key += $" || key == \"{c.Name}\"";
                test = $"({key}) && ({test})";
            }
            code.AppendLine($"if ({test}) {{ {c.Body} }}");
        }
        var lexer = new CodeLexer(new Antlr4.Runtime.AntlrInputStream(code.ToString()));
        lexer.RemoveErrorListeners();
        lexer.AddErrorListener(new Errors(fn.At.File, Errors));
        var parser = new CodeParser(new Antlr4.Runtime.CommonTokenStream(lexer));
        parser.RemoveErrorListeners();
        var result = parser.unit();
        if (parser.NumberOfSyntaxErrors != 0) throw Problem(fn.At, "Unsupported reflective signature on " + type);
        return [..result.statement(), ..fallback];
    }

    internal string Display(CodeType type)
    {
        if (type.Array != null) return Display(type.Array.Element) + "[]";
        if (type.Class is { } c && origins.TryGetValue(c, out var name))
            return name + "<" + string.Join(",", classArguments[c].Values.Select(Display)) + ">";
        if (type.Tag == Kind.Inline) return Display(type.Element!.Element) + "[" + type.Length + "]";
        if (type.Tag == Kind.Pointer) return "Pointer<" + Display(type.Element!.Element);
        return type.Tag <= Kind.String ? type.Tag.ToString().ToLowerInvariant() : type.ToString();
    }

    // Each record uses separators outside the CODE identifier alphabet.
    internal string Describe(CodeType type)
    {
        string Visibility(string key) => (policies.GetValueOrDefault(key)?.Own ?? Access.Public).ToString().ToLowerInvariant();
        var full = Display(type);
        var kind = type.Class is { } cls ? cls.IsStruct ? "struct" : "class" :
            type.Record is { } r ? r.Union ? "union" : "native" :
            type.Enum != null ? "enum" : type.Array != null ? "array" : "primitive";
        var element = type;
        while (element.Array is { } array) element = array.Element;
        string definition = Display(element).Split('<')[0];
        var identity = Modules?.Imports.Values.FirstOrDefault(m => m.Exports.Contains(definition))?.Name
            ?? (element.Class is { } c && IsLibrary(c.Initialize) || element.Tag <= Kind.Ptr ? "CODE" : Modules?.Output?.Name ?? "application");
        var name = full[(full.Split('<')[0].LastIndexOf('.')+1)..];
        var rows = new List<string> { $"{name}|{full}|{identity}|{kind}|{type.Record?.Size ?? 0}|{type.Record?.Alignment ?? 0}|{Visibility(type.Class?.Name ?? full)}" };
        if (type.Record is { } native)
            foreach (var (id,f) in native.Fields)
                rows.Add($"F|{id}|{Display(f.Type)}|{full}|{f.Offset}|{f.Width}|{f.Shift}|public");
        if (type.Enum != null)
            foreach (var (id,n) in type.Enum.Values) rows.Add($"E|{id}|{n}");
        if (type.Class is { } root)
        {
            foreach (var edge in root.Bases) rows.Add($"B|{edge.Label}|{Display(edge.Class.Type)}");
            foreach (var view in root.Root.Tree())
            {
                var owner = view.Class;
                foreach (var field in owner.Fields)
                    if (Accessible(Join(owner.Name,field.Name),""))
                        rows.Add($"F|{field.Name}|{Display(field.Type)}|{view.Label}|-1|0|0|{Visibility(Join(owner.Name,field.Name))}");
                foreach (var fn in owner.Methods.Concat(view.Parent == null ? owner.Constructors : []))
                    if (Accessible(AccessKey(fn),"") && !fn.MethodName.Contains('$'))
                        rows.Add($"M|{(owner.Constructors.Contains(fn) ? "#ctor" : fn.MethodName)}|{Display(fn.Result)}|{view.Label}|{Visibility(AccessKey(fn))}" +
                            string.Concat(fn.Parameters.Select(p => "|" + Display(p.Type))));
            }
        }
        return string.Join(";",rows);
    }
}

sealed partial class LLVM
{
    bool descriptors;
    string Describe(Descriptor d)
    {
        if (d.Instance == null) return Literal(program.Describe(d.Subject));
        var value = EmitValue(d.Instance);
        if (d.Subject.Tag != Kind.Object)
        {
            Release(d.Subject,value);
            return Literal(program.Describe(d.Subject));
        }
        descriptors = true;
        Guard(value);
        var cell = Temp($"getelementptr ptr, ptr {Table(value)}, i64 -1");
        var result = Temp($"load ptr, ptr {cell}");
        Release(d.Subject,value);
        return result;
    }
}
