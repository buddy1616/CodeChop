using System.Text;

namespace CODE.Compiler;

sealed partial class LLVM
{
    internal bool Debug { get; init; }
    internal bool Optimized { get; init; }
    readonly List<string> metadata = [];
    readonly Dictionary<string,string> debugIds = [];
    readonly Dictionary<CodeType,string> debugTypes = [];
    readonly Dictionary<ClassDef,string> composites = [];
    string? debugScope;
    string? unit;
    string Node(string text)
    {
        if (debugIds.TryGetValue(text, out var found)) return found;
        metadata.Add(text);
        return debugIds[text] = "!" + (metadata.Count - 1);
    }
    static string Quote(string text) => "\"" + string.Concat(Encoding.UTF8.GetBytes(text)
        .Select(b => b is >= 32 and <= 126 and not 34 and not 92 ? ((char)b).ToString() : $"\\{b:X2}")) + "\"";
    string DebugFunction(Function f)
    {
        var file = Node($"!DIFile(filename: {Quote(Path.GetFileName(f.At.File))}, directory: {Quote(Path.GetDirectoryName(f.At.File) ?? "")})");
        var opt = Optimized ? "true" : "false";
        unit ??= Node($"distinct !DICompileUnit(language: DW_LANG_C, file: {file}, producer: \"CODE\", isOptimized: {opt}, runtimeVersion: 0, emissionKind: FullDebug)");
        var signature = Node("!{" + string.Join(", ", f.Parameters.Select(p => DebugType(p.Type)).Prepend(DebugType(f.Result))) + "}");
        var sub = Node($"!DISubroutineType(types: {signature})");
        debugScope = Node($"distinct !DISubprogram(name: {Quote(f.Name)}, linkageName: {Quote(Name(f))}, scope: {file}, file: {file}, line: {Math.Max(1,f.At.Line)}, type: {sub}, scopeLine: {Math.Max(1,f.At.Line)}, spFlags: DISPFlagDefinition, unit: {unit})");
        return " !dbg " + debugScope;
    }
    string DebugLocation() => Node($"!DILocation(line: {Math.Max(1,site.Line)}, column: {Math.Clamp(site.Column,1,65535)}, scope: {debugScope})");

    void DebugSlots(Function f, int parameters)
    {
        foreach (var slot in f.Slots)
        {
            if (slot.DebugName == null || slot.Box != null || slot.IsRef) continue;
            string arg = slot.Id < parameters ? $", arg: {slot.Id+1}" : "";
            var local = Node($"!DILocalVariable(name: {Quote(slot.DebugName)}{arg}, scope: {debugScope}, type: {DebugType(slot.Type)})");
            Line($"call void @llvm.dbg.declare(metadata ptr %s{slot.Id}, metadata {local}, metadata !DIExpression())");
        }
    }

    static int Round(int n, int a) => (n+a-1)/a*a;
    int LayoutSize(ClassDef cls, Action<Field,int>? field = null, Action<Super,int>? parent = null)
    {
        int size = 0, alignment = 1;
        foreach (var f in cls.Fields)
        {
            int align = f.Type.Record == null ? f.Type.Align() : 1; // LLVM native records are packed.
            alignment = Math.Max(align,alignment);
            size = Round(size,align);
            field?.Invoke(f,16+size);
            size += f.Type.Size();
        }
        size = 16 + Round(Math.Max(1,size),alignment);
        foreach (var edge in cls.Bases)
        {
            size = Round(size,8);
            parent?.Invoke(edge,size);
            size += LayoutSize(edge.Class);
        }
        return Round(size,8);
    }
    string DebugType(CodeType t)
    {
        if (t == Kind.Void) return "null";
        if (debugTypes.TryGetValue(t,out var found)) return found;
        string name = Quote(program.Display(t));
        if (t.Class == null && t.Record == null)
        {
            if (t.Tag is Kind.Array or Kind.Object or Kind.NativeFn or Kind.Ptr or Kind.Pointer or Kind.Ref or Kind.String)
                return Node("!DIDerivedType(tag: DW_TAG_pointer_type, baseType: null, size: 64)");
            var encoding = t == Kind.Bool ? "boolean" : t.Tag is Kind.Float or Kind.Double ? "float" : t.Tag.Unsigned() ? "unsigned" : "signed";
            return Node($"!DIBasicType(name: {name}, size: {8*t.Size()}, encoding: DW_ATE_{encoding})");
        }
        // Reserve the composite before following recursive fields.
        int id = metadata.Count;
        metadata.Add("");
        string scope = "!" + id;
        if (t.Class != null) composites[t.Class] = scope;
        debugTypes[t] = t.Class == null ? scope : Node($"!DIDerivedType(tag: DW_TAG_pointer_type, baseType: {scope}, size: 64)");
        List<string> members = [];
        void Field(string key, CodeType type, int offset, int bits) =>
            members.Add(Node($"!DIDerivedType(tag: DW_TAG_member, name: {Quote(key)}, scope: {scope}, baseType: {DebugType(type)}, size: {bits}, offset: {offset})"));
        int size = t.Size();
        if (t.Record is { } record)
            foreach (var (key,f) in record.Fields)
                Field(key,f.Type,8*f.Offset+f.Shift,f.Width == 0 ? 8*f.Type.Size() : f.Width);
        if (t.Class is { } cls)
            size = LayoutSize(cls,(f,n) => Field(f.Name,f.Type,8*n,8*f.Type.Size()),(edge,n) =>
            {
                DebugType(edge.Class.Type);
                var baseType = composites[edge.Class];
                members.Add(Node($"!DIDerivedType(tag: DW_TAG_inheritance, scope: {scope}, baseType: {baseType}, offset: {8*n})"));
            });
        var elements = Node("!{" + string.Join(", ",members) + "}");
        var tag = t.Record?.Union == true ? "union" : "structure";
        metadata[id] = $"distinct !DICompositeType(tag: DW_TAG_{tag}_type, name: {name}, size: {8*size}, elements: {elements})";
        return debugTypes[t];
    }
    void FinishDebug()
    {
        if (unit == null) return;
        if (allocated.Count > 0)
        {
            module.AppendLine("@code_debug_allocations = internal global i64 0");
            module.AppendLine("@code_debug_destructions = internal global i64 0");
        }
        module.AppendLine("declare void @llvm.dbg.declare(metadata, metadata, metadata)");
        var format = target.Microsoft ? Node("!{i32 2, !\"CodeView\", i32 1}") : Node("!{i32 2, !\"Dwarf Version\", i32 4}");
        var version = Node("!{i32 2, !\"Debug Info Version\", i32 3}");
        module.AppendLine($"!llvm.dbg.cu = !{{{unit}}}");
        module.AppendLine($"!llvm.module.flags = !{{{version}, {format}}}");
        for (int i=0; i<metadata.Count; i++) module.AppendLine($"!{i} = {metadata[i]}");
    }
}
