namespace CODE.Compiler;

// A non-null pending pointer owns one Exception view. A throwing call returns
// a zero placeholder and its caller takes the exceptional edge immediately.
sealed partial class LLVM
{
    sealed record Region(Region? Outer, string Landing, int Depth, int Temps, int Loops, List<Step> Final);
    Region? region;
    Function current = null!;
    ClassDef? exception;
    readonly List<(CodeType Type, string Value)> held = [];
    readonly Dictionary<string, ClassDef> faults = [];
    void Hold(CodeType type, string value)
    {
        if (exception != null && type.Counted) held.Add((type, value));
    }
    void Forget(int depth) => held.RemoveRange(depth, held.Count - depth);
    void Discard(int depth)
    {
        for (int i = held.Count - 1; i >= depth; i--) Release(held[i].Type, held[i].Value);
    }
    string EvaluateHeld(Value v)
    {
        var result = EmitValue(v);
        Hold(v.Type, result);
        return result;
    }

    void SetupExceptions(IEnumerable<Function> reachable)
    {
        if (!reachable.Any(f => f.HandlesExceptions)) return;
        exception = program.ExceptionClass("Exception")!;
        module.AppendLine("@code.pending = internal global ptr null");
        foreach (var (error, type) in new Dictionary<string, string>
        {
            ["InvalidCast"] = "InvalidCast",
            ["InvalidNativeOperation"] = "InvalidNativeOperation",
            ["DivisionByZero"] = "DivideByZero",
            ["IntegerOverflow"] = "InvalidOperation",
            ["InvalidArrayLength"] = "InvalidArgument",
            ["NullReference"] = "NullReference",
            ["IndexOutOfBounds"] = "IndexOutOfBounds",
            ["EmptyQueue"] = "InvalidOperation",
            ["EmptyStack"] = "InvalidOperation",
            ["KeyNotFound"] = "KeyNotFound",
            ["DuplicateKey"] = "InvalidArgument"
        })
        {
            if (program.ExceptionClass(type + "Exception") is not { } cls) continue;
            faults.Add(error, cls);
            allocated.Add(cls);
            layouts.Add(cls);
        }
    }

    string ExceptionField(string pointer, string field) => FieldAddress(exception!.Fields.Single(f => f.Name == field), pointer);

    void RaiseException(string pointer, Location at, bool rethrow = false)
    {
        if (!rethrow)
        {
            var location = ExceptionField(pointer, "location");
            Release(Kind.String, Temp($"load ptr, ptr {location}"));
            Line($"store ptr {Literal("  Location: " + Position(at) + "\n")}, ptr {location}");
        }
        Line($"store ptr {pointer}, ptr @code.pending");
        Propagate();
    }
    void Propagate()
    {
        Discard(region?.Temps ?? 0);
        Cleanup(region?.Depth ?? 0);
        if (region != null) Jump(region.Landing);
        else Line(current.Result == Kind.Void ? "ret void" : $"ret {TypeOf(current.Result)} zeroinitializer");
    }
    void CheckPending()
    {
        if (exception == null) return;
        var bad = Label();
        var ok = Label();
        var pending = Temp("load ptr, ptr @code.pending");
        Test(Temp($"icmp ne ptr {pending}, null"), bad, ok);
        Mark(bad);
        Propagate();
        Mark(ok);
    }

    // Inline finally on structured exits. While emitting it, only outer
    // handlers are active, so a new exception replaces the old transfer.
    bool FinalizeExit(bool transfer)
    {
        var saved = region;
        try
        {
            while (region is { } frame && (!transfer || frame.Loops >= loops.Count))
            {
                region = frame.Outer;
                if (Block(frame.Final)) return true;
            }
            return false;
        }
        finally { region = saved; }
    }

    bool Try(TryBlock step)
    {
        var incoming = Label();
        var escape = Label();
        var done = Label();
        var outer = region;
        var frame = new Region(outer, incoming, live.Count, held.Count, loops.Count, step.Final);
        region = frame;
        bool exits = Block(step.Body);
        region = outer;
        if (!exits) Jump(done);
        Mark(incoming);
        var pointer = Temp("load ptr, ptr @code.pending");
        var root = Owner(pointer);
        var table = Table(root);
        foreach (var clause in step.Catches)
        {
            var hit = Label();
            var next = Label();
            string candidate = "null";
            foreach (var cls in allocated)
            {
                var path = cls.Root.Tree().FirstOrDefault(p => p.Class == clause.Class);
                if (path == null) continue;
                var same = Temp($"icmp eq ptr {table}, @table.{cls.Name}");
                var address = AdjustAddress(root, cls, path);
                candidate = Temp($"select i1 {same}, ptr {address}, ptr {candidate}");
            }
            Test(Temp($"icmp ne ptr {candidate}, null"), hit, next);
            Mark(hit);
            Line("store ptr null, ptr @code.pending");
            region = frame with { Landing = escape };
            InitSlot(step.Suspended, pointer);
            Retain(clause.Variable.Type, candidate);
            InitSlot(clause.Variable, candidate);
            var terminal = Block(clause.Body);
            if (!terminal) { Cleanup(frame.Depth); Jump(done); }
            live.RemoveRange(frame.Depth, live.Count - frame.Depth);
            region = outer;
            exits &= terminal;
            Mark(next);
        }
        Jump(escape);
        Mark(escape);
        // Suspend the exception so calls inside finally can complete normally.
        var saved = Temp("load ptr, ptr @code.pending");
        Line("store ptr null, ptr @code.pending");
        InitSlot(step.Suspended, saved);
        var replaced = Block(step.Final);
        live.RemoveAt(live.Count - 1);
        if (!replaced)
        {
            Line($"store ptr {saved}, ptr @code.pending");
            Propagate();
        }
        if (exits) return true;
        Mark(done);
        return Block(step.Final);
    }

    void Unhandled()
    {
        if (exception == null) return;
        needsDiagnostics = true;
        var failed = Label();
        var ok = Label();
        var value = Temp("load ptr, ptr @code.pending");
        Test(Temp($"icmp ne ptr {value}, null"), failed, ok);
        Mark(failed);
        var table = Table(Owner(value));
        var name = Literal("Unhandled Exception: ");
        foreach (var cls in allocated.Where(c => c.Root.Tree().Any(v => v.Class == exception)))
        {
            var same = Temp($"icmp eq ptr {table}, @table.{cls.Name}");
            name = Temp($"select i1 {same}, ptr {Literal("Unhandled " + cls.Name.Split('.').Last() + ": ")}, ptr {name}");
        }
        Line("call i32 @fflush(ptr null)");
        Line($"call void @code.stderr(ptr {name})");
        var message = Temp($"load ptr, ptr {ExceptionField(value, "message")}");
        Line($"call void @code.stderr(ptr {message})");
        var location = Temp($"load ptr, ptr {ExceptionField(value, "location")}");
        Line($"call void @code.stderr(ptr {Literal("\n")})");
        Line($"call void @code.stderr(ptr {location})");
        Release(exception.Type, value);
        Line("call void @exit(i32 1)");
        Line("unreachable");
        Mark(ok);
    }
}
