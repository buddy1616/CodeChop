using System.Text;

namespace CODE.Compiler;

sealed partial class LLVM(NativeTarget target)
{
    readonly StringBuilder module = new();
    readonly StringBuilder code = new();
    readonly Dictionary<string, (string Library, string Signature)> imports = [];
    public readonly HashSet<string> DataExports = [];
    public IEnumerable<IGrouping<string, string>> Libraries =>
        imports.Keys.GroupBy(name => imports[name].Library);
    int serial;
    bool copyUtf8;


    static string TypeOf(CodeType k) => k.Tag switch
    {
        Kind.Record => "<{" + string.Join(", ", k.Record!.Parts.Select(TypeOf)) + "}>",
        Kind.Inline => $"[{k.Length} x {TypeOf(k.Element!.Element)}]",
        Kind.Short or Kind.Ushort => "i16",
        Kind.Int or Kind.Uint or Kind.Enum => "i32",
        Kind.Long or Kind.Ulong or Kind.Nint or Kind.Nuint => "i64",
        Kind.Float => "float",
        Kind.Double => "double",
        Kind.Char or Kind.Byte or Kind.Sbyte => "i8",
        Kind.Bool => "i1",
        Kind.Ref or Kind.String or Kind.Ptr or Kind.Pointer or Kind.NativeFn or Kind.Array or Kind.Object => "ptr",
        Kind.Void => "void",
        _ => throw new ArgumentException()
    };

    static string Name(Function f)
    {
        if (f.Symbol != null) return f.Symbol;
        string suffix = (f.Owner == null ? f.Slot > 0 : f.Owner.Methods.Any(m => m.Name == f.Name && m.Slot < f.Slot)) ? "$" + f.Slot : "";
        if (AggregateImport(f) || f.Import?.Convention == "&") return "code.abi." + f.Name.Replace("#", "$") + suffix;
        return f.Import?.Export ?? ("code." + f.Name.Replace("#", "$") + suffix);
    }
    void Register(string library, string name, string signature)
    {
        if (!target.Hosted) throw new InvalidDataException($"Hosted dependency {name} unavailable on {target.Name}");
        if (name == "main" || target.Windows && name == "_fltused") throw new InvalidDataException("External export conflicts with native runtime");
        if (imports.TryAdd(name, (library, signature))) module.AppendLine(signature.StartsWith('@') ? signature : "declare " + signature);
        else if (imports[name] != (library, signature)) throw new InvalidDataException($"Conflicting native declarations for {name}");
    }

    // Runtime primitives used only by the built-in string operations.
    void Runtime(string name, string result, string args) =>
        Register(target.CRuntime, name, $"{result} @{name}({args})");

