using System.Globalization;
using System.Text.Json;
using Antlr4.Runtime;
using static CODE.Compiler.CodeParser;

namespace CODE.Compiler;

public sealed partial class Compilation
{
    sealed partial class Binder(Compilation index, Function fn)
    {
        readonly Dictionary<string, Slot> locals = [];
        int loopDepth;
        string scopeName = Parent(fn.Name);
        Dictionary<Slot, CodeType> facts = [];
        // Two ref parameters can designate the same caller variable.
        void Invalidate(Slot slot)
        {
            facts.Remove(slot);
            if (slot.IsRef)
                foreach (var other in fn.Slots.Where(s => s.IsRef)) facts.Remove(other);
        }
        Value ReadSlot(Slot slot) => facts.TryGetValue(slot, out var t) ? new Refine(new Load(slot), t) : new Load(slot);
        Location At(ParserRuleContext c) => new(fn.At.File, c.Start.Line, c.Start.Column + 1);
        BindingError Fail(ParserRuleContext c, string message) => new(new(At(c), message));
        Value Self => new Load(fn.Slots[0]);

        void Parameters()
        {
            if (fn.Owner != null) DeclareSlot("this", fn.Owner.Type);
            foreach (var p in fn.Parameters) DeclareSlot(p.Name, p.Type);
        }

        public void Initialize(ClassDef owner, FieldContext[] fields)
        {
            Parameters();
            foreach (var field in owner.Fields)
            {
                if (fields[field.Index].expr() is { } expr)
                    fn.Body.Add(new Store(new Member(Self, field), Expected(expr, field.Type)));
            }
        }

        public void Bind(StatementContext[] statements)
        {
            statements = index.ReflectionBody(fn, statements);
            Parameters();
            if (index.chains.TryGetValue(fn, out var chain)) Chain(fn.Owner!, chain);
            if (!Block(statements, fn.Body) && fn.Result != Kind.Void)
                throw new BindingError(new(fn.At, "Missing return value"));
        }

        Slot DeclareSlot(string name, CodeType type)
        {
            var slot = new Slot(fn.Slots.Count, type) { DebugName = name };
            fn.Slots.Add(slot);
            locals.Add(name, slot);
            return slot;
        }

        static bool Numeric(CodeType type) => type.Tag is >= Kind.Char and <= Kind.Double;
        static int Rank(Value value, CodeType expected)
        {
            if (value.Type == expected) return 0;
            if (expected.Array != null && value is Constant { Data: "null" } && value.Type == Kind.Ptr) return 1;
            if ((expected.Tag is Kind.Pointer or Kind.NativeFn) && value is Constant { Data: "null" } && value.Type == Kind.Ptr) return 1;
            if (Numeric(value.Type) && Numeric(expected) && Abi.Widens(value.Type, expected))
                return Math.Abs((int)expected.Tag - (int)value.Type.Tag);
            if (expected.Tag == Kind.Object)
            {
                if (value is Constant { Data: "null" } && value.Type == Kind.Ptr) return 1;
                if (value.Type.Tag == Kind.Object)
                {
                    var target = Formula.Of(expected);
                    if (value is Construct fresh ? target.Matches(fresh.Class) : Formula.Of(value.Type).Implies(target)) return 1;
                }
            }
            return -1;
        }

        static BindingError Ambiguous(Location at, string name, IEnumerable<string> paths) =>
            new(new(at, $"Ambiguous {name}: {string.Join(", ", paths)}. Qualify a branch with a superclass alias."));

        Value Coerce(Location at, Value v, CodeType type)
        {
            if (type == Kind.Void || v.Type == Kind.Void) throw new BindingError(new(at, "Expected a value"));
            if (v.Type == type) return v;
            if (type.Tag == Kind.Ref || v.Type.Tag == Kind.Ref) throw new BindingError(new(at, $"Incompatible ref argument. Expected {type}, got {v.Type}"));
            if (Rank(v, type) < 0) throw new BindingError(new(at, $"Expected {type}, got {v.Type}"));
            if (type.Tag is Kind.Array or Kind.Pointer or Kind.NativeFn) return new Constant(type, "null");
            if (type.Tag != Kind.Object) return new ConvertValue(type.Tag, v);
            if (v.Type.Tag != Kind.Object) return new Constant(type, "null");
            if (type.Constraint != null) return new Refine(v, type);
            if (v.Type.Class == null) return ProjectTo(at, v, type.Class!);
            var paths = v.Type.Class.Root.Tree().Where(p => p.Class == type.Class).ToArray();
            if (paths.Length != 1) throw Ambiguous(at, "conversion to " + type, paths.Select(p => p.Label));
            return new Adjust(v, paths[0]);
        }

        Value Require(ParserRuleContext node, Value v, CodeType type) => Coerce(At(node), v, type);

        static MethodChoice Select(Location at, string name, IEnumerable<MethodChoice> options, Value[] args)
        {
            var applicable = options.Where(o => o.Method.Parameters.Length == args.Length || o.Method.Import?.Variadic == true && args.Length > o.Method.Parameters.Length)
                .Select(o => (Choice: o, Ranks: o.Method.Parameters.Select((p, i) => Rank(args[i], p.Type)).ToArray()))
                .Where(c => c.Ranks.All(r => r >= 0)).ToArray();
            if (applicable.Any(o => o.Choice.Method.Import?.Variadic != true))
                applicable = applicable.Where(o => o.Choice.Method.Import?.Variadic != true).ToArray();
            bool Better(int[] a, int[] b) => a.Zip(b).All(p => p.First <= p.Second) && (a.Length > b.Length || a.Length == b.Length && !a.SequenceEqual(b));
            var best = applicable.Where(c => !applicable.Any(o => Better(o.Ranks, c.Ranks))).ToArray();
            if (best.Length == 0) throw new BindingError(new(at, "No matching " + name));
            if (best.Length > 1) throw Ambiguous(at, name, best.Select(o => (o.Choice.Path?.Label ?? o.Choice.Method.Name) + "." + o.Choice.Method.Signature));
            return best[0].Choice;
        }

