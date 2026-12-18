namespace CODE.Compiler;

// An expression produces one owned reference. A store or return transfers it.
// Calls borrow their arguments. Each callee owns its mutable parameter slots.
sealed partial class LLVM
{
    readonly HashSet<ClassDef> layouts = [];
    readonly HashSet<Kind> destructors = [];
    bool retainUsed;

    static string Layout(ClassDef cls) => "%class." + cls.Name;
    static string Drop(Kind kind) => kind == Kind.Array ? "@drop.array" : kind == Kind.String ? "@drop.string" : "@drop.object";

    string FieldAddress(Field field, string receiver)
    {
        layouts.Add(field.Owner);
        return Temp($"getelementptr {ViewType(field.Owner)}, ptr {receiver}, i32 0, i32 2, i32 {field.Index}");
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

    void Retain(CodeType type, string value)
    {
        if (!type.Counted) return;
        if (type.Tag == Kind.Object) value = Owner(value);
        retainUsed = true;
        Line($"call void @code.retain(ptr {value})");
    }

    void Release(CodeType type, string value)
    {
        if (!type.Counted) return;
        if (type.Tag == Kind.Object) value = Owner(value);
        destructors.Add(type.Tag);
        Line($"call void {Drop(type.Tag)}(ptr {value})");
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
        ArrayHelpers();
        EmitViews();
        foreach (var type in destructors)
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
            if (type == Kind.Array)
            {
                var callback = Table("%p");
                Test(Temp($"icmp eq ptr {callback}, null"), "dispose", "elements");
                Mark("elements");
                Line($"call void {callback}(ptr %p)");
                Jump("dispose");
                Mark("dispose");
            }
            if (type == Kind.Object)
            {
                var destroy = Temp($"load ptr, ptr {Table("%p")}");
                Line($"call void {destroy}(ptr %p)");
            }
            Line("call void @free(ptr %header)");
            Line("br label %done");
            Mark("done");
            Line("ret void");
            code.AppendLine("}");
        }
    }
}
