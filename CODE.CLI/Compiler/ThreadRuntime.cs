namespace CODE.Compiler;

// Hosted adapter. The language and atomic lowering know nothing about OS handles.
// Each outer entry owns a stack frame containing pending exception and caller.
// Nested native calls reuse it, so synchronous exceptions reach their CODE caller.
sealed partial class LLVM
{
    bool workers;
    bool CrossModule => target.Hosted && (program.Modules?.Building == true || program.Modules?.Imports.Count > 0);
    string ContextArgument() => "ptr " + Temp("call ptr @code.state()");
    bool Concurrent => CrossModule || workers || callbackTables.Count != 0;
    string Pending() => Temp($"load ptr, ptr {Temp("call ptr @code.state()")}");
    void SetPending(string value) => Line($"store ptr {value}, ptr {Temp("call ptr @code.state()")}");
    void Host(string name, string result, string args) =>
        Register(target.Windows ? "kernel32.dll" : "libc.so.6", name, $"{result} @{name}({args})");

    void AttachMain()
    {
        if (CrossModule) { AttachCallback(); return; }
        module.AppendLine("@code.key = internal global i32 0");
        var frame = Temp("alloca [2 x ptr], align 8");
        if (target.Windows)
        {
            Host("TlsAlloc", "i32", "");
            Host("TlsGetValue", "ptr", "i32");
            Host("TlsSetValue", "i32", "i32, ptr");
            var key = Temp("call i32 @TlsAlloc()");
            Line($"store i32 {key}, ptr @code.key");
            RequireTls(Temp($"icmp ne i32 {key}, -1"));
        }
        else
        {
            Host("pthread_key_create", "i32", "ptr, ptr");
            Host("pthread_getspecific", "ptr", "i32");
            Host("pthread_setspecific", "i32", "i32, ptr");
            var error = Temp("call i32 @pthread_key_create(ptr @code.key, ptr null)");
            RequireTls(Temp($"icmp eq i32 {error}, 0"));
        }
        AttachCallback(frame);
    }

    void RequireTls(string valid)
    {
        Runtime("abort", "void", "");
        var ok = Label();
        var bad = Label();
        Test(valid, ok, bad);
        Mark(bad);
        Line("call void @abort()");
        Line("unreachable");
        Mark(ok);
    }

    string AttachCallback(string? frame = null)
    {
        frame ??= Temp("alloca [2 x ptr], align 8");
        var fresh = Temp($"icmp eq ptr {Temp("call ptr @code.state()")}, null");
        var init = Label();
        var ready = Label();
        Test(fresh, init, ready);
        Mark(init);
        Line($"store [2 x ptr] zeroinitializer, ptr {frame}");
        Line($"call void @code.bind(ptr {frame})");
        Jump(ready);
        Mark(ready);
        return fresh;
    }

    void DetachCallback(string fresh)
    {
        var detach = Label();
        var done = Label();
        Test(fresh, detach, done);
        Mark(detach);
        // A foreign caller has no CODE catch site. The native ABI returns zero.
        if (exception != null) Release(exception.Type, Pending());
        Line("call void @code.bind(ptr null)");
        Jump(done);
        Mark(done);
    }

    void EmitThreadState()
    {
        if (!Concurrent && exception == null && !tracksCaller && !needsDiagnostics) return;
        if (Concurrent)
        {
            if (CrossModule) EmitModuleKey();
            var get = target.Windows ? "TlsGetValue" : "pthread_getspecific";
            var set = target.Windows ? "TlsSetValue" : "pthread_setspecific";
            code.AppendLine($$"""
                define internal ptr @code.state() {
                  %key = {{(CrossModule ? "call i32 @code.key.get()" : "load i32, ptr @code.key")}}
                  %state = call ptr @{{get}}(i32 %key)
                  ret ptr %state
                }
                define internal void @code.bind(ptr %state) {
                  %key = {{(CrossModule ? "call i32 @code.key.get()" : "load i32, ptr @code.key")}}
                  %status = call i32 @{{set}}(i32 %key, ptr %state)
                """);
            RequireTls(Temp($"icmp {(target.Windows ? "ne" : "eq")} i32 %status, 0"));
            Line("ret void");
            code.AppendLine("}");
        }
        else
        {
            // Programs without worker or callback entry points have only main.
            module.AppendLine("@code.mainstate = internal global [2 x ptr] zeroinitializer");
            code.AppendLine("define internal ptr @code.state() { ret ptr @code.mainstate }");
        }
        code.AppendLine("""
            define internal ptr @code.caller() {
              %frame = call ptr @code.state()
              %site = getelementptr ptr, ptr %frame, i64 1
              ret ptr %site
            }
            """);
    }

    void EmitWorker()
    {
        code.AppendLine("define internal ptr @code.worker(ptr %job) {");
        var fresh = AttachCallback();
        var (method, receiver) = Dispatch("%job", "1");
        var prefix = CrossModule ? ContextArgument() + ", " : "";
        Line($"call void {method}({prefix}ptr {receiver})");
        Release(Kind.Object, "%job");
        DetachCallback(fresh);
        Line("ret ptr null");
        code.AppendLine("}");
        code.AppendLine("define internal ptr @code.start(ptr %job) {");
        // Publish one owned reference before the OS can run the new thread.
        Retain(Kind.Object, "%job");
        string handle, valid;
        if (target.Windows)
        {
            Host("CreateThread", "ptr", "ptr, i64, ptr, ptr, i32, ptr");
            handle = Temp("call ptr @CreateThread(ptr null, i64 0, ptr @code.worker, ptr %job, i32 0, ptr null)");
            valid = Temp($"icmp ne ptr {handle}, null");
        }
        else
        {
            Host("pthread_create", "i32", "ptr, ptr, ptr, ptr");
            var slot = Temp("alloca ptr");
            Line($"store ptr null, ptr {slot}");
            var error = Temp($"call i32 @pthread_create(ptr {slot}, ptr null, ptr @code.worker, ptr %job)");
            valid = Temp($"icmp eq i32 {error}, 0");
            handle = Temp($"load ptr, ptr {slot}");
        }
        Test(valid, "started", "failed");
        Mark("failed");
        Release(Kind.Object, "%job");
        Line("ret ptr null");
        Mark("started");
        Line($"ret ptr {handle}");
        code.AppendLine("}");
    }
}