        Value[] Arguments(Location at, Function target, Value[] args) =>
            args.Select((v, i) => i < target.Parameters.Length ? Coerce(at, v, target.Parameters[i].Type) : Promote(at,v)).ToArray();

        static Value Promote(Location at, Value v) => v.Type.Tag switch
        {
            Kind.Float => new ConvertValue(Kind.Double,v),
            Kind.Bool or Kind.Byte or Kind.Char or Kind.Sbyte or Kind.Short or Kind.Ushort => new ConvertValue(Kind.Int,v),
            Kind.Int or Kind.Uint or Kind.Long or Kind.Ulong or Kind.Nint or Kind.Nuint or Kind.Double or Kind.Enum
                or Kind.Ptr or Kind.Pointer or Kind.NativeFn or Kind.String => v,
            _ => throw new BindingError(new(at,"Expected a native scalar or pointer for variadic argument"))
        };

        Function Constructor(Location at, ClassDef cls, Value[] args)
        {
            var visible = cls.Constructors.Where(c => index.Accessible(c.Name, scopeName)).ToArray();
            if (visible.Length == 0) throw new BindingError(new(at, "Inaccessible constructor for " + cls.Name));
            var target = Select(at, "constructor for " + cls.Name, visible.Select(c => new MethodChoice(cls.Root, c)), args).Method;
            index.Check(target.Name, scopeName, at);
            fn.Calls.Add(target);
            return target;
        }

        public Construct ConstructObject(Location at, ClassDef cls, Value[] args)
        {
            if (cls.Root == null) throw Problem(at, "Invalid class hierarchy " + cls.Name);
            if (cls.Missing.Count != 0) throw new BindingError(new(at,
                $"Cannot construct {cls.Name}. Unresolved contracts: {string.Join(", ", cls.Missing)}"));
            var ctor = Constructor(at, cls, args);
            fn.Allocations.Add(cls);
            return new(cls, ctor, Arguments(at, ctor, args));
        }

        void Chain(ClassDef owner, ChainContext[] chain)
        {
            var explicitCalls = new Dictionary<View, ChainContext>();
            foreach (var call in chain)
            {
                string name = call.path().GetText();
                var concrete = call.typeArgs() == null ? null : index.NamedType(call.path(), call.typeArgs(), scopeName, At(call)).Class;
                var paths = owner.Root.Children.Where(c => concrete != null ? c.Class == concrete : c.Edge!.Alias == name || c.Class.Name == name ||
                    index.origins.TryGetValue(c.Class, out var original) && (original == name || Short(original) == name) ||
                    c.Class.Name.Split('.').Last() == name).ToArray();
                if (paths.Length == 0) throw Fail(call, "Unknown direct superclass " + name);
                if (paths.Length > 1) throw Ambiguous(At(call), name, paths.Select(p => p.Label));
                if (!explicitCalls.TryAdd(paths[0], call)) throw Fail(call, "Duplicate superclass initializer " + name);
            }
            foreach (var path in owner.Root.Children)
            {
                var call = explicitCalls.GetValueOrDefault(path);
                var at = call == null ? fn.At : At(call);
                var args = call?.arguments().expr().Select(Expr).ToArray() ?? [];
                var ctor = Constructor(at, path.Class, args);
                fn.Body.Add(new Evaluate(new Invoke(ctor, Arguments(at, ctor, args), new Adjust(Self, path))));
            }
            fn.Calls.Add(owner.Initialize);
            fn.Body.Add(new Evaluate(new Invoke(owner.Initialize, [], Self)));
        }

        Value? Find(ParserRuleContext node, string name)
        {
            if (locals.TryGetValue(name, out var slot)) return ReadSlot(slot);
            if (Captured(name) is { } captured) return captured;
            index.ExpandName(scopeName, name, At(node), out var alias);
            if (alias?.Raw is { } raw) return new Constant(Kind.String, raw);
            if (alias?.Literal != null) return alias.Literal;
            if (outer != null)
            {
                if (LexicalClass is { } cls && (cls.Root.Fields(name).Any() || cls.Bases.Any(b => b.Alias == name)))
                    return Lookup(node, Captured("this")!, name, false);
                return null;
            }
            return fn.Owner == null ? null : Lookup(node, Self, name, false);
        }

        Value? Lookup(ParserRuleContext node, Value receiver, string name, bool inherited)
        {
            if (receiver.Type.Tag == Kind.Pointer && name == "value") return new Indirect(receiver, receiver.Type.Element!.Element);
            if (receiver.Type == Kind.Ptr && name == "value") throw Fail(node, "Cast Pointer to Pointer<T> before dereferencing");
            if (receiver.Type.Record is { } layout && layout.Fields.TryGetValue(name, out var nativeField))
                return new NativeMember(receiver, nativeField);
            if (receiver.Type == Kind.String && name == "length") return StringMember(node, receiver, name, []);
            if (receiver.Type.Array != null && name == "length") return new ArrayLength(receiver);
            if (receiver.Type.Constraint != null) return BooleanField(node, receiver, name);
            if (receiver.Type.Class is not { } cls) return null;
            var paths = cls.Root.Fields(name, inherited).ToArray();
            var visible = paths.Where(p => index.Accessible(Join(p.Class.Name, name), scopeName)).ToArray();
            if (paths.Length > 0 && visible.Length == 0) throw Fail(node, "Inaccessible field " + name);
            paths = visible;
            var aliases = cls.Root.Children.Where(p => p.Edge!.Alias == name).ToArray();
            if (paths.Length + aliases.Length > 1)
                throw Ambiguous(At(node), name, paths.Concat(aliases).Select(p => p.Label));
            if (aliases.Length == 1) return new Adjust(receiver, aliases[0], true);
            if (paths.Length == 0) return null;
            var path = paths[0];
            var field = path.Class.Fields.Single(f => f.Name == name);
            index.Check(Join(path.Class.Name, name), scopeName, At(node));
            return new Member(path.Parent == null ? receiver : new Adjust(receiver, path), field);
        }

