namespace CODE.Compiler;

sealed partial class LLVM
{
    Location site = null!;
    Compilation program = null!;
    bool inLibrary, needsDiagnostics, tracksCaller;
    string Position(Location at) => $"{Path.GetFileName(at.File)}:{at.Line}:{at.Column}";

    void Check(string valid, string error, string message, params (string Label, string Number)[] details)
    {
        var fail = Label();
        var ok = Label();
        Test(valid, ok, fail);
        Mark(fail);
        Report(site, error, message, details);
        Mark(ok);
    }

    // One terminal edge for both language checks and source-level failures.
    void Report(Location at, string error, string message, params (string Label, string Number)[] details)
    {
        if (!target.Hosted)
        {
            Line("call void @llvm.trap()");
            Line("unreachable");
            return;
        }
        if (faults.TryGetValue(error, out var cls))
        {
            var obj = Allocate(cls);
            var view = AdjustAddress(obj, cls, cls.Root.Tree().Single(p => p.Class == exception));
            Line($"store ptr {Literal(message)}, ptr {ExceptionField(view, "message")}");
            RaiseException(view, at);
            return;
        }
        needsDiagnostics = true;
        var heading = Literal($"Runtime error: {error}\n  {message}\n");
        var location = Literal($"  Location: {Position(at)}\n");
        string Detail(int i) => i >= details.Length ? "ptr null, i64 0" :
            $"ptr {Literal("  " + details[i].Label + ": ")}, i64 {details[i].Number}";
        Line($"call void @code.error(ptr {heading}, ptr {location}, {Detail(0)}, {Detail(1)})");
        Line("unreachable");
    }

    string Signed(string value, Kind kind = Kind.Int) => ((CodeType)kind).Size() == 8 ? value : Temp($"sext i32 {value} to i64");

    void CheckDivision(Kind kind, string left, string right)
    {
        var type = TypeOf(kind);
        var dividend = Signed(left, kind);
        Check(Temp($"icmp ne {type} {right}, 0"), "DivisionByZero", "Integer division or remainder by zero.", ("Dividend", dividend), ("Divisor", "0"));
        if (kind.Unsigned()) return;
        var min = ((CodeType)kind).Size() == 8 ? long.MinValue : int.MinValue;
        var safeLeft = Temp($"icmp ne {type} {left}, {min}");
        var safeRight = Temp($"icmp ne {type} {right}, -1");
        Check(Temp($"or i1 {safeLeft}, {safeRight}"), "IntegerOverflow", "The signed quotient is outside the integer range.");
    }

    // No managed runtime, formatting functions or dynamic buffers. Use the
    // platform's descriptor write ABI and a fixed stack buffer for signed i64.
    void EmitDiagnostics()
    {
        if (!needsDiagnostics) return;
        Runtime("fflush", "i32", "ptr");
        Runtime("strlen", "i64", "ptr");
        Runtime("exit", "void", "i32");
        string write;
        if (target.Windows)
        {
            Runtime("_write", "i32", "i32, ptr, i32");
            write = """
                %len = trunc i64 %left to i32
                %written = call i32 @_write(i32 2, ptr %p, i32 %len)
                %count = sext i32 %written to i64
                """;
        }
        else
        {
            Runtime("write", "i64", "i32, ptr, i64");
            write = "%count = call i64 @write(i32 2, ptr %p, i64 %left)";
        }
        code.AppendLine($$"""
            define internal void @code.stderr(ptr %text) {
            entry:
              %length = call i64 @strlen(ptr %text)
              br label %send
            send:
              %left = phi i64 [%length, %entry], [%rest, %send]
              %p = phi ptr [%text, %entry], [%next, %send]
              {{write}}
              %rest = sub i64 %left, %count
              %next = getelementptr i8, ptr %p, i64 %count
              %progress = icmp sgt i64 %count, 0
              %more = icmp ne i64 %rest, 0
              %retry = and i1 %progress, %more
              br i1 %retry, label %send, label %done
            done:
              ret void
            }
            define internal void @code.detail(ptr %label, i64 %number) {
              %buf = alloca [24 x i8]
              %skip = icmp eq ptr %label, null
              br i1 %skip, label %done, label %begin
            begin:
              call void @code.stderr(ptr %label)
              %end = getelementptr i8, ptr %buf, i64 23
              store i8 0, ptr %end
              %newline = getelementptr i8, ptr %end, i64 -1
              store i8 10, ptr %newline
              %negative = icmp slt i64 %number, 0
              %negated = sub i64 0, %number
              %magnitude = select i1 %negative, i64 %negated, i64 %number
              br label %digits
            digits:
              %n = phi i64 [%magnitude, %begin], [%quotient, %digits]
              %cursor = phi ptr [%newline, %begin], [%digit, %digits]
              %remainder = urem i64 %n, 10
              %byte = trunc i64 %remainder to i8
              %ascii = add i8 %byte, 48
              %digit = getelementptr i8, ptr %cursor, i64 -1
              store i8 %ascii, ptr %digit
              %quotient = udiv i64 %n, 10
              %again = icmp ne i64 %quotient, 0
              br i1 %again, label %digits, label %output
            output:
              %sign = getelementptr i8, ptr %digit, i64 -1
              store i8 45, ptr %sign
              %start = select i1 %negative, ptr %sign, ptr %digit
              call void @code.stderr(ptr %start)
              br label %done
            done:
              ret void
            }
            define internal void @code.error(ptr %heading, ptr %location, ptr %key1, i64 %v1, ptr %key2, i64 %v2) {
              call i32 @fflush(ptr null)
              call void @code.stderr(ptr %heading)
              call void @code.detail(ptr %key1, i64 %v1)
              call void @code.detail(ptr %key2, i64 %v2)
              %site = call ptr @code.caller()
              %caller = load ptr, ptr %site
              %known = icmp ne ptr %caller, null
              br i1 %known, label %application, label %source
            application:
              call void @code.stderr(ptr %caller)
              br label %source
            source:
              call void @code.stderr(ptr %location)
              call void @exit(i32 1)
              unreachable
            }
            """);
    }
}
