namespace CODE.Compiler;

sealed partial class LLVM
{
    // The allocation owns its view offsets. Unknown descendants can answer
    // queries from an older module without a registry or table address equality.
    // Modes: membership (0), unique view (1), exact concrete type (2).
    void EmitLookup(ClassDef cls)
    {
        code.AppendLine($"define internal ptr @lookup.{cls.Name}(ptr %root, i64 %id, i32 %mode) {{");
        Line("%unique = icmp eq i32 %mode, 1");
        Line("%exact = icmp eq i32 %mode, 2");
        var name = Literal("Unhandled " + cls.Name.Split('.').Last() + ": ");
        Line($"%label = icmp eq i64 %id, 0");
        string result = Temp($"select i1 %label, ptr {name}, ptr null");
        foreach (var group in cls.Root.Tree().GroupBy(v => v.Class))
        {
            var test = Temp($"icmp eq i64 %id, {TypeId(group.Key)}");
            string address = "%root";
            if (group.Key != cls)
            {
                address = Temp($"getelementptr {ViewType(cls)}, ptr %root, i32 0{Indices(group.First())}");
                var reject = group.Count() == 1 ? "%exact" : Temp("or i1 %exact, %unique");
                address = Temp($"select i1 {reject}, ptr null, ptr {address}");
            }
            result = Temp($"select i1 {test}, ptr {address}, ptr {result}");
        }
        Line($"ret ptr {result}");
        code.AppendLine("}");
    }

    string Query(string root, string table, ClassDef? cls, int mode = 0)
    {
        var cell = Temp($"getelementptr ptr, ptr {table}, i64 1");
        var lookup = Temp($"load ptr, ptr {cell}");
        return Temp($"call ptr {lookup}(ptr {root}, i64 {(cls == null ? 0 : TypeId(cls))}, i32 {mode})");
    }

    string Membership(string root, string table, Formula formula) => formula switch
    {
        Formula.Named n => Temp($"icmp ne ptr {Query(root, table, n.Type)}, null"),
        Formula.Not n => Temp($"xor i1 {Membership(root, table, n.Operand)}, true"),
        Formula.Pair p => Temp($"{(p.And ? "and" : "or")} i1 {Membership(root, table, p.Left)}, {Membership(root, table, p.Right)}"),
        _ => throw new InvalidOperationException()
    };
}