        Value FieldOf(ParserRuleContext node, Value receiver, string name, bool inherited = false) =>
            Lookup(node, receiver, name, inherited) ?? throw Fail(node, $"Unknown field {name} on {receiver.Type}");

        Place Writable(ExprContext node)
        {
            var value = node is VariableContext && locals.TryGetValue(node.GetText(), out var slot) ? new Load(slot) : Expr(node);
            if (value is Load l && fn.Owner != null && l.Slot.Id == 0) throw Fail(node, "Cannot assign this");
            if (value is NativeMember member)
            {
                Value root = member;
                while (root is NativeMember part) root = part.Owner;
                if (root is not Place) throw Fail(node, "Cannot modify a temporary native record");
            }
            if (value is ByteAt b && b.Buffer.Type == Kind.String) throw Fail(node, "Strings are immutable");
            return value as Place ?? throw Fail(node, "Expected writable variable or field");
        }

        void Simple(SimpleContext s, List<Step> body, List<string> names)
        {
            switch (s)
            {
                case UninitializedContext plain:
                    var native = index.ResolveType(plain.spec(), scopeName, At(plain));
                    var localName = plain.ID().GetText();
                    if (!native.Native() || locals.ContainsKey(localName) || localName is "this" or "base") throw Fail(plain, "Expected a fresh native local");
                    names.Add(localName);
                    body.Add(new Declare(DeclareSlot(localName, native), new Constant(native, "zeroinitializer")));
                    break;
                case LocalContext l:
                    string id = l.ID().GetText(), type = l.spec().GetText();
                    if (id is "this" or "base" || locals.ContainsKey(id) || index.aliases.ContainsKey(Join(scopeName, id))) throw Fail(l, $"Duplicate local {id}");
                    if (type == "var") throw Fail(l, "Use let instead of var for inferred declarations");
                    var value = type == "let" ? Expr(l.expr()) : Expected(l.expr(), index.ResolveType(l.spec(), scopeName, At(l)));
                    if (value.Type == Kind.Void) throw Fail(l, "Cannot store void");
                    names.Add(id);
                    var declared = DeclareSlot(id, value.Type);
                    declared.BorrowsFrame = Borrowed(value);
                    body.Add(new Declare(declared, value));
                    break;
                case AssignContext a:
                    if (a.expr(0) is IndexContext access && Expr(access.expr(0)) is { Type.Tag: Kind.Object } instance)
                    {
                        // Preserve the receiver and key across get, RHS and set.
                        var steps = new Scope([]);
                        var key = Expr(access.expr(1));
                        if (key.Type == Kind.Void) throw Fail(a, "Expected index value");
                        var obj = Temporary(instance.Type);
                        var at = Temporary(key.Type);
                        steps.Steps.Add(new Declare(obj, instance));
                        steps.Steps.Add(new Declare(at, key));
                        var next = Expr(a.expr(1));
                        if (a.op.Text != "=")
                        {
                            var old = Method(a, new Load(obj), "get", new Load(at));
                            next = Binary(a, a.op.Text[..1], old, next);
                        }
                        var setter = Method(a, new Load(obj), "set", new Load(at), next);
                        if (setter.Type != Kind.Void) throw Fail(a, "Indexed setter must return void");
                        steps.Steps.Add(new Evaluate(setter));
                        body.Add(steps);
                        break;
                    }
                    var target = Writable(a.expr(0));
                    var rhs = a.op.Text == "=" ? Expected(a.expr(1), target.Type) : Expr(a.expr(1));
                    TrackBorrow(a, target, rhs);
                    if (target is Load changed) Invalidate(changed.Slot);
                    if (a.op.Text != "=")
                    {
                        rhs = Binary(a, a.op.Text[..1], new Previous(target.Type), rhs);
                        body.Add(new Evaluate(new Update(target, Require(a, rhs, target.Type), false)));
                    }
                    else body.Add(new Store(target, Require(a, rhs, target.Type)));
                    break;
                case EvaluateContext e:
                    var call = Expr(e.expr());
                    if (call is not (Invoke or Update or Construct or NativeCall or ReleaseCallback or AtomicOp)) throw Fail(e, "Expected a call or update");
                    body.Add(new Evaluate(call));
                    break;
            }
        }

        Loop BindLoop(ExprContext? test, BlockContext block, bool post = false)
        {
            facts.Clear();
            Value condition = test == null ? new Constant(Kind.Bool, "true") : Require(test, Expr(test), Kind.Bool);
            var loop = new Loop(condition, [], [], post);
            if (!post) Narrow(condition, true);
            loopDepth++;
            Block(block.statement(), loop.Body);
            loopDepth--;
            facts.Clear();
            return loop;
        }

