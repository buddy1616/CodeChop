namespace CODE.Compiler;

sealed partial class LLVM
{
    readonly HashSet<ClassDef> allocated = [];
    readonly HashSet<Function> usedSlots = [];
    bool needsOwner;

    // All inline views start with two pointers: allocation root and dispatch table.
    // Their own payload comes next, followed by each direct base view.
    static string ViewType(ClassDef cls) => "%view." + cls.Name;

    static string Indices(View path)
    {
        var indices = new Stack<int>();
        for (var v = path; v.Edge != null; v = v.Parent!) indices.Push(3 + v.Edge.Index);
        return string.Concat(indices.Select(i => ", i32 " + i));
    }

    string AdjustAddress(string source, ClassDef cls, View path)
    {
        if (path.Parent == null) return source;
        layouts.Add(cls);
        var address = Temp($"getelementptr {ViewType(cls)}, ptr {source}, i32 0{Indices(path)}");
        var absent = Temp($"icmp eq ptr {source}, null");
        return Temp($"select i1 {absent}, ptr null, ptr {address}");
    }

    string Owner(string value)
    {
        needsOwner = true;
        return Temp($"call ptr @code.owner(ptr {value})");
    }

    string Table(string view)
    {
        var cell = Temp($"getelementptr ptr, ptr {view}, i64 1");
        return Temp($"load ptr, ptr {cell}");
    }

    (string Target, string Receiver) Dispatch(string view, string slotIndex)
    {
        var slot = Temp($"getelementptr {{ptr,i64}}, ptr {Table(view)}, i64 {slotIndex}");
        var targetFn = Temp($"load ptr, ptr {slot}");
        var delta = Temp($"getelementptr {{ptr,i64}}, ptr {slot}, i32 0, i32 1");
        var offset = Temp($"load i64, ptr {delta}");
        var root = Temp($"load ptr, ptr {view}");
        return (targetFn, Temp($"getelementptr i8, ptr {root}, i64 {offset}"));
    }

    string Allocate(ClassDef cls)
    {
        allocated.Add(cls);
        var size = $"ptrtoint (ptr getelementptr ({ViewType(cls)}, ptr null, i32 1) to i64)";
        var weak = AllocateBytes(Temp($"add i64 {size}, 16"));
        Line($"store i64 1, ptr {weak}");
        var strong = Temp($"getelementptr i8, ptr {weak}, i64 8");
        Line($"store i64 1, ptr {strong}");
        var obj = Temp($"getelementptr i8, ptr {weak}, i64 16");
        if (Debug) Temp("atomicrmw add ptr @code_debug_allocations, i64 1 monotonic");
        foreach (var path in cls.Root.Tree())
        {
            layouts.Add(path.Class);
            var view = AdjustAddress(obj, cls, path);
            Line($"store ptr {obj}, ptr {view}");
            var cell = Temp($"getelementptr ptr, ptr {view}, i64 1");
            Line($"store ptr getelementptr (i8, ptr @table.{path.Id}, i64 8), ptr {cell}");
            foreach (var field in path.Class.Fields)
            {
                string value = field.Type == Kind.String ? Literal("") : "zeroinitializer";
                Line($"store {TypeOf(field.Type)} {value}, ptr {FieldAddress(field, view)}");
            }
        }
        return obj;
    }

    ulong TypeId(ClassDef cls)
    {
        // Unlisted producer types can share a spelling with unrelated types
        // in a consumer. Only public ABI identities cross that boundary.
        var name = cls.Name;
        if (CrossModule && !program.Shared.Contains(cls) && !program.IsLibrary(cls.Initialize)
            && cls.Callable == null)
            name = (program.Modules!.Output?.Name ?? "<application>") + "/" + name;
        return Convert.ToUInt64(Modules.Hash(name)[..16],16);
    }
    string SameClass(string table, ClassDef cls)
    {
        var address = Temp($"getelementptr i64, ptr {table}, i64 1");
        if (CrossModule)
        {
            var lookup = Temp($"load ptr, ptr {address}");
            var match = Temp($"call ptr {lookup}(ptr {table}, i64 {TypeId(cls)}, i32 2)");
            return Temp($"icmp ne ptr {match}, null");
        }
        var id = Temp($"load i64, ptr {address}");
        return Temp($"icmp eq i64 {id}, {TypeId(cls)}");
    }

