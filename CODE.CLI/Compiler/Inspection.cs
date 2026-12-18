namespace CODE.Compiler;

sealed partial class LLVM
{
    // Root table addresses are unique for each reachable concrete class.
    // Keep the null edge separate so no load uses a null object.
    string InspectType(Inspect test)
    {
        var source = EmitValue(test.Source);
        var root = Owner(source);
        var empty = Label();
        var read = Label();
        var done = Label();
        Test(Temp($"icmp eq ptr {root}, null"), empty, read);
        Mark(empty);
        Jump(done);
        Mark(read);
        var table = Table(root);
        string result = "false";
        foreach (var cls in allocated.Where(test.Test.Matches))
        {
            var same = Temp($"icmp eq ptr {table}, @table.{cls.Name}");
            result = Temp($"or i1 {result}, {same}");
        }
        Jump(done);
        Mark(done);
        var value = Temp($"phi i1 [ false, %{empty} ], [ {result}, %{read} ]");
        Release(test.Source.Type, source);
        return value;
    }

    (string Pointer, string Slot) RouteValue(ProjectView projection, string source, bool field)
    {
        var root = Owner(source);
        var empty = Label();
        var read = Label();
        var done = Label();
        Test(Temp($"icmp eq ptr {root}, null"), empty, read);
        Mark(empty);
        Jump(done);
        Mark(read);
        var table = Table(root);
        string pointer = "null", slot = "0";
        foreach (var (cls, route) in projection.Routes.Where(p => allocated.Contains(p.Key)))
        {
            var same = Temp($"icmp eq ptr {table}, @table.{cls.Name}");
            var view = AdjustAddress(root, cls, route.Path);
            if (field) view = FieldAddress(route.Field!, view);
            pointer = Temp($"select i1 {same}, ptr {view}, ptr {pointer}");
            if (route.Method != null) slot = Temp($"select i1 {same}, i64 {route.Method.Slot}, i64 {slot}");
        }
        Jump(done);
        Mark(done);
        return (Temp($"phi ptr [ null, %{empty} ], [ {pointer}, %{read} ]"),
            Temp($"phi i64 [ 0, %{empty} ], [ {slot}, %{read} ]"));
    }
}