    public string Emit(Compilation compilation)
    {
        if (!target.Hosted || target.Arm)
        {
            module.AppendLine($"target datalayout = \"{target.Layout}\"");
            module.AppendLine($"target triple = \"{target.Triple}\"");
        }
        if (!target.Hosted)
        {
            module.AppendLine("declare void @llvm.trap()");
            foreach (var (name, value) in compilation.StaticExports)
            {
                var data = value.Type == Kind.String ? Utf8Constant(value.Data) : $"{TypeOf(value.Type)} {value.Data}";
                module.AppendLine($"@{name} = constant {data}");
            }
        }
        if (target.Microsoft && compilation.Modules?.Static != true) module.AppendLine("@_fltused = global i32 0");
        program = compilation;
        var reachable = compilation.Reachable().ToArray();
        var libraries = compilation.Modules;
        if (CrossModule)
        {
            foreach (var f in reachable.Where(f => f.Owner != null && f.Symbol == null && f.Boundary == null && f.Slot > 0))
                f.Boundary = "bridge." + Name(f);
        }
        if (libraries?.Building == true)
        {
            code.AppendLine($"define void @{libraries.Marker}() {{ ret void }}");
        }
        allocated.UnionWith(reachable.SelectMany(f => f.Allocations));
        // Imported instances can enter through calls even without a local new.
        layouts.UnionWith(compilation.Shared);
        SetupExceptions(reachable);
        usedSlots.UnionWith(compilation.UsedSlots);
        foreach (var f in reachable)
        {
            if ((!target.Hosted || libraries?.Building == true) && f == compilation.Entry) continue;
            current = f;
            site = f.At;
            inLibrary = compilation.IsLibrary(f);
            var types = f.Parameters.Select(p => TypeOf(p.Type)).ToArray();
            var result = TypeOf(f.Result);
            if (f.Import is { } ext)
            {
                if (ext.Convention == "&")
                {
                    var item = TypeOf(f.Result.Element!.Element);
                    var storage = target.Windows ? "external dllimport" : "external";
                    Register(target.Windows ? ext.Windows : ext.Linux, ext.Export, $"@{ext.Export} = {storage} global {item}");
                    DataExports.Add(ext.Export);
                    code.AppendLine($"define internal ptr @{Name(f)}() {{ ret ptr @{ext.Export} }}");
                    continue;
                }
                // All supported conventions use the target ABI on Windows x64.
                if (!target.Windows && ext.Convention != "cdecl")
                    throw new InvalidDataException($"{ext.Convention} requires a Windows target");
                if ((target.Windows ? ext.Windows : ext.Linux) == "code.runtime")
                {
                    if (ext.Export == "code_copy_utf8" && f.Result == Kind.String && types is ["ptr"])
                    {
                        if (!copyUtf8) module.AppendLine("define internal ptr @code_copy_utf8(ptr %p) { ret ptr %p }");
                        copyUtf8 = true;
                    }
                    else if (ext.Export == "code_load_pointer" && result == "ptr" && types is ["ptr"])
                        module.AppendLine("define internal ptr @code_load_pointer(ptr %address) { %value = load ptr, ptr %address, align 1 ret ptr %value }");
                    else if (!target.Windows && libraries?.Building != true && ext.Export == "code_arguments" && result == "ptr" && types.Length == 0)
                        module.AppendLine("define internal ptr @code_arguments() { %value = load ptr, ptr @code.argv ret ptr %value }");
                    else throw new InvalidDataException("Unsupported runtime import " + ext.Export);
                    continue;
                }
                if (AggregateImport(f)) { ImportAggregate(f, target.Windows ? ext.Windows : ext.Linux, ext.Export); continue; }
                Register(target.Windows ? ext.Windows : ext.Linux, ext.Export,
                    $"{AbiResult(f.Result)} @{ext.Export}({string.Join(", ", f.Parameters.Select(p => AbiParameter(p.Type)))}{(ext.Variadic ? ", ..." : "")})");
                continue;
            }
            var inputs = f.Parameters.Select(p => p.Type).ToList();
            if (f.Owner != null) inputs.Insert(0, f.Owner.Type);
            if (f.Symbol != null && compilation.Imported(f.At.File))
            {
                module.AppendLine($"declare {result} @{Name(f)}({string.Join(", ", CrossModule ? inputs.Select(TypeOf).Prepend("ptr") : inputs.Select(TypeOf))})");
                continue;
            }
            var args = inputs.Select((t, i) => $"{TypeOf(t)} %p{i}");
            var linkage = f.Symbol == null ? "internal " : "";
            var attributes = target.Hosted ? "" : " noredzone nounwind";
            if (Debug) attributes += DebugFunction(f);
            code.AppendLine($"define {linkage}{result} @{Name(f)}({string.Join(", ", args)}){attributes} {{");
            frameStart = code.Length;
            foreach (var slot in f.Slots) Line($"%s{slot.Id} = alloca {TypeOf(slot.Storage)}, align 8");
            if (Debug) DebugSlots(f,inputs.Count);
            for (int i = 0; i < inputs.Count; i++)
            {
                Retain(inputs[i], $"%p{i}");
                InitSlot(f.Slots[i], $"%p{i}");
            }
            if (!Block(f.Body))
            {
                Cleanup(0);
                Line("ret void");
            }
            live.Clear();
            debugScope = null;
            code.AppendLine("}");
        }
        if (CrossModule)
            foreach (var f in reachable.Where(f => f.Boundary?.StartsWith("bridge.") == true))
                ExportWrapper(f, f.Boundary!, false, true);
        if (libraries?.Building == true)
        {
            foreach (var f in libraries.Boundaries) ExportWrapper(f,f.Boundary!,false);
            foreach (var (name,f) in libraries.Native) ExportWrapper(f,name,true);
        }
        if (!target.Hosted)
        {
            // A retained absolute pointer gives even position-independent EFI code
            // a real DIR64 relocation for firmware loaders moving the image.
            if (target.Firmware) module.AppendLine($"@code.anchor = constant ptr @{compilation.FirmwareEntry}");
            if (Debug) FinishDebug();
            return module.Append(code).ToString();
        }
        if (libraries?.Building != true)
        {
            if (target.Windows) code.AppendLine("define i32 @main() {");
            else
            {
                module.AppendLine("@code.argv = internal global ptr null");
                code.AppendLine("define i32 @main(i32 %argc, ptr %argv) {");
                Line("store ptr %argv, ptr @code.argv");
            }
            if (Concurrent) AttachMain();
            Line($"call void @{Name(compilation.Entry)}()");
            Unhandled();
            Line("ret i32 0");
            code.AppendLine("}");
        }
        if (workers) EmitWorker();
        EmitCallbacks();
        EmitThreadState();
        EmitParsers();
        EmitFormatters();
        EmitLifetimeHelpers();
        EmitDiagnostics();
        EmitTrace();
        if (Debug) FinishDebug();
        return module.Append(code).ToString();
    }