        bool Block(StatementContext[] statements, List<Step> body)
        {
            var outer = scopeName;
            var macros = statements.OfType<AliasStatementContext>().Select(x => x.macro()).ToArray();
            if (macros.Length != 0)
            {
                scopeName = Join(scopeName, "#block" + index.policies.Count);
                index.policies[scopeName] = new(Access.Private, Access.Private);
                foreach (var macro in macros)
                {
                    if (macro.DATA_BLOCK() != null && locals.ContainsKey(index.MacroName(macro))) throw Fail(macro, "Duplicate data declaration");
                    index.AddAlias(scopeName, macro, macro.access());
                }
                foreach (var macro in macros) index.ResolveAlias(Join(scopeName, index.MacroName(macro)), scopeName, At(macro));
            }
            var names = new List<string>();
            bool returned = false;
            for (int position = 0; position < statements.Length; position++)
            {
                var s = statements[position];
                if (returned) throw Fail(s, "Unreachable statement");
                switch (s)
                {
                    case DeferredContext cleanup:
                        // The protected suffix starts here, after registration. Bind cleanup
                        // against just the slots that are already in scope.
                        fn.HandlesExceptions = true;
                        var region = new TryBlock([], [], [], Temporary(index.ExceptionType(At(s)).Type));
                        body.Add(region);
                        facts.Clear();
                        bool finalExit = Block(cleanup.block().statement(), region.Final);
                        facts.Clear();
                        returned = Block(statements[(position+1)..].Where(x => x is not AliasStatementContext).ToArray(), region.Body) || finalExit;
                        facts.Clear();
                        position = statements.Length;
                        break;
                    case HardwareContext hw: body.Add(BindHardware(hw)); break;
                    case AttemptContext attempt: returned = BindTry(attempt, body); break;
                    case RaiseContext raise:
                        fn.HandlesExceptions = true;
                        if (raise.expr() == null && catches.Count == 0) throw Fail(raise, "Rethrow requires a catch block");
                        var exception = raise.expr() == null ? new Load(catches.Peek()) : Expr(raise.expr());
                        if (exception.Type.Class == null) throw Fail(raise, "Expected Exception");
                        body.Add(new Raise(Require(raise, exception, index.ExceptionType(At(raise)).Type), At(raise), raise.expr() == null));
                        returned = true;
                        break;
                    case FailureContext failure:
                        string Text(int i) => JsonSerializer.Deserialize<string>(failure.STRING(i).GetText())!;
                        var details = failure.expr().Select((e, i) => (Text(i + 2), Expected(e, Kind.Long))).ToArray();
                        body.Add(new Failure(At(failure), Text(0), Text(1), details));
                        returned = true;
                        break;
                    case EachContext each: body.Add(ForEach(each)); break;
                    case SelectionContext selection: body.Add(Switch(selection, out returned)); break;
                    case BasicContext basic: Simple(basic.simple(), body, names); break;
                    case RetContext r:
                        if (inferReturn)
                        {
                            inferReturn = false;
                            var inferred = r.expr() == null ? null : Expr(r.expr());
                            fn.Result = inferred?.Type ?? Kind.Void;
                            if (inferred?.Type == Kind.Void) throw Fail(r, "Cannot return void expression");
                            body.Add(new Return(Returnable(r, inferred)));
                            returned = true;
                            break;
                        }
                        if ((r.expr() == null) != (fn.Result == Kind.Void)) throw Fail(r, "Return type mismatch");
                        body.Add(new Return(Returnable(r, r.expr() == null ? null : Expected(r.expr(), fn.Result))));
                        returned = true;
                        break;
                    case ConditionContext b:
                        var branch = new Branch(Require(b, Expr(b.expr()), Kind.Bool), [], []);
                        body.Add(branch);
                        var before = facts;
                        facts = new(before);
                        Narrow(branch.Test, true);
                        bool yes = Block(b.block(0).statement(), branch.Yes);
                        var afterYes = facts;
                        facts = new(before);
                        Narrow(branch.Test, false);
                        bool no = b.block().Length == 2 && Block(b.block(1).statement(), branch.No);
                        if (no) facts = afterYes;
                        else if (!yes) facts = facts.Where(k => afterYes.TryGetValue(k.Key, out var t) && t == k.Value).ToDictionary();
                        returned = yes && no;
                        break;
                    case LoopContext w: body.Add(BindLoop(w.expr(), w.block())); break;
                    case DoLoopContext d: body.Add(BindLoop(d.expr(), d.block(), true)); break;
                    case ForLoopContext f:
                        var scope = new Scope([]);
                        var initNames = new List<string>();
                        if (f.init != null) Simple(f.init, scope.Steps, initNames);
                        var loop = BindLoop(f.expr(), f.block());
                        if (f.update is LocalContext) throw Fail(f, "Cannot declare a local in for update");
                        if (f.update != null) Simple(f.update, loop.Update, initNames);
                        scope.Steps.Add(loop);
                        body.Add(scope);
                        foreach (var name in initNames) locals.Remove(name);
                        break;
                    case TransferContext t:
                        if (loopDepth == 0) throw Fail(t, "Expected enclosing loop");
                        body.Add(new Transfer(t.op.Text == "break"));
                        returned = true;
                        break;
                }
            }
            foreach (var name in names) locals.Remove(name);
            scopeName = outer;
            return returned;
        }

