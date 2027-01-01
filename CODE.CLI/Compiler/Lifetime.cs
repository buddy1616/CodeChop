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

    void Guard(string pointer) =>
        Check(Temp($"icmp ne ptr {pointer}, null"), "NullReference", "Cannot access a null reference.");

    string AllocateBytes(string size)
    {
        Runtime("malloc", "ptr", "i64");
        var total = Temp($"add i64 {size}, 8");
        var header = Temp($"call ptr @malloc(i64 {total})");
        Check(Temp($"icmp ne ptr {header}, null"), "AllocationFailure", "Native memory allocation failed.", ("Bytes", total));
        Line($"store i64 1, ptr {header}");
        return Temp($"getelementptr i8, ptr {header}, i64 8");
    }

    // Literal storage has an immortal header. The value is a direct LLVM
    // constant, so neither the runtime null test nor the atomic load is needed.
    static bool Immortal(CodeType type, string value) => value == "null" ||
        type == Kind.String && value.StartsWith("getelementptr (i8, ptr @str.", StringComparison.Ordinal);

    void Retain(CodeType type, string value)
    {
        if (!type.Counted || Immortal(type,value) || !target.Hosted && type == Kind.String) return;
        if (type.Tag == Kind.Object) value = Owner(value);
        retainUsed = true;
        Line($"call void @code.retain(ptr {value})");
    }

    void Release(CodeType type, string value)
    {
        if (!type.Counted || Immortal(type,value) || !target.Hosted && type == Kind.String) return;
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
                  %count = load atomic i64, ptr %header monotonic, align 8
                  %static = icmp eq i64 %count, -1
                  br i1 %static, label %done, label %inc
                inc:
                  %old = atomicrmw add ptr %header, i64 1 monotonic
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
            if (type == Kind.Object)
            {
                EmitObjectLifetime();
                continue;
            }
            code.AppendLine($"define internal void {Drop(type)}(ptr %p) {{");
            code.AppendLine("""
                  %nil = icmp eq ptr %p, null
                  br i1 %nil, label %done, label %read
                read:
                  %header = getelementptr i8, ptr %p, i64 -8
                  %count = load atomic i64, ptr %header monotonic, align 8
                  %static = icmp eq i64 %count, -1
                  br i1 %static, label %done, label %dec
                dec:
                  %old = atomicrmw sub ptr %header, i64 1 acq_rel
                  %last = icmp eq i64 %old, 1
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
            Line("call void @free(ptr %header)");
            Line("br label %done");
            Mark("done");
            Line("ret void");
            code.AppendLine("}");
        }
    }
}