    void Line(string text)
    {
        code.Append("  ").Append(text);
        if (debugScope != null) code.Append(", !dbg ").Append(DebugLocation());
        code.AppendLine();
    }
    string Temp(string instruction)
    {
        var name = "%t" + serial++;
        Line($"{name} = {instruction}");
        return name;
    }
    string Label() => "b" + serial++;
    void Mark(string label) => code.AppendLine(label + ":");
    void Jump(string label) => Line("br label %" + label);
    void Test(string test, string yes, string no) => Line($"br i1 {test}, label %{yes}, label %{no}");

    readonly List<Slot> live = [];
    readonly Stack<(string Exit, string Next, int Depth)> loops = new();

    void InitSlot(Slot slot, string value)
    {
        if (slot.Box is { } field)
        {
            var box = Allocate(field.Owner);
            Line($"store {TypeOf(slot.Type)} {value}, ptr {FieldAddress(field, box)}");
            value = box;
        }
        Line($"store {TypeOf(slot.Storage)} {value}, ptr %s{slot.Id}");
        live.Add(slot);
    }

    void Cleanup(int depth)
    {
        for (int i = live.Count - 1; i >= depth; i--)
        {
            var slot = live[i];
            if (slot.Storage.Counted) Release(slot.Storage, Temp($"load ptr, ptr %s{slot.Id}"));
        }
    }

    bool Block(IEnumerable<Step> steps)
    {
        int depth = live.Count;
        bool terminated = false;
        foreach (var step in steps)
        {
            terminated = EmitStep(step);
            if (terminated) break;
        }
        if (!terminated) Cleanup(depth);
        live.RemoveRange(depth, live.Count - depth);
        return terminated;
    }