        Value Call(ParserRuleContext node, string name, ArgumentsContext? args, Value? receiver = null, Value[]? supplied = null)
        {
            var typeArgs = node switch { InvokeContext i => i.typeArgs(), MemberContext m => m.typeArgs(), _ => null };
            if (receiver == null && args != null && name is "nativeWeakView" or "nativeWeakLock" &&
                fn.Owner is { } weak && index.IsWeak(weak))
            {
                var subject = index.classArguments[weak]["T"];
                if (subject.Class == null) throw Fail(node,"Weak requires a class reference");
                var input = Expr(args.expr(0));
                return new WeakOperation(input, name == "nativeWeakView" ? Kind.Ptr : subject);
            }
            if (receiver == null && args != null && name == "nativeDescriptor" && index.IsReflectionLibrary(fn))
            {
                if (typeArgs?.spec().Length == 1 && args.expr().Length == 0)
                    return new Descriptor(index.ResolveType(typeArgs.spec(0),scopeName,At(node)), null);
                if (typeArgs == null && args.expr().Length == 1)
                {
                    var subject = Expr(args.expr(0));
                    return new Descriptor(subject.Type, subject);
                }
                throw Fail(node,"Invalid descriptor request");
            }
            if (receiver == null && args != null && name == "nativeStartWorker" && index.IsLibrary(fn))
            {
                if (args.expr().Length != 1) throw Fail(node, "Expected worker callback");
                var signature = index.Callback([], Kind.Void, At(node));
                fn.VirtualCalls.Add(signature.Callable!);
                return new StartWorker(Expected(args.expr(0), signature.Type));
            }
            if (receiver == null && args != null && AtomicNames.Contains(name))
                return BindAtomic(node, name, args.expr());
            if (receiver == null && args != null && name is "nativeCallback" or "releaseCallback")
                return InteropCall(node, name, typeArgs, args.expr());
            if (receiver == null && (index.types.ContainsKey(name) || name == "nativeCast" || Enumeration(name, At(node)) != null))
                throw Fail(node, "Use (Type)expression for explicit casts");
            var requested = name;
            if (receiver == null && !locals.ContainsKey(name.Split('.')[0])) name = index.ExpandName(scopeName, name, At(node), out _);
            bool canonical = requested != name && index.groups.ContainsKey(name);
            var parts = name.Split('.');
            bool inherited = receiver == null && parts.Length > 1 && parts[0] == "base";
            if (inherited && fn.Owner == null) throw Fail(node, "base requires an instance");
            if (!canonical && receiver == null && parts.Length > 1)
            {
                receiver = inherited ? Self : Find(node, parts[0]);
                if (receiver == null && parts.Length >= 3 &&
                    Enumeration(string.Join(".", parts[..^2]), At(node)) is { } enumType &&
                    enumType.Values.TryGetValue(parts[^2], out var ordinal))
                {
                    receiver = new Constant(enumType.Type, ordinal.ToString());
                    name = parts[^1];
                }
                else if (receiver != null)
                {
                    for (int i = 1; i < parts.Length - 1; i++)
                    {
                        receiver = FieldOf(node, receiver, parts[i], inherited);
                        inherited = false;
                    }
                    name = parts[^1];
                }
            }
            if (receiver == null && fn.Owner != null)
            {
                if (name.StartsWith(fn.Owner.Name + ".", StringComparison.Ordinal)) name = Short(name);
                if (fn.Owner.Root.Methods(name).Any() || fn.Owner.Root.Tree().Any(v => index.genericFunctions.ContainsKey(Join(v.Class.Name, name)))) receiver = Self;
            }
            if (receiver == null && outer != null && LexicalClass?.Root.Methods(name).Any() == true)
                receiver = Captured("this");
            if (!inherited && args != null)
            {
                Value? reference = null;
                if (receiver == null && !name.Contains('.') && (locals.ContainsKey(name) || outer != null || fn.Owner?.Root.Fields(name).Any() == true))
                    reference = Find(node, name);
                if (receiver?.Type.Record?.Fields.TryGetValue(name, out var field) == true && field.Type.Signature != null)
                    reference = new NativeMember(receiver, field);
                if (receiver?.Type.Class?.Root.Fields(name).Any() == true) reference = FieldOf(node, receiver, name);
                if (reference?.Type.Signature != null || reference?.Type.Class?.Root.Methods("nativeTarget").Any() == true ||
                    reference?.Type.Class?.Callable != null) return InvokeCallback(node, reference, args.expr().Select(Expr).ToArray());
            }
            var values = supplied ?? CallValues(node, receiver, name, args!.expr());
            if (receiver?.Type == Kind.String) return StringMember(node, receiver, name, values);
            if (index.genericFunctions.Count > 0 || typeArgs != null)
            {
                var generic = GenericCall(node, name, receiver, values, typeArgs, inherited);
                if (generic != null) return generic;
                if (typeArgs != null) throw Fail(node, "Not a generic function " + name);
            }
            if (receiver != null)
            {
                Alias? methodAlias = null;
                if (receiver.Type.Class is { } owner)
                {
                    if (index.aliases.ContainsKey(Join(owner.Name, name)))
                        methodAlias = index.ResolveAlias(Join(owner.Name, name), scopeName, At(node));
                    else if (!owner.Root.Methods(name).Any())
                        index.ExpandName(scopeName, name, At(node), out methodAlias);
                }
                if (methodAlias?.Target is { } memberName)
                {
                    if (!receiver.Type.Class!.Root.Tree().Any(v => v.Class.Name == Parent(memberName)))
                        throw Fail(node, "Method alias requires a compatible receiver");
                    index.Check(memberName, scopeName, At(node));
                    name = Short(memberName);
                }
                if (receiver.Type.Constraint != null) return BooleanCall(node, receiver, name, values);
                if (receiver.Type.Class is not { } cls) throw Fail(node, "Expected class receiver");
                var methods = cls.Root.Methods(name, inherited).ToArray();
                var accessible = methods.Where(m => index.Accessible(index.AccessKey(m.Method), scopeName)).ToArray();
                if (methods.Length > 0 && accessible.Length == 0) throw Fail(node, "Inaccessible method " + name);
                methods = accessible;
                if (methods.Length == 0) throw Fail(node, $"Unknown method {name} on {cls.Name}");
                var chosen = Select(At(node), "method " + name, methods, values);
                index.Check(index.AccessKey(chosen.Method), scopeName, At(node));
                // A freshly constructed receiver has an exact class. A method
                // declared on that class needs no virtual table lookup.
                bool direct = inherited || receiver is Adjust { Qualified: true } ||
                    receiver is Construct && chosen.Path.Parent == null;
                if (direct && chosen.Method.Contract) throw Fail(node, "No direct implementation of " + name);
                if (direct) fn.Calls.Add(chosen.Method);
                else fn.VirtualCalls.Add(chosen.Method);
                var view = chosen.Path.Parent == null ? receiver : new Adjust(receiver, chosen.Path);
                return new Invoke(chosen.Method, Arguments(At(node), chosen.Method, values), view, !direct);
            }
            var target = ResolveCall(node, name, values, canonical);
            if (target.Parameters.Length != values.Length && !(target.Import?.Variadic == true && values.Length > target.Parameters.Length)) throw Fail(node, $"Wrong argument count for {target.Name}");
            fn.Calls.Add(target);
            return new Invoke(target, Arguments(At(node), target, values));
        }

