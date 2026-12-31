namespace CODE.Compiler;

sealed partial class LLVM
{
    // A C function pointer has no room for an environment. Each thunk has a
    // stable address and a corresponding slot owning one managed callback.
    const int CallbackCapacity = 32;
    readonly Dictionary<NativeSignature, int> callbackTables = [];

    void CheckConvention(NativeSignature signature)
    {
        if (!target.Microsoft && signature.Convention != "cdecl")
            throw new InvalidDataException(signature.Convention + " requires a Windows target");
    }

    string InvokeNative(NativeCall call)
    {
        var signature = call.Target.Type.Signature!;
        CheckConvention(signature);
        // Resolve the address after argument evaluation, which may close the library.
        var arguments = call.Arguments.Select(a => AbiParameter(a.Type) + " " + EmitValue(a)).ToArray();
        var address = EmitValue(call.Target);
        Guard(address);
        var invoke = $"call {AbiResult(call.Type)} {address}({string.Join(", ", arguments)})";
        string result = "";
        if (call.Type == Kind.Void) Line(invoke); else result = Temp(invoke);
        CheckPending();
        return result;
    }

    string ChangeCallback(Value operand, NativeSignature signature, bool register)
    {
        CheckConvention(signature);
        if (!callbackTables.TryGetValue(signature, out var id)) callbackTables.Add(signature, id = callbackTables.Count);
        var value = EvaluateHeld(operand);
        Guard(value);
        var action = register ? "register" : "release";
        var result = Temp($"call ptr @cb.{id}.{action}(ptr {value})");
        Check(Temp($"icmp ne ptr {result}, null"), "InvalidNativeOperation", register ? "Native callback table full." : "Invalid callback release.");
        return result;
    }

    void EmitCallbacks()
    {
        if (callbackTables.Count == 0) return;
        // Loading a slot and retaining its object must be indivisible with
        // respect to removal. Never hold the gate during a call or destruction.
        module.AppendLine("@cb.busy = internal global i8 0");
        code.AppendLine("""
            define internal void @cb.lock() {
              br label %retry
            retry:
              %old = atomicrmw xchg ptr @cb.busy, i8 1 acquire
              %ready = icmp eq i8 %old, 0
              br i1 %ready, label %done, label %retry
            done:
              ret void
            }
            """);
        foreach (var (signature, id) in callbackTables)
        {
            var contract = signature.Contract;
            var types = contract.Parameters.Select(p => TypeOf(p.Type)).ToArray();
            var parameters = string.Join(", ", types.Select((t, i) => $"{t} %arg{i}"));
            var incoming = string.Join(", ", contract.Parameters.Select((p, i) => $"{AbiParameter(p.Type)} %arg{i}"));
            var result = TypeOf(contract.Result);
            var prefix = "@cb." + id;
            for (int i = 0; i < CallbackCapacity; i++)
            {
                module.AppendLine($"{prefix}.slot{i} = internal global ptr null");
                code.AppendLine($"define internal {AbiResult(contract.Result)} {prefix}.thunk{i}({incoming}) {{");
                var fresh = AttachCallback();
                Line("call void @cb.lock()");
                var callback = Temp($"load atomic ptr, ptr {prefix}.slot{i} acquire, align 8");
                Retain(Kind.Object, callback);
                Line("store atomic i8 0, ptr @cb.busy release, align 1");
                var valid = Temp($"icmp ne ptr {callback}, null");
                if (exception != null)
                {
                    var clear = Temp($"icmp eq ptr {Pending()}, null");
                    valid = Temp($"and i1 {valid}, {clear}");
                }
                Test(valid, "invoke", "skip");
                Mark("skip");
                Release(Kind.Object, callback);
                DetachCallback(fresh);
                Line(result == "void" ? "ret void" : $"ret {result} zeroinitializer");
                Mark("invoke");
                var (function, receiver) = Dispatch(callback, "1");
                var args = "ptr " + receiver + (parameters == "" ? "" : ", " + parameters);
                if (CrossModule) args = ContextArgument() + ", " + args;
                var invoke = $"call {result} {function}({args})";
                // A throwing CODE call returns zero. Its pending exception is
                // inspected only after control returns through the native API.
                string returned = "";
                if (result == "void") Line(invoke);
                else returned = Temp(invoke);
                Release(Kind.Object, callback);
                DetachCallback(fresh);
                Line(result == "void" ? "ret void" : $"ret {result} {returned}");
                code.AppendLine("}");
            }
            foreach (var register in new[] { true, false })
            {
                code.AppendLine($"define internal ptr {prefix}.{(register ? "register" : "release")}(ptr %value) {{");
                for (int i = 0; i < CallbackCapacity; i++)
                {
                    var slot = $"{prefix}.slot{i}";
                    var thunk = $"{prefix}.thunk{i}";
                    // Registrations race for an empty slot. Native clients must
                    // quiesce calls before unregistering their function pointer.
                    var test = register
                        ? Temp($"extractvalue {{ptr,i1}} {Temp($"cmpxchg ptr {slot}, ptr null, ptr %value release monotonic")}, 1")
                        : Temp($"icmp eq ptr %value, {thunk}");
                    Test(test, "found" + i, "next" + i);
                    Mark("found" + i);
                    if (register) Line($"ret ptr {thunk}");
                    else
                    {
                        Line("call void @cb.lock()");
                        var heldValue = Temp($"atomicrmw xchg ptr {slot}, ptr null acq_rel");
                        Line("store atomic i8 0, ptr @cb.busy release, align 1");
                        Release(Kind.Object, heldValue);
                        Line($"ret ptr {heldValue}");
                    }
                    Mark("next" + i);
                }
                Line("ret ptr null");
                code.AppendLine("}");
            }
        }
    }
}