    bool EmitStep(Step step)
    {
        switch (step)
        {
            case TryBlock attempt: return Try(attempt);
            case Raise raise:
                var thrown = EmitValue(raise.Exception);
                site = raise.At;
                Guard(thrown);
                RaiseException(thrown, raise.At, raise.Rethrow);
                return true;
            case Failure failure:
                Report(failure.At, failure.Error, failure.Message, failure.Details.Select(d => (d.Label, EmitValue(d.Number))).ToArray());
                return true;
            case Scope s: return Block(s.Steps);
            case Return r:
                var keep = held.Count;
                var result = r.Expression == null ? "void" : TypeOf(r.Expression.Type) + " " + EvaluateHeld(r.Expression);
                var replaced = FinalizeExit(false);
                Forget(keep);
                if (replaced) return true;
                Discard(0);
                Cleanup(0);
                Line("ret " + result);
                return true;
            case Evaluate e:
                Release(e.Expression.Type, EmitValue(e.Expression));
                break;
            case Declare d:
                InitSlot(d.Slot, EmitValue(d.Source));
                break;
            case HardwareBlock hw: EmitHardware(hw); break;
            case Store s:
                Write(s.Target, s.Source, false, false);
                break;
            case Branch b:
                string yes = Label(), no = Label(), end = Label();
                Test(EmitValue(b.Test), yes, no);
                Mark(yes);
                bool left = Block(b.Yes);
                if (!left) Jump(end);
                Mark(no);
                bool right = Block(b.No);
                if (!right) Jump(end);
                if (left && right) return true;
                Mark(end);
                break;
            case Transfer t:
                if (FinalizeExit(true)) return true;
                var loop = loops.Peek();
                Cleanup(loop.Depth);
                Jump(t.Break ? loop.Exit : loop.Next);
                return true;
            case Loop w:
                string check = Label(), body = Label(), next = Label(), done = Label();
                Jump(w.PostTest ? body : check);
                Mark(check);
                Test(EmitValue(w.Test), body, done);
                Mark(body);
                loops.Push((done, next, live.Count));
                if (!Block(w.Body)) Jump(next);
                loops.Pop();
                Mark(next);
                Block(w.Update);
                Jump(check);
                Mark(done);
                break;
            default: throw new InvalidOperationException();
        }
        return false;
    }

    string Typed(Value v) => TypeOf(v.Type) + " " + EmitValue(v);
    // Keep receiver storage alive across RHS evaluation, including calls that replace a field.
    // Keep each referenced member or array owner live through the call.
    // Exceptional edges release the same owners via the held stack.
    string[] CallArguments(Value[] arguments, out List<Action> releases)
    {
        releases = [];
        var values = new string[arguments.Length];
        for (int i = 0; i < arguments.Length; i++)
        {
            if (arguments[i] is RefArgument r)
            {
                var location = Locate(r.Target);
                values[i] = location.Address;
                releases.Add(location.Done);
            }
            else values[i] = EvaluateHeld(arguments[i]);
        }
        return values;
    }

    (string Address, Action Done) Locate(Place place)
    {
        switch (place)
        {
            case Indirect memory:
                var pointer = EmitValue(memory.Address);
                Guard(pointer);
                return (pointer, () => { });
            case NativeMember member when member.Owner is Place owner:
                var (parent, release) = Locate(owner);
                return (Temp($"getelementptr i8, ptr {parent}, i64 {member.Field.Offset}"), release);
            case Load { Slot.IsRef: true } alias:
                return (Temp($"load ptr, ptr %s{alias.Slot.Id}"), () => { });
            case Load { Slot.Box: { } field } l:
                return (FieldAddress(field, Temp($"load ptr, ptr %s{l.Slot.Id}")), () => { });
            case Load l: return ($"%s{l.Slot.Id}", () => { });
            case Member { Receiver: ProjectView p }:
                var source = EvaluateHeld(p.Source);
                Guard(source);
                var address = RouteValue(p, source, true).Pointer;
                return (address, () => Release(p.Source.Type, source));
            case Member m:
                var obj = EvaluateHeld(m.Receiver);
                Guard(obj);
                return (FieldAddress(m.Field, obj), () => Release(m.Receiver.Type, obj));
            case Element e: return LocateElement(e);
            case ByteAt b:
                var buffer = EvaluateHeld(b.Buffer);
                Guard(buffer);
                return (Temp($"getelementptr i8, ptr {buffer}, {Typed(b.Index)}"), () => Release(b.Buffer.Type, buffer));
            default: throw new InvalidOperationException();
        }
    }