        Value StringMember(ParserRuleContext node, Value receiver, string name, Value[] args)
        {
            Value[] values = [receiver, .. args];
            if (!index.groups.ContainsKey("Strings." + name)) throw Fail(node, "Unknown string member " + name);
            var target = ResolveCall(node, "Strings." + name, values, true);
            if (target.Parameters.Length != values.Length && !(target.Import?.Variadic == true && values.Length > target.Parameters.Length)) throw Fail(node, "Wrong argument count for " + target.Name);
            fn.Calls.Add(target);
            return new Invoke(target, Arguments(At(node), target, values));
        }

        Function ResolveCall(ParserRuleContext node, string name, Value[] args, bool canonical)
        {
            if (canonical)
            {
                index.Check(name, scopeName, At(node));
                if (index.classes.ContainsKey(Parent(name))) throw Fail(node, "Method alias requires an instance");
            }
            string[] names = canonical ? [name] : index.LookupNames(scopeName, name, At(node), k => index.groups.ContainsKey(k) && !index.classes.ContainsKey(Parent(k)));
            if (names.Length == 0) throw Fail(node, "Unknown symbol " + name);
            if (names.Length > 1 && names.Any(n => index.policies[n].Own != Access.Global)) throw Fail(node, "Ambiguous " + name);
            foreach (var candidate in names) index.Check(candidate, scopeName, At(node));
            var functions = names.SelectMany(n => index.groups[n]).Where(f => index.Accessible(index.AccessKey(f), scopeName)).ToArray();
            if (functions.Length == 0) throw Fail(node, "Inaccessible function " + name);
            if (functions.Length == 1) return functions[0];
            return Select(At(node), "function " + name, functions.Select(f => new MethodChoice(null!, f)), args).Method;
        }

        Value Increment(ExprContext node, ExprContext operand, string op, bool post)
        {
            var target = Writable(operand);
            if (target.Type.PointerLike())
                return new Update(target, Offset(node, new Previous(target.Type), Number(1), op == "--"), post);
            if (!Numeric(target.Type)) throw Fail(node, "Expected numeric operand");
            return new Update(target, new Operation(target.Type.Tag, op[..1], new Previous(target.Type),
                new Constant(target.Type, target.Type.Tag is Kind.Float or Kind.Double ? "1.0" : "1")), post);
        }
        internal Constant Literal(LiteralValueContext l)
        {
            var text = l.GetText();
            if (text == "null") return new Constant(Kind.Ptr, text);
            if (text is "true" or "false") return new Constant(Kind.Bool, text);
            if (text.StartsWith('"')) return new Constant(Kind.String, JsonSerializer.Deserialize<string>(text)!);
            if (text.StartsWith('\''))
            {
                string raw = text[1..^1];
                char ch = raw.Length == 1 ? raw[0] : raw == "\\'" ? '\'' : JsonSerializer.Deserialize<string>("\"" + raw + "\"")![0];
                if (ch > 255) throw Fail(l, "Character exceeds byte range");
                return new Constant(Kind.Char, ((int)ch).ToString());
            }
            text = text.Replace("_", "").ToLowerInvariant();
            int radix = text.StartsWith("0x") ? 16 : text.StartsWith("0b") ? 2 : 10;
            bool single = text.EndsWith('f');
            if (radix == 10 && (single || text.EndsWith('d') || text.Contains('.') || text.Contains('e')))
            {
                string digits = text.TrimEnd('f', 'd');
                if (!double.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
                    || !double.IsFinite(n) || single && !float.IsFinite((float)n)
                    || (single ? (float)n : n) == 0 && digits.Split('e')[0].Any(c => c is >= '1' and <= '9'))
                    throw Fail(l, "Invalid floating literal");
                return new Constant(single ? Kind.Float : Kind.Double, $"0x{BitConverter.DoubleToInt64Bits(single ? (float)n : n):X16}");
            }
            bool wide = text.EndsWith('l'), unsigned = text.Contains('u');
            ulong number;
            try { number = Convert.ToUInt64(text[(radix == 10 ? 0 : 2)..].TrimEnd('l','u'), radix); }
            catch (OverflowException) { throw Fail(l, "Integer out of range"); }
            if (!unsigned && number > long.MaxValue) throw Fail(l, "Integer out of range");
            var kind = unsigned ? wide || number > uint.MaxValue ? Kind.Ulong : Kind.Uint
                                : wide || number > int.MaxValue ? Kind.Long : Kind.Int;
            return new Constant(kind, number.ToString(CultureInfo.InvariantCulture));
        }

        Value Expr(ExprContext c) => BindExpression(c) with { Site = At(c) };

