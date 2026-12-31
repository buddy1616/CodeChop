namespace CODE.Compiler;

sealed partial class LLVM
{
    // Each module owns one TLS index. Publish it on first entry, including
    // foreign threads. Racing initializers release their unused index.
    void EmitModuleKey()
    {
        Host(target.Windows ? "TlsGetValue" : "pthread_getspecific", "ptr", "i32");
        Host(target.Windows ? "TlsSetValue" : "pthread_setspecific", "i32", "i32, ptr");
        var release = target.Windows ? "TlsFree" : "pthread_key_delete";
        Host(release, "i32", "i32");
        module.AppendLine("@code.key = internal global i32 -1");
        code.AppendLine("""
            define internal i32 @code.key.get() {
              %key = load atomic i32, ptr @code.key acquire, align 4
              %empty = icmp eq i32 %key, -1
              br i1 %empty, label %create, label %ready
            ready:
              ret i32 %key
            create:
            """);
        if (target.Windows)
        {
            Host("TlsAlloc", "i32", "");
            Line("%new = call i32 @TlsAlloc()");
            RequireTls(Temp("icmp ne i32 %new, -1"));
        }
        else
        {
            Host("pthread_key_create", "i32", "ptr, ptr");
            Line("%cell = alloca i32");
            Line("%status = call i32 @pthread_key_create(ptr %cell, ptr null)");
            RequireTls(Temp("icmp eq i32 %status, 0"));
            Line("%new = load i32, ptr %cell");
        }
        code.AppendLine($$"""
              %result = cmpxchg ptr @code.key, i32 -1, i32 %new acq_rel acquire
              %won = extractvalue {i32,i1} %result, 1
              br i1 %won, label %installed, label %discard
            installed:
              ret i32 %new
            discard:
              %unused = call i32 @{{release}}(i32 %new)
              %winner = extractvalue {i32,i1} %result, 0
              ret i32 %winner
            }
            """);
    }
}