    static string Access(Place place) => place is Indirect { Volatile: true } ? "volatile " : "";

    string Read(Place place, string address)
    {
        if (place is NativeMember { Field.Width: > 0 } member) return Bits(member.Field,address);
        if (place is ByteAt)
        {
            var octet = Temp($"load i8, ptr {address}");
            return Temp($"zext i8 {octet} to i32");
        }
        var value = Temp($"load {Access(place)}{TypeOf(place.Type)}, ptr {address}, align 1");
        Retain(place.Type, value);
        return value;
    }

    readonly Stack<string> previous = new();
    string Write(Place place, Value source, bool update, bool postfix)
    {
        var saved = site;
        var depth = held.Count;
        site = place.Site ?? site;
        var (address, done) = Locate(place);
        if (update) previous.Push(Read(place, address));
        string value = EmitValue(source);
        string old = update ? previous.Pop() : "";
        if (place is NativeMember { Field.Width: > 0 } member) Bits(member.Field,address,value);
        else if (place is ByteAt)
        {
            var octet = Temp($"trunc i32 {value} to i8");
            Line($"store i8 {octet}, ptr {address}");
        }
        else
        {
            if (place.Type.Counted) Release(place.Type, Temp($"load ptr, ptr {address}"));
            Line($"store {Access(place)}{TypeOf(place.Type)} {value}, ptr {address}, align 1");
            if (update) Retain(place.Type, value);
        }
        done();
        Forget(depth);
        site = saved;
        return postfix ? old : value;
    }

