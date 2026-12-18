namespace CODE.Compiler;

// An expression produces one owned reference. A store or return transfers it.
// Calls borrow their arguments. Each callee owns its mutable parameter slots.
sealed partial class LLVM
{
    readonly HashSet<ClassDef> layouts = [];
    readonly HashSet<CodeType> destructors = [];
    bool retainUsed;

    static string Layout(ClassDef cls) => "%class." + cls.Name;
    static string Drop(CodeType type) => "@drop." + (type.Class?.Name ?? "string");

    string FieldAddress(Field field, string receiver)
    {
        layouts.Add(field.Owner);
        return Temp($"getelementptr {Layout(field.Owner)}, ptr {receiver}, i32 0, i32 {field.Index}");
    }

    void Guard(string pointer)
    {
        Runtime("abort", "void", "");
        string fail = Label(), ok = Label();
        Test(Temp($"icmp eq ptr {pointer}, null"), fail, ok);
        Mark(fail);
        Line("call void @abort()");
        Line("unreachable");
        Mark(ok);
    }

    string AllocateBytes(string size)
    {
        Runtime("malloc", "ptr", "i64");
        var total = Temp($"add i64 {size}, 8");
        var header = Temp($"call ptr @malloc(i64 {total})");
        Guard(header);
        Line($"store i64 1, ptr {header}");
        return Temp($"getelementptr i8, ptr {header}, i64 8");
    }

    string Allocate(ClassDef cls)
    {
        layouts.Add(cls);
        // LLVM's target data layout supplies field padding, offsets and aggregate stride.
        var size = $"ptrtoint (ptr getelementptr ({Layout(cls)}, ptr null, i32 1) to i64)";
        var obj = AllocateBytes(size);
        foreach (var field in cls.Fields)
            Line($"store {TypeOf(field.Type)} zeroinitializer, ptr {FieldAddress(field, obj)}");
        return obj;
    }

    void Retain(CodeType type, string value)
    {
        if (!type.Counted) return;
        retainUsed = true;
        Line($"call void @code.retain(ptr {value})");
    }

    void Release(CodeType type, string value)
    {
        if (!type.Counted) return;
        destructors.Add(type);
        Line($"call void {Drop(type)}(ptr {value})");
    }

    void EmitLifetimeHelpers()
    {
        if (retainUsed)
        {
            code.AppendLine("""
                define internal void @code.retain(ptr %p) {
                  %nil = icmp eq ptr %p, null
                  br i1 %nil, label %done, label %read
                read:
                  %header = getelementptr i8, ptr %p, i64 -8
                  %count = load i64, ptr %header
                  %static = icmp eq i64 %count, -1
                  br i1 %static, label %done, label %inc
                inc:
                  %next = add i64 %count, 1
                  store i64 %next, ptr %header
                  br label %done
                done:
                  ret void
                }
                """);
        }
        // A destructor can discover more destructors, including self-recursive types.
        var pending = new Queue<CodeType>(destructors);
        while (pending.TryDequeue(out var type))
        {
            Runtime("free", "void", "ptr");
            code.AppendLine($"define internal void {Drop(type)}(ptr %p) {{");
            code.AppendLine("""
                  %nil = icmp eq ptr %p, null
                  br i1 %nil, label %done, label %read
                read:
                  %header = getelementptr i8, ptr %p, i64 -8
                  %count = load i64, ptr %header
                  %static = icmp eq i64 %count, -1
                  br i1 %static, label %done, label %dec
                dec:
                  %next = sub i64 %count, 1
                  store i64 %next, ptr %header
                  %last = icmp eq i64 %next, 0
                  br i1 %last, label %destroy, label %done
                destroy:
                """);
            if (type.Class is { } cls)
            {
                foreach (var field in cls.Fields.Where(f => f.Type.Counted))
                {
                    if (destructors.Add(field.Type)) pending.Enqueue(field.Type);
                    var child = Temp($"load ptr, ptr {FieldAddress(field, "%p")}");
                    Line($"call void {Drop(field.Type)}(ptr {child})");
                }
            }
            Line("call void @free(ptr %header)");
            Line("br label %done");
            Mark("done");
            Line("ret void");
            code.AppendLine("}");
        }
        foreach (var cls in layouts)
        {
            var fields = cls.Fields.Count == 0 ? "i8" : string.Join(", ", cls.Fields.Select(f => TypeOf(f.Type)));
            module.AppendLine($"{Layout(cls)} = type {{ {fields} }}");
        }
    }
}