    void EmitViews()
    {
        var all = layouts.SelectMany(c => c.Root.Tree()).Select(p => p.Class).Distinct();
        foreach (var cls in all)
        {
            var fields = cls.Fields.Count == 0 ? "i8" : string.Join(", ", cls.Fields.Select(f => TypeOf(f.Type)));
            module.AppendLine($"{Layout(cls)} = type {{ {fields} }}");
            var bases = string.Concat(cls.Bases.Select(b => ", " + ViewType(b.Class)));
            module.AppendLine($"{ViewType(cls)} = type {{ ptr, ptr, {Layout(cls)}{bases} }}");
        }

        if (needsOwner || allocated.Count != 0)
            code.AppendLine("""
                define internal ptr @code.owner(ptr %view) {
                  %nil = icmp eq ptr %view, null
                  br i1 %nil, label %empty, label %read
                read:
                  %root = load ptr, ptr %view
                  ret ptr %root
                empty:
                  ret ptr null
                }
                """);
        foreach (var cls in allocated)
        {
            if (CrossModule) EmitLookup(cls);
            var identity = CrossModule ? $"ptrtoint (ptr @lookup.{cls.Name} to i64)" : TypeId(cls).ToString();
            foreach (var path in cls.Root.Tree())
            {
                var slots = new List<string> { $"{{ptr,i64}} {{ptr @destroy.{cls.Name}, i64 {identity}}}" };
                foreach (var method in path.Class.Methods)
                {
                    if (!usedSlots.Contains(method))
                    {
                        slots.Add("{ptr,i64} zeroinitializer");
                        continue;
                    }
                    var impl = path.Dispatch[method];
                    var offset = $"ptrtoint (ptr getelementptr ({ViewType(cls)}, ptr null, i32 0{Indices(impl.Path)}) to i64)";
                    slots.Add($"{{ptr,i64}} {{ptr @{impl.Method.Boundary ?? Name(impl.Method)}, i64 {offset}}}");
                }
                var description = descriptors || CrossModule ? Literal(program.Describe(cls.Type)) : "null";
                var array = $"[{slots.Count} x {{ptr,i64}}]";
                module.AppendLine($"@table.{path.Id} = private constant {{ptr, {array}}} {{ptr {description}, {array} [{string.Join(", ", slots)}]}}");
            }
            code.AppendLine($"define internal void @destroy.{cls.Name}(ptr %root, ptr %queue) {{");
            if (Debug) Temp("atomicrmw add ptr @code_debug_destructions, i64 1 monotonic");
            DestroyFields(cls, cls.Root);
            Line("ret void");
            code.AppendLine("}");
        }
    }

    void DestroyFields(ClassDef root, View view)
    {
        var pointer = AdjustAddress("%root", root, view);
        if (program.IsWeak(view.Class))
        {
            var viewPtr = Temp($"load ptr, ptr {FieldAddress(view.Class.Fields.Single(), pointer)}");
            Line($"call void @weak.drop(ptr {Owner(viewPtr)})");
            destructors.Add(Kind.Object);
        }
        foreach (var field in view.Class.Fields.AsEnumerable().Reverse().Where(f => f.Type.Counted))
        {
            var child = Temp($"load ptr, ptr {FieldAddress(field, pointer)}");
            if (field.Type.Tag == Kind.Object)
            {
                destructors.Add(Kind.Object);
                Line($"call void @object.enqueue(ptr {Owner(child)}, ptr %queue)");
            }
            else Release(field.Type, child);
        }
        foreach (var child in view.Children.Reverse())
            DestroyFields(root, child);
    }
}
