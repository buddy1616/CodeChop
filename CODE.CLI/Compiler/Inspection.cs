namespace CODE.Compiler;

sealed partial class LLVM
{
    // Slot zero carries the same concrete type identity across modules.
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
        string result = CrossModule ? Membership(root, table, test.Test) : "false";
        if (!CrossModule) foreach (var cls in allocated.Where(test.Test.Matches))
        {
            var same = SameClass(table, cls);
            result = Temp($"or i1 {result}, {same}");
        }
        Jump(done);
        Mark(done);
        var value = Temp($"phi i1 [ false, %{empty} ], [ {result}, %{read} ]");
        Release(test.Source.Type, source);
        return value;
    }

    string CheckObject(CheckedCast cast)
    {
        var source = EvaluateHeld(cast.Source);
        var root = Owner(source);
        var empty = Label();
        var read = Label();
        var done = Label();
        var nil = Temp($"icmp eq ptr {root}, null");
        Test(nil, empty, read);
        Mark(empty);
        Jump(done);
        Mark(read);
        var table = Table(root);
        var from = Formula.Of(cast.Source.Type);
        var to = Formula.Of(cast.Type);
        string result = "null";
        if (CrossModule)
        {
            if (cast.Type.Class is { } cls) result = Query(root, table, cls, 1);
            else
            {
                var validType = Membership(root, table, to);
                result = Temp($"select i1 {validType}, ptr {root}, ptr null");
            }
        }
        else foreach (var cls in allocated.Where(c => from.Matches(c) && to.Matches(c)))
        {
            var same = SameClass(table, cls);
            var view = cast.Type.Class == null ? root : AdjustAddress(root, cls, cls.Root.Tree().Single(p => p.Class == cast.Type.Class));
            result = Temp($"select i1 {same}, ptr {view}, ptr {result}");
        }
        Jump(done);
        Mark(done);
        var selected = Temp($"phi ptr [ null, %{empty} ], [ {result}, %{read} ]");
        var valid = Temp($"icmp ne ptr {selected}, null");
        Check(Temp($"or i1 {nil}, {valid}"), "InvalidCast", $"Cannot cast {cast.Source.Type} to {cast.Type}.");
        return selected;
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
        if (CrossModule)
        {
            var clauses = Formula.Of(projection.Source.Type).Alternatives().ToArray();
            for (int i = 0; i < projection.Choices.Length; i++)
            {
                var route = projection.Choices[i];
                var view = Query(root, table, route.Path.Class, 1);
                var same = Temp($"icmp ne ptr {view}, null");
                if (projection.Choices.Length > 1)
                    foreach (var fact in clauses[i].Facts)
                    {
                        var part = Query(root, table, fact.Type);
                        var matches = Temp($"icmp {(fact.Negative ? "eq" : "ne")} ptr {part}, null");
                        same = Temp($"and i1 {same}, {matches}");
                    }
                if (field) view = FieldAddress(route.Field!, view);
                pointer = Temp($"select i1 {same}, ptr {view}, ptr {pointer}");
                if (route.Method != null) slot = Temp($"select i1 {same}, i64 {route.Method.Slot}, i64 {slot}");
            }
        }
        else foreach (var (cls, route) in projection.Routes.Where(p => allocated.Contains(p.Key)))
        {
            var same = SameClass(table, cls);
            var view = AdjustAddress(root, cls, route.Path);
            if (field) view = FieldAddress(route.Field!, view);
            pointer = Temp($"select i1 {same}, ptr {view}, ptr {pointer}");
            if (route.Method != null) slot = Temp($"select i1 {same}, i64 {route.Method.Slot}, i64 {slot}");
        }
        Jump(done);
        Mark(done);
        var selected = Temp($"phi ptr [ null, %{empty} ], [ {pointer}, %{read} ]");
        var selectedSlot = Temp($"phi i64 [ 0, %{empty} ], [ {slot}, %{read} ]");
        if (CrossModule)
        {
            var absent = Temp($"icmp eq ptr {root}, null");
            var valid = Temp($"icmp ne ptr {selected}, null");
            Check(Temp($"or i1 {absent}, {valid}"), "InvalidCast", "Missing or ambiguous superclass view.");
        }
        return (selected, selectedSlot);
    }
}
