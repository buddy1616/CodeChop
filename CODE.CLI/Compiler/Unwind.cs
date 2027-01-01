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
        if (!CrossModule && !reachable.Any(f => f.HandlesExceptions)) return;
        exception = program.ExceptionClass("Exception")!;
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
            // A shared task can rethrow the same failure to several waiters.
            // Publish the original location once, before handing it off.
            var origin = Literal("  Location: " + Position(at) + " in " + current.Name + "\n");
            Temp($"cmpxchg ptr {location}, ptr {Literal("")}, ptr {origin} monotonic monotonic");
        }
        SetPending(pointer);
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
        var pending = Pending();
        Test(Temp($"icmp ne ptr {pending}, null"), bad, ok);
        Mark(bad);
        if (TraceField() is { } trace)
        {
            var frame = Literal($"  at {current.Name} ({Position(site)})\n");
            Line($"call void @code.trace(ptr {FieldAddress(trace,pending)}, ptr {frame})");
        }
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
        var pointer = Pending();
        var root = Owner(pointer);
        var table = Table(root);
        foreach (var clause in step.Catches)
        {
            var hit = Label();
            var next = Label();
            string candidate = CrossModule ? Query(root, table, clause.Class) : "null";
            if (!CrossModule)
                foreach (var cls in allocated)
                {
                    var path = cls.Root.Tree().FirstOrDefault(p => p.Class == clause.Class);
                    if (path == null) continue;
                    var same = SameClass(table, cls);
                    var address = AdjustAddress(root, cls, path);
                    candidate = Temp($"select i1 {same}, ptr {address}, ptr {candidate}");
                }
            Test(Temp($"icmp ne ptr {candidate}, null"), hit, next);
            Mark(hit);
            SetPending("null");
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
        var saved = Pending();
        SetPending("null");
        InitSlot(step.Suspended, saved);
        var replaced = Block(step.Final);
        live.RemoveAt(live.Count - 1);
        if (!replaced)
        {
            SetPending(saved);
            Propagate();
        }
        if (exits) return true;
        Mark(done);
        return Block(step.Final);
    }

    Field? TraceField() => exception?.Fields.FirstOrDefault(f => f.Name == "traceFrames" &&
        f.Type.Record?.Name == "Exceptions.TraceFrames" && f.Type.Size() == 24*8);

    void EmitTrace()
    {
        if (TraceField() == null) return;
        // Exception objects may be shared by multiple worker waiters. Each frame
        // is immutable module storage, published once into a bounded slot.
        code.AppendLine("""
            define internal void @code.trace(ptr %frames, ptr %frame) {
            entry:
              br label %scan
            scan:
              %i = phi i64 [0, %entry], [%next, %scan]
              %slot = getelementptr ptr, ptr %frames, i64 %i
              %attempt = cmpxchg ptr %slot, ptr null, ptr %frame release monotonic
              %stored = extractvalue {ptr,i1} %attempt, 1
              %next = add i64 %i, 1
              %full = icmp eq i64 %next, 24
              %done = or i1 %stored, %full
              br i1 %done, label %end, label %scan
            end:
              ret void
            }
            """);
    }

    void Unhandled()
    {
        if (exception == null) return;
        needsDiagnostics = true;
        var failed = Label();
        var ok = Label();
        var value = Pending();
        Test(Temp($"icmp ne ptr {value}, null"), failed, ok);
        Mark(failed);
        var table = Table(Owner(value));
        var name = CrossModule ? Query("null", table, null) : Literal("Unhandled Exception: ");
        if (!CrossModule) foreach (var cls in allocated.Where(c => c.Root.Tree().Any(v => v.Class == exception)))
        {
            var same = SameClass(table, cls);
            name = Temp($"select i1 {same}, ptr {Literal("Unhandled " + cls.Name.Split('.').Last() + ": ")}, ptr {name}");
        }
        Line("call i32 @fflush(ptr null)");
        Line($"call void @code.stderr(ptr {name})");
        var message = Temp($"load ptr, ptr {ExceptionField(value, "message")}");
        Line($"call void @code.stderr(ptr {message})");
        var location = Temp($"load ptr, ptr {ExceptionField(value, "location")}");
        Line($"call void @code.stderr(ptr {Literal("\n")})");
        Line($"call void @code.stderr(ptr {location})");
        if (TraceField() is { } trace)
        {
            var start = FieldAddress(trace,value);
            var done = Label();
            for (int i=0; i<24; i++)
            {
                var show = Label();
                var slot = Temp($"getelementptr ptr, ptr {start}, i64 {i}");
                var frame = Temp($"load atomic ptr, ptr {slot} acquire, align 8");
                Test(Temp($"icmp eq ptr {frame}, null"),done,show);
                Mark(show);
                Line($"call void @code.stderr(ptr {frame})");
            }
            Jump(done);
            Mark(done);
        }
        Release(exception.Type, value);
        Line("call void @exit(i32 1)");
        Line("unreachable");
        Mark(ok);
    }
}
