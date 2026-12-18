using System.Text;

namespace CODE.Compiler;

sealed class LLVM(NativeTarget target)
{
    readonly StringBuilder module = new();
    readonly StringBuilder code = new();
    readonly Dictionary<string, (string Library, string Signature)> imports = [];
    public IEnumerable<IGrouping<string, string>> Libraries =>
        imports.Keys.GroupBy(name => imports[name].Library);
    int serial;
    bool usesHeap;

    static string TypeOf(Kind k) => k switch
    {
        Kind.Int => "i32",
        Kind.Long => "i64",
        Kind.Float => "float",
        Kind.Double => "double",
        Kind.Char => "i8",
        Kind.Bool => "i1",
        Kind.String or Kind.Ptr => "ptr",
        Kind.Void => "void",
        _ => throw new ArgumentException()
    };

    static string Name(Function f) => f.Import?.Export ?? ("code." + f.Name.Replace("#", "$"));
    void Register(string library, string name, string signature)
    {
        if (name == "main" || target.Windows && name == "_fltused") throw new InvalidDataException("External export conflicts with native runtime");
        if (imports.TryAdd(name, (library, signature))) module.AppendLine("declare " + signature);
        else if (imports[name] != (library, signature)) throw new InvalidDataException($"Conflicting native declarations for {name}");
    }

    // Runtime primitives used only by the built-in string operations.
    void Runtime(string name, string result, string args) =>
        Register(target.CRuntime, name, $"{result} @{name}({args})");

    public string Emit(Compilation compilation)
    {
        // MSVC x64 objects reference this marker when they use floating point.
        if (target.Windows) module.AppendLine("@_fltused = global i32 0");
        foreach (var f in compilation.Reachable())
        {
            var types = f.Parameters.Select(p => TypeOf(p.Type)).ToArray();
            var result = TypeOf(f.Result);
            if (f.Import is { } ext)
            {
                // All supported conventions use the target ABI on Windows x64.
                if (!target.Windows && ext.Convention != "cdecl")
                    throw new InvalidDataException($"{ext.Convention} requires a Windows target");
                Register(target.Windows ? ext.Windows : ext.Linux, ext.Export,
                    $"{result} @{ext.Export}({string.Join(", ", types)})");
                continue;
            }
            var args = types.Select((t, i) => $"{t} %p{i}");
            code.AppendLine($"define internal {result} @{Name(f)}({string.Join(", ", args)}) {{");
            foreach (var slot in f.Slots) Line($"%s{slot.Id} = alloca {TypeOf(slot.Type)}");
            for (int i = 0; i < types.Length; i++) Line($"store {types[i]} %p{i}, ptr %s{i}");
            if (!Block(f.Body)) Line("ret void");
            code.AppendLine("}");
        }
        code.AppendLine("define i32 @main() {");
        Line($"call void @{Name(compilation.Entry)}()");
        if (usesHeap)
        {
            Runtime("free", "void", "ptr");
            Line("call void @code.release()");
            module.AppendLine("@code.heap = internal global ptr null");
            code.AppendLine("  ret i32 0\n}");
            code.AppendLine("""
                define internal void @code.release() {
                entry:
                  br label %next
                next:
                  %node = load ptr, ptr @code.heap
                  %done = icmp eq ptr %node, null
                  br i1 %done, label %end, label %release
                release:
                  %older = load ptr, ptr %node
                  store ptr %older, ptr @code.heap
                  call void @free(ptr %node)
                  br label %next
                end:
                  ret void
                }
                """);
        }
        else code.AppendLine("  ret i32 0\n}");
        return module.Append(code).ToString();
    }

    void Line(string text) => code.Append("  ").AppendLine(text);
    string Temp(string instruction)
    {
        var name = "%t" + serial++;
        Line($"{name} = {instruction}");
        return name;
    }
    string Label() => "b" + serial++;
    void Mark(string label) => code.AppendLine(label + ":");
    void Jump(string label) => Line("br label %" + label);
    void Test(string test, string yes, string no) => Line($"br i1 {test}, label %{yes}, label %{no}");

    // Each block reports whether all its paths have already terminated.
    bool Block(IEnumerable<Step> steps)
    {
        foreach (var s in steps)
        {
            switch (s)
            {
                case Return r:
                    Line(r.Expression == null ? "ret void" : "ret " + Typed(r.Expression));
                    return true;
                case Evaluate e: EmitValue(e.Expression); break;
                case Store store: Line($"store {Typed(store.Source)}, ptr %s{store.Slot.Id}"); break;
                case StoreByte write:
                    var address = Address(write.Address);
                    var value = Temp($"trunc {Typed(write.Source)} to i8");
                    Line($"store i8 {value}, ptr {address}");
                    break;
                case Branch b:
                    string yes = Label(), no = Label(), end = Label();
                    Test(EmitValue(b.Test), yes, no);
                    Mark(yes);
                    bool left = Block(b.Yes);
                    if (!left) Jump(end);
                    Mark(no);
                    bool right = Block(b.No);
                    if (!right) Jump(end);
                    if (left && right) return true;
                    Mark(end);
                    break;
                case Loop loop:
                    string check = Label(), body = Label(), done = Label();
                    Jump(check);
                    Mark(check);
                    Test(EmitValue(loop.Test), body, done);
                    Mark(body);
                    if (!Block(loop.Body)) Jump(check);
                    Mark(done);
                    break;
                default: throw new InvalidOperationException();
            }
        }
        return false;
    }