        Value BindExpression(ExprContext c, Function? expectedCallback = null)
        {
            switch (c)
            {
                case ReferenceArgContext reference:
                    if (reference.Parent is not ArgumentsContext) throw Fail(reference, "ref is only allowed on a call argument");
                    if (reference.expr() is CastContext) throw Fail(reference, "Cannot pass a cast by ref");
                    var storage = Writable(reference.expr());
                    if (storage is NativeMember { Field.Width: > 0 }) throw Fail(reference,"Cannot pass a bitfield by ref");
                    if (storage is ByteAt || storage.Type.Tag == Kind.Inline) throw Fail(reference, "Expected addressable ref variable");
                    if (storage is Load changed) Invalidate(changed.Slot);
                    return new RefArgument(storage);
                case CastContext cast:
                    return ExplicitCast(cast, index.ResolveType(cast.spec(), scopeName, At(cast)), Expr(cast.expr()));
                case LayoutContext layout: return Measure(layout);
                case AnonymousContext lambda: return Lambda(lambda.lambda());
                case ApplyContext apply: return InvokeCallback(apply, Expr(apply.expr()), apply.arguments().expr().Select(Expr).ToArray());
                case ArrayLiteralContext items: return ArrayItems(items);
                case ArrayNewContext create:
                    var element = index.ResolveAtom(create.atom(), scopeName, At(create));
                    foreach (var dim in create.dimensions()) element = ArrayOf(element, At(create));
                    return new ArrayNew(ArrayOf(element, At(create)).Array!, Require(create, Expr(create.expr()), Kind.Int), []);
                case LiteralContext l: return Literal(l.literalValue());
                case InspectionContext test:
                    var source = Expr(test.expr());
                    var constraint = index.ResolveType(test.spec(), scopeName, At(test));
                    if (source.Type.Tag != Kind.Object || constraint.Tag != Kind.Object) throw Fail(test, "is requires class types");
                    return new Inspect(source, Formula.Of(constraint));
                case VariableContext v:
                    var id = v.GetText();
                    return Find(v, id) ?? (LexicalClass?.Root.Methods(id).Any() == true ? Reference(v, id, outer == null ? Self : Captured("this"), expectedCallback) : Reference(v, id, expected: expectedCallback))
                        ?? throw Fail(v, "Unknown variable " + id);
                case MemberContext m:
                    if (m.arguments() == null && !locals.ContainsKey(m.GetText().Split('.')[0]))
                    {
                        if (Enumeration(m.expr().GetText(), At(m)) is { } enumeration)
                        {
                            int ordinal = index.EnumValue(enumeration,m.ID().GetText(),At(m));
                            return new Constant(enumeration.Type, ordinal.ToString());
                        }
                        index.ExpandName(scopeName, m.GetText(), At(m), out var constant);
                        if (constant?.Raw is { } raw) return new Constant(Kind.String, raw);
                        if (constant?.Literal is { } literal) return literal;
                        if (Reference(m, m.GetText(), expected: expectedCallback) is { } symbol) return symbol;
                    }
                    if (m.expr().GetText() == "base" && fn.Owner != null)
                        return m.arguments() == null ? FieldOf(m, Self, m.ID().GetText(), true) :
                            Call(m, "base." + m.ID().GetText(), m.arguments());
                    var receiver = Expr(m.expr());
                    if (m.arguments() != null) return Call(m, m.ID().GetText(), m.arguments(), receiver);
                    return Lookup(m, receiver, m.ID().GetText(), false) ?? Reference(m, m.ID().GetText(), receiver, expectedCallback) ?? throw Fail(m, "Unknown field " + m.ID().GetText());
                case IndexContext i:
                    var buffer = Expr(i.expr(0));
                    if (buffer.Type.Tag == Kind.Inline)
                        buffer = new NativeCast(Address(i, buffer), Pointer(buffer.Type.Element!.Element, At(i)));
                    if (buffer.Type.Tag == Kind.Pointer) return new Indirect(Offset(i, buffer, Expr(i.expr(1))), buffer.Type.Element!.Element);
                    if (buffer.Type.Array != null) return new Element(buffer, Require(i, Expr(i.expr(1)), Kind.Int));
                    if (buffer.Type.Tag == Kind.Object) return Method(i, buffer, "get", Expr(i.expr(1)));
                    if (buffer.Type != Kind.String) throw Fail(i, "Indexing requires a typed Pointer<T>, array or string");
                    return new ByteAt(buffer, Require(i, Expr(i.expr(1)), Kind.Long));
                case ParenContext p: return Expr(p.expr());
                case InvokeContext i: return Call(i, i.path().GetText(), i.arguments());
                case ConstructContext ctor:
                    var values = ctor.arguments()?.expr().Select(Expr).ToArray() ?? [];
                    var created = index.NamedType(ctor.path(), ctor.typeArgs(), scopeName, At(ctor), values);
                    if (created.Record is { } record)
                    {
                        if (values.Length > 0) throw Fail(ctor, "Native structs have no constructors");
                        var native = new RecordInit(created, []);
                        foreach (var init in ctor.initializer()?.assignment() ?? [])
                        {
                            if (!record.Fields.TryGetValue(init.ID().GetText(), out var field) || native.Items.Any(x => record.Union || x.Index == field.Index))
                                throw Fail(init, "Unknown or duplicate native field");
                            native.Items.Add((field.Index, Expected(init.expr(), field.Type)));
                        }
                        return native;
                    }
                    var cls = created.Class ?? throw Fail(ctor, "Expected class");
                    if (ctor.initializer() != null && !cls.IsStruct) throw Fail(ctor, "Named initialization requires a struct");
                    var instance = ConstructObject(At(ctor), cls, values);
                    var assigned = new HashSet<string>();
                    foreach (var init in ctor.initializer()?.assignment() ?? [])
                    {
                        var name = init.ID().GetText();
                        if (!assigned.Add(name)) throw Fail(init, "Duplicate field initializer " + name);
                        if (FieldOf(init, instance, name) is not Member member) throw Fail(init, "Expected field " + name);
                        instance.Fields.Add(new(member.Field, (member.Receiver as Adjust)?.Path, Expected(init.expr(), member.Type)));
                    }
                    return instance;
                case PostfixContext p: return Increment(p, p.expr(), p.op.Text, true);
                case UnaryContext u when u.op.Text is "++" or "--": return Increment(u, u.expr(), u.op.Text, false);
                case UnaryContext u:
                    var operand = Expr(u.expr());
                    if (u.op.Text == "volatile")
                    {
                        if (operand is not Indirect { Volatile: false } memory || memory.Type.Tag is Kind.Record or Kind.Inline)
                            throw Fail(u, "Expected volatile pointer dereference or indexed native scalar");
                        return memory with { Volatile = true };
                    }
                    if (u.op.Text == "~")
                    {
                        if (operand.Type.Tag is < Kind.Char or > Kind.Nuint) throw Fail(u,"Expected integer operand");
                        var kind = operand.Type.Tag < Kind.Int ? Kind.Int : operand.Type.Tag;
                        var mask = kind.Unsigned() ? kind == Kind.Uint ? uint.MaxValue.ToString() : ulong.MaxValue.ToString() : "-1";
                        return Binary(u,"^",operand,new Constant(kind,mask));
                    }
                    if (u.op.Text == "@") return Address(u, operand);
                    if (u.op.Text == "!") return new Operation(Kind.Bool, "==", Require(u, operand, Kind.Bool), new Constant(Kind.Bool, "false"));
                    if (!Numeric(operand.Type)) throw Fail(u, "Expected numeric operand");
                    return Binary(u, "-", new Constant(Kind.Int, "0"), operand);
                case BinaryContext b:
                    var left = Expr(b.expr(0));
                    var saved = facts;
                    facts = new(saved);
                    if (b.op.Text is "&&" or "||") Narrow(left, b.op.Text == "&&");
                    var right = Expr(b.expr(1));
                    foreach (var slot in saved.Keys.Where(k => !facts.ContainsKey(k)).ToArray()) saved.Remove(slot);
                    facts = saved;
                    return Binary(b, b.ChildCount == 4 ? b.op.Text + b.op.Text : b.op.Text, left, right);
                default: throw Fail(c, "Expected value or method call");
            }
        }