    readonly Dictionary<string, string> literals = [];
    static string Utf8Constant(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text + "\0");
        var data = string.Concat(bytes.Select(b => $"\\{b:X2}"));
        return $"[{bytes.Length} x i8] c\"{data}\"";
    }

    string Literal(string text)
    {
        if (literals.TryGetValue(text, out var existing)) return existing;
        string name = "@str." + serial++;
        var data = Utf8Constant(text);
        if (!target.Hosted)
        {
            module.AppendLine($"{name} = private constant {data}");
            return literals[text] = name;
        }
        module.AppendLine($"{name} = private constant {{i64, [{Encoding.UTF8.GetByteCount(text) + 1} x i8]}} {{i64 -1, {data}}}");
        return literals[text] = $"getelementptr (i8, ptr {name}, i64 8)";
    }

    string Call(Function f, string? receiver, string[] values, bool dynamicCall = false, string? slot = null, Value[]? actual = null)
    {
        string callee = "@" + Name(f);
        var arguments = new List<string>();
        if (receiver != null)
        {
            Guard(receiver);
            if (dynamicCall) (callee, receiver) = Dispatch(receiver, slot ?? f.Slot.ToString());
            arguments.Add("ptr " + receiver);
        }
        if (CrossModule && (dynamicCall || f.Symbol != null)) arguments.Insert(0, ContextArgument());
        bool native = f.Import != null && !AggregateImport(f);
        arguments.AddRange(f.Parameters.Select((p, i) => (native ? AbiParameter(p.Type) : TypeOf(p.Type)) + " " + values[i]));
        if (f.Import?.Variadic == true)
        {
            callee = "(" + string.Join(", ",f.Parameters.Select(p => TypeOf(p.Type))) + ", ...) " + callee;
            for (int i=f.Parameters.Length;i<values.Length;i++) arguments.Add(TypeOf(actual![i].Type) + " " + values[i]);
        }
        string call = $"call {(native ? AbiResult(f.Result) : TypeOf(f.Result))} {callee}({string.Join(", ", arguments)})";
        string? caller = null;
        if (target.Hosted && !inLibrary && f.Import == null && program.IsLibrary(f))
        {
            tracksCaller = true;
            caller = Temp($"load ptr, ptr {Temp("call ptr @code.caller()")}");
            var location = Literal($"  Called from: {Position(site)}\n");
            Line($"store ptr {location}, ptr {Temp("call ptr @code.caller()")}");
        }
        string result = "";
        if (f.Result == Kind.Void) Line(call);
        else result = Temp(call);
        if (caller != null) Line($"store ptr {caller}, ptr {Temp("call ptr @code.caller()")}");
        CheckPending();
        if (f.Import != null && f.Result == Kind.String) result = Concat(result, Literal(""));
        for (int i = 0; i < values.Length; i++) Release(i < f.Parameters.Length ? f.Parameters[i].Type : actual![i].Type, values[i]);
        return result;
    }

    string EmitValue(Value v)
    {
        var saved = site;
        site = v.Site ?? site;
        var depth = held.Count;
        var result = EmitExpression(v);
        Forget(depth);
        site = saved;
        return result;
    }

    string EmitExpression(Value v)
    {
        string type = TypeOf(v.Type);
        switch (v)
        {
            case WeakOperation weak:
                var sourceView = EmitValue(weak.Source);
                destructors.Add(Kind.Object);
                if (weak.Type != Kind.Ptr) return Temp($"call ptr @weak.lock(ptr {sourceView})");
                Line($"call void @weak.add(ptr {Owner(sourceView)})");
                Release(weak.Source.Type,sourceView);
                return sourceView;
            case Descriptor descriptor: return Describe(descriptor);
            case NativeCall call: return InvokeNative(call);
            case RegisterCallback registration: return ChangeCallback(registration.Managed, registration.Type.Signature!, true);
            case ReleaseCallback release: return ChangeCallback(release.Native, release.Native.Type.Signature!, false);
            case RecordInit init when init.Type.Record!.Overlay:
                var buffer = Scratch(type);
                Line($"store {type} zeroinitializer, ptr {buffer}");
                foreach (var (index,item) in init.Items)
                {
                    var part = init.Type.Record.Fields.Values.ElementAt(index);
                    var cell = Temp($"getelementptr i8, ptr {buffer}, i64 {part.Offset}");
                    if (part.Width != 0) Bits(part,cell,EmitValue(item));
                    else Line($"store {Typed(item)}, ptr {cell}, align 1");
                }
                return Temp($"load {type}, ptr {buffer}");
            case RecordInit init:
                var record = "zeroinitializer";
                foreach (var (index, item) in init.Items) record = Temp($"insertvalue {type} {record}, {Typed(item)}, {index}");
                return record;
            case NativeMember field when field.Owner.Type.Record!.Overlay:
                var overlay = Scratch(TypeOf(field.Owner.Type));
                Line($"store {Typed(field.Owner)}, ptr {overlay}");
                return Read(field,Temp($"getelementptr i8, ptr {overlay}, i64 {field.Field.Offset}"));
            case NativeMember field:
                return Temp($"extractvalue {Typed(field.Owner)}, {field.Field.Index}");
            case AddressOf addressOf:
                return Locate(addressOf.Storage).Address;
            case ShiftPointer shift:
                var startPointer = EmitValue(shift.Base);
                Guard(startPointer);
                return Temp($"getelementptr {TypeOf(shift.Type.Element!.Element)}, ptr {startPointer}, {Typed(shift.Delta)}");
            case NativeCast native:
                var source = EmitValue(native.Source);
                var original = TypeOf(native.Source.Type);
                if (original == type) return source;
                return Temp($"{(original == "ptr" ? "ptrtoint" : "inttoptr")} {original} {source} to {type}");
            case Cell c:
                var box = Temp($"load ptr, ptr %s{c.Variable.Id}");
                Retain(c.Type, box);
                return box;
            case Closure closure:
                var environment = Allocate(closure.Class);
                Hold(closure.Type, environment);
                foreach (var capture in closure.Captures)
                    Line($"store {Typed(capture.Value)}, ptr {FieldAddress(capture.Field, environment)}");
                return environment;
            case PointerOffset offset:
                var ptr = EmitValue(offset.Address);
                Guard(ptr);
                return Temp($"getelementptr i8, ptr {ptr}, {Typed(offset.Offset)}");
            case ArrayNew n: return NewArray(n);
            case ArrayLength l:
                var array = EmitValue(l.Source);
                Guard(array);
                var length = Temp($"load i32, ptr {array}");
                Release(l.Source.Type, array);
                return length;
            case Constant c: return c.Type == Kind.String ? Literal(c.Data) : c.Data;
            case Place place:
                var (address, done) = Locate(place);
                var loaded = Read(place, address);
                done();
                return loaded;
            case Update u: return Write(u.Target, u.Source, true, u.Postfix);
            case Previous: return previous.Peek();
            case Refine r: return EmitValue(r.Source);
            case NativeAddress function: return "@" + Name(function.Target);
            case AtomicOp atom: return EmitAtomic(atom);
            case StartWorker worker:
                workers = true;
                var callback = EvaluateHeld(worker.Callback);
                Guard(callback);
                var handle = Temp($"call ptr @code.start(ptr {callback})");
                Release(worker.Callback.Type, callback);
                return handle;
            case CheckedCast check: return CheckObject(check);
            case ParseValue parse: return ParsePrimitive(parse);
            case Inspect test: return InspectType(test);
            case ProjectView projection: return RouteValue(projection, EmitValue(projection.Source), false).Pointer;
            case Adjust a:
                return AdjustAddress(EmitValue(a.Source), a.Source.Type.Class!, a.Path);
            case Construct n:
                var start = held.Count;
                var args = CallArguments(n.Arguments, out var ctorRefs);
                var obj = Allocate(n.Class);
                Hold(n.Type, obj);
                Call(n.Constructor, obj, args);
                foreach (var finish in ctorRefs) finish();
                Forget(start);
                Hold(n.Type, obj);
                foreach (var init in n.Fields)
                {
                    var receiverPtr = init.Path == null ? obj : AdjustAddress(obj, n.Class, init.Path);
                    var cell = FieldAddress(init.Field, receiverPtr);
                    var value = Typed(init.Value);
                    if (init.Field.Type.Counted) Release(init.Field.Type, Temp($"load ptr, ptr {cell}"));
                    Line($"store {value}, ptr {cell}");
                }
                return obj;
            case Invoke i:
                string? dynamicSlot = null;
                string? receiver = null;
                if (i.Receiver is ProjectView p)
                    (receiver, dynamicSlot) = RouteValue(p, EmitValue(p.Source), false);
                else if (i.Receiver != null) receiver = EmitValue(i.Receiver);
                if (i.Receiver != null) Hold(i.Receiver.Type, receiver!);
                var result = Call(i.Target, receiver, CallArguments(i.Arguments, out var refs), i.Virtual, dynamicSlot, i.Arguments);
                foreach (var finish in refs) finish();
                if (i.Receiver != null) Release(i.Receiver.Type, receiver!);
                return result;
            case FormatValue format: return FormatPrimitive(format.Source);
            case ConvertValue cast:
                var from = cast.Source.Type.Tag;

                var destination = cast.Type.Tag;
                if (TypeOf(from) == type) return EmitValue(cast.Source);
                bool fromFp = from is Kind.Float or Kind.Double;
                bool toFp = destination is Kind.Float or Kind.Double;
                string op = (fromFp, toFp) switch
                {
                    (true, true) => from == Kind.Float ? "fpext" : "fptrunc",
                    (true, false) => destination.Unsigned() ? "fptoui" : "fptosi",
                    (false, true) => (from == Kind.Bool || from.Unsigned()) ? "uitofp" : "sitofp",
                    _ => cast.Source.Type.Size() > cast.Type.Size() ? "trunc" : (from == Kind.Bool || from.Unsigned()) ? "zext" : "sext"
                };
                return Temp($"{op} {Typed(cast.Source)} to {type}");
            case Operation o: return Binary(o);
            default: throw new InvalidOperationException();
        }
    }

    string Binary(Operation o)
    {
        var a = EvaluateHeld(o.Left);
        if (o.Op is "&&" or "||")
        {
            string rhs = Label(), skip = Label(), join = Label(), tail = Label();
            Test(a, o.Op == "&&" ? rhs : skip, o.Op == "&&" ? skip : rhs);
            Mark(rhs);
            var right = EmitValue(o.Right);
            Jump(tail);
            Mark(tail);
            Jump(join);
            Mark(skip);
            Jump(join);
            Mark(join);
            return Temp($"phi i1 [ {a}, %{skip} ], [ {right}, %{tail} ]");
        }
        var b = EmitValue(o.Right);
        if (o.Type == Kind.String)
        {
            var combined = Concat(a, b);
            Release(Kind.String, a);
            Release(Kind.String, b);
            return combined;
        }
        var kind = o.Left.Type.Tag;
        var lhs = a;
        var rhsValue = b;
        if (kind == Kind.Object)
        {
            lhs = Owner(a);
            rhsValue = Owner(b);
        }
        if (kind == Kind.String)
        {
            Runtime("strcmp", "i32", "ptr, ptr");
            lhs = Temp($"call i32 @strcmp(ptr {a}, ptr {b})");
            rhsValue = "0";
            kind = Kind.Int;
        }
        bool fp = kind is Kind.Float or Kind.Double;
        if (!fp && o.Op is "/" or "%") CheckDivision(kind, a, b);
        if (o.Op is "<<" or ">>")
            rhsValue = Temp($"and {TypeOf(kind)} {b}, {8 * o.Type.Size() - 1}");
        string op = o.Op switch
        {
            "+" => fp ? "fadd" : "add",
            "-" => fp ? "fsub" : "sub",
            "*" => fp ? "fmul" : "mul",
            "/" => fp ? "fdiv" : "sdiv",
            "%" => "srem",
            "<<" => "shl", ">>" => kind.Unsigned() ? "lshr" : "ashr",
            "&" => "and", "|" => "or", "^" => "xor",
            "==" => fp ? "fcmp oeq" : "icmp eq",
            "!=" => fp ? "fcmp une" : "icmp ne",
            "<" => fp ? "fcmp olt" : "icmp slt",
            "<=" => fp ? "fcmp ole" : "icmp sle",
            ">" => fp ? "fcmp ogt" : "icmp sgt",
            ">=" => fp ? "fcmp oge" : "icmp sge",
            _ => throw new InvalidOperationException()
        };
        if (kind.Unsigned()) op = op.Replace("icmp s", "icmp u").Replace("sdiv", "udiv").Replace("srem", "urem");
        var result = Temp($"{op} {TypeOf(kind)} {lhs}, {rhsValue}");
        Release(o.Left.Type, a);
        Release(o.Right.Type, b);
        return result;
    }

    // NUL-terminated inputs live in the x64 address space, so both lengths fit in i64 together.
    string Concat(string a, string b)
    {

        Runtime("strlen", "i64", "ptr");
        Runtime("malloc", "ptr", "i64");
        Runtime("memcpy", "ptr", "ptr, ptr, i64");
        Guard(a);
        Guard(b);
        var first = Temp($"call i64 @strlen(ptr {a})");
        var second = Temp($"call i64 @strlen(ptr {b})");
        var tail = Temp($"add i64 {second}, 1");
        var total = Temp($"add i64 {first}, {tail}");
        var buffer = AllocateBytes(total);
        var suffix = Temp($"getelementptr i8, ptr {buffer}, i64 {first}");
        Line($"call ptr @memcpy(ptr {buffer}, ptr {a}, i64 {first})");
        Line($"call ptr @memcpy(ptr {suffix}, ptr {b}, i64 {tail})");
        return buffer;
    }
}