    string Typed(Value v) => TypeOf(v.Type) + " " + EmitValue(v);
    string Address(ByteAt a) => Temp($"getelementptr i8, {Typed(a.Buffer)}, {Typed(a.Index)}");
    string Literal(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text + "\0");
        var data = string.Concat(bytes.Select(b => $"\\{b:X2}"));
        string name = "@str." + serial++;
        module.AppendLine($"{name} = private constant [{bytes.Length} x i8] c\"{data}\"");
        return name;
    }

    string EmitValue(Value v)
    {
        string type = TypeOf(v.Type);
        switch (v)
        {
            case Constant c: return c.Type == Kind.String ? Literal(c.Data) : c.Data;
            case Load l: return Temp($"load {type}, ptr %s{l.Slot.Id}");
            case Invoke i:
                string args = string.Join(", ", i.Arguments.Select(Typed));
                string call = $"call {type} @{Name(i.Target)}({args})";
                if (v.Type != Kind.Void) return Temp(call);
                Line(call);
                return "";
            case ByteAt b:
                var octet = Temp($"load i8, ptr {Address(b)}");
                return Temp($"zext i8 {octet} to i32");
            case ConvertValue cast:
                var from = cast.Source.Type;
                if (cast.Type == Kind.String) return Concat(EmitValue(cast.Source), Literal(""));
                string op = (from, cast.Type) switch
                {
                    (Kind.Float, Kind.Double) => "fpext",
                    (Kind.Double, Kind.Float) => "fptrunc",
                    (Kind.Float or Kind.Double, Kind.Char) => "fptoui",
                    (Kind.Float or Kind.Double, _) => "fptosi",
                    (Kind.Char, Kind.Float or Kind.Double) => "uitofp",
                    (_, Kind.Float or Kind.Double) => "sitofp",
                    (Kind.Char, _) => "zext",
                    _ => from > cast.Type ? "trunc" : "sext"
                };
                return Temp($"{op} {Typed(cast.Source)} to {type}");
            case Operation o: return Binary(o);
            default: throw new InvalidOperationException();
        }
    }

    string Binary(Operation o)
    {
        var a = EmitValue(o.Left);
        var b = EmitValue(o.Right);
        if (o.Type == Kind.String) return Concat(a, b);
        var kind = o.Left.Type;
        if (kind == Kind.String)
        {
            Runtime("strcmp", "i32", "ptr, ptr");
            a = Temp($"call i32 @strcmp(ptr {a}, ptr {b})");
            b = "0";
            kind = Kind.Int;
        }
        bool fp = kind is Kind.Float or Kind.Double;
        string op = o.Op switch
        {
            "+" => fp ? "fadd" : "add",
            "-" => fp ? "fsub" : "sub",
            "*" => fp ? "fmul" : "mul",
            "/" => fp ? "fdiv" : "sdiv",
            "%" => "srem",
            "==" => fp ? "fcmp oeq" : "icmp eq",
            "!=" => fp ? "fcmp une" : "icmp ne",
            "<" => fp ? "fcmp olt" : "icmp slt",
            "<=" => fp ? "fcmp ole" : "icmp sle",
            ">" => fp ? "fcmp ogt" : "icmp sgt",
            ">=" => fp ? "fcmp oge" : "icmp sge",
            _ => throw new InvalidOperationException()
        };
        return Temp($"{op} {TypeOf(kind)} {a}, {b}");
    }

    // Prefix each owned string with a link to the preceding allocation.
    // NUL-terminated inputs live in the x64 address space, so both lengths fit in i64 together.
    string Concat(string a, string b)
    {
        usesHeap = true;
        Runtime("strlen", "i64", "ptr");
        Runtime("malloc", "ptr", "i64");
        Runtime("memcpy", "ptr", "ptr, ptr, i64");
        Runtime("abort", "void", "");
        var first = Temp($"call i64 @strlen(ptr {a})");
        var second = Temp($"call i64 @strlen(ptr {b})");
        var tail = Temp($"add i64 {second}, 1");
        var total = Temp($"add i64 {first}, {tail}");
        var size = Temp($"add i64 {total}, 8");
        var node = Temp($"call ptr @malloc(i64 {size})");
        string fail = Label(), ok = Label();
        Test(Temp($"icmp eq ptr {node}, null"), fail, ok);
        Mark(fail);
        Line("call void @abort()");
        Line("unreachable");
        Mark(ok);
        var older = Temp("load ptr, ptr @code.heap");
        Line($"store ptr {older}, ptr {node}");
        Line($"store ptr {node}, ptr @code.heap");
        var buffer = Temp($"getelementptr i8, ptr {node}, i64 8");
        var suffix = Temp($"getelementptr i8, ptr {buffer}, i64 {first}");
        Line($"call ptr @memcpy(ptr {buffer}, ptr {a}, i64 {first})");
        Line($"call ptr @memcpy(ptr {suffix}, ptr {b}, i64 {tail})");
        return buffer;
    }
}