        static bool Formattable(CodeType type) =>
            Numeric(type) || type.Tag is Kind.Bool or Kind.String or Kind.Enum;

        static Value Format(Value source) => source.Type == Kind.String ? source : new FormatValue(source);

        Value Binary(ParserRuleContext node, string op, Value a, Value b)
        {
            if (!index.target.Hosted && (a.Type == Kind.String || b.Type == Kind.String))
                throw Fail(node, "Dynamic string operations are unavailable on " + index.target.Name);
            if (op is "&&" or "||")
                return new Operation(Kind.Bool, op, Require(node, a, Kind.Bool), Require(node, b, Kind.Bool));
            if (a.Type.Tag == Kind.Object && b.Type.Tag == Kind.Object && op is "==" or "!=")
                return new Operation(Kind.Bool, op, a, b);
            if (a.Type.Tag is Kind.Object or Kind.Array) b = Require(node, b, a.Type);
            if (b.Type.Tag is Kind.Object or Kind.Array) a = Require(node, a, b.Type);
            if (a.Type.PointerLike() && op == "-" && b.Type == a.Type)
            {
                var delta = new Operation(Kind.Nint, "-", new NativeCast(a, Kind.Nint), new NativeCast(b, Kind.Nint));
                return new Operation(Kind.Nint, "/", delta, new Constant(Kind.Nint, (a.Type.Element?.Element.Size() ?? 1).ToString()));
            }
            if (a.Type.PointerLike() && op is "+" or "-") return Offset(node, a, b, op == "-");
            if (a.Type.Tag is Kind.Pointer or Kind.NativeFn || b.Type.Tag is Kind.Pointer or Kind.NativeFn)
            {
                if (a.Type == Kind.Ptr) a = Require(node, a, b.Type);
                b = Require(node, b, a.Type);
                if (op is "==" or "!=" or "<" or ">" or "<=" or ">=") return new Operation(Kind.Bool, op, a, b);
                throw Fail(node, "Invalid pointer operands");
            }
            if (a.Type.Record != null || a.Type.Tag == Kind.Inline) throw Fail(node, "Invalid native aggregate operands");
            if (Numeric(a.Type) && Numeric(b.Type))
            {
                var k = (Kind)Math.Max((int)Kind.Int, Math.Max((int)a.Type.Tag, (int)b.Type.Tag));
                if (k is Kind.Uint or Kind.Ulong or Kind.Nuint or Kind.Nint)
                {
                    Value Promote(Value v) => v.Type == k ? v : new ConvertValue(k, v);
                    a = Promote(a); b = Promote(b);
                }
                if (op is "%" or "<<" or ">>" or "&" or "|" or "^" && k >= Kind.Float) throw Fail(node, "Expected integer operands");
                bool comparison = op is "==" or "!=" or "<" or ">" or "<=" or ">=";
                return new Operation(comparison ? Kind.Bool : k, op, Require(node, a, k), Require(node, b, k));
            }
            if (op == "+" && (a.Type == Kind.String || b.Type == Kind.String) &&
                Formattable(a.Type) && Formattable(b.Type))
                return new Operation(Kind.String, op, Format(a), Format(b));
            if (a.Type == b.Type && a.Type != Kind.Void && op is "==" or "!=")
                return new Operation(Kind.Bool, op, a, b);
            throw Fail(node, $"Invalid operands for {op}: {a.Type}, {b.Type}");
        }
    }
}
