using System.Globalization;
using System.Text.Json;
using Antlr4.Runtime;
using static CODE.Compiler.CodeParser;

namespace CODE.Compiler;

public sealed partial class Compilation
{
    sealed class Binder(Compilation index, Function fn)
    {
        readonly Dictionary<string, Slot> locals = [];
        int loopDepth;
        Location At(ParserRuleContext c) => new(fn.At.File, c.Start.Line, c.Start.Column + 1);
        BindingError Fail(ParserRuleContext c, string message) => new(new(At(c), message));
        ClassDef Class(PathContext p) => index.ResolveClass(Parent(fn.Name), p.GetText(), At(p));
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
                    fn.Body.Add(new Store(new Member(Self, field), Require(expr, Expr(expr), field.Type)));
            }
        }

        public void Bind(StatementContext[] statements)
        {
            Parameters();
            if (index.chains.TryGetValue(fn, out var chain)) Chain(fn.Owner!, chain);
            if (!Block(statements, fn.Body) && fn.Result != Kind.Void)
                throw new BindingError(new(fn.At, "Missing return value"));
        }

        Slot DeclareSlot(string name, CodeType type)
        {
            var slot = new Slot(fn.Slots.Count, type);
            fn.Slots.Add(slot);
            locals.Add(name, slot);
            return slot;
        }

        static bool Numeric(CodeType type) => type.Tag is >= Kind.Char and <= Kind.Double;
        static int Rank(Value value, CodeType expected)
        {
            if (value.Type == expected) return 0;
            if (Numeric(value.Type) && Numeric(expected) && value.Type.Tag < expected.Tag)
                return (int)expected.Tag - (int)value.Type.Tag;
            if (expected.Class != null)
            {
                if (value is Constant { Data: "null" } && value.Type == Kind.Ptr) return 1;
                if (value.Type.Class?.Root.Tree().Any(v => v.Class == expected.Class) == true) return 1;
            }
            return -1;
        }

        static BindingError Ambiguous(Location at, string name, IEnumerable<string> paths) =>
            new(new(at, $"Ambiguous {name}: {string.Join(", ", paths)}. Qualify a branch with a superclass alias."));

        static Value Coerce(Location at, Value v, CodeType type)
        {
            if (type == Kind.Void || v.Type == Kind.Void) throw new BindingError(new(at, "Expected a value"));
            if (v.Type == type) return v;
            if (Rank(v, type) < 0) throw new BindingError(new(at, $"Expected {type}, got {v.Type}"));
            if (type.Class == null) return new ConvertValue(type.Tag, v);
            if (v.Type.Class == null) return new Constant(type, "null");
            var paths = v.Type.Class.Root.Tree().Where(p => p.Class == type.Class).ToArray();
            if (paths.Length != 1) throw Ambiguous(at, "conversion to " + type, paths.Select(p => p.Label));
            return new Adjust(v, paths[0]);
        }

        Value Require(ParserRuleContext node, Value v, CodeType type) => Coerce(At(node), v, type);

        static MethodChoice Select(Location at, string name, IEnumerable<MethodChoice> options, Value[] args)
        {
            var applicable = options.Where(o => o.Method.Parameters.Length == args.Length)
                .Select(o => (Choice: o, Ranks: o.Method.Parameters.Select((p, i) => Rank(args[i], p.Type)).ToArray()))
                .Where(c => c.Ranks.All(r => r >= 0)).ToArray();
            bool Better(int[] a, int[] b) => a.Zip(b).All(p => p.First <= p.Second) && !a.SequenceEqual(b);
            var best = applicable.Where(c => !applicable.Any(o => Better(o.Ranks, c.Ranks))).ToArray();
            if (best.Length == 0) throw new BindingError(new(at, "No matching " + name));
            if (best.Length > 1) throw Ambiguous(at, name, best.Select(o => o.Choice.Path.Label + "." + o.Choice.Method.Signature));
            return best[0].Choice;
        }

        static Value[] Arguments(Location at, Function target, Value[] args) =>
            args.Select((v, i) => Coerce(at, v, target.Parameters[i].Type)).ToArray();

        Function Constructor(Location at, ClassDef cls, Value[] args)
        {
            var target = Select(at, "constructor for " + cls.Name, cls.Constructors.Select(c => new MethodChoice(cls.Root, c)), args).Method;
            fn.Calls.Add(target);
            return target;
        }

        public Construct ConstructObject(Location at, ClassDef cls, Value[] args)
        {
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
                var paths = owner.Root.Children.Where(c => c.Edge!.Alias == name || c.Class.Name == name ||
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
            if (locals.TryGetValue(name, out var slot)) return new Load(slot);
            return fn.Owner == null ? null : Lookup(node, Self, name, false);
        }

        Value? Lookup(ParserRuleContext node, Value receiver, string name, bool inherited)
        {
            if (receiver.Type.Class is not { } cls) return null;
            var paths = cls.Root.Fields(name, inherited).ToArray();
            var aliases = cls.Root.Children.Where(p => p.Edge!.Alias == name).ToArray();
            if (paths.Length + aliases.Length > 1)
                throw Ambiguous(At(node), name, paths.Concat(aliases).Select(p => p.Label));
            if (aliases.Length == 1) return new Adjust(receiver, aliases[0], true);
            if (paths.Length == 0) return null;
            var path = paths[0];
            var field = path.Class.Fields.Single(f => f.Name == name);
            return new Member(path.Parent == null ? receiver : new Adjust(receiver, path), field);
        }

        Value FieldOf(ParserRuleContext node, Value receiver, string name, bool inherited = false) =>
            Lookup(node, receiver, name, inherited) ?? throw Fail(node, $"Unknown field {name} on {receiver.Type}");

        Place Writable(ExprContext node)
        {
            var value = Expr(node);
            if (value is Load l && fn.Owner != null && l.Slot.Id == 0) throw Fail(node, "Cannot assign this");
            if (value is ByteAt b && b.Buffer.Type == Kind.String) throw Fail(node, "Strings are immutable");
            return value as Place ?? throw Fail(node, "Expected writable variable or field");
        }

        void Simple(SimpleContext s, List<Step> body, List<string> names)
        {
            switch (s)
            {
                case LocalContext l:
                    string id = l.ID().GetText(), type = l.path().GetText();
                    if (id is "this" or "base" || locals.ContainsKey(id)) throw Fail(l, $"Duplicate local {id}");
                    if (type == "var") throw Fail(l, "Use let instead of var for inferred declarations");
                    var value = Expr(l.expr());
                    if (type != "let")
                    {
                        CodeType declared = index.types.TryGetValue(type, out var kind) ? kind : Class(l.path()).Type;
                        value = Require(l, value, declared);
                    }
                    if (value.Type == Kind.Void) throw Fail(l, "Cannot store void");
                    names.Add(id);
                    body.Add(new Declare(DeclareSlot(id, value.Type), value));
                    break;
                case AssignContext a:
                    var target = Writable(a.expr(0));
                    var rhs = Expr(a.expr(1));
                    if (a.op.Text != "=")
                    {
                        rhs = Binary(a, a.op.Text[..1], new Previous(target.Type), rhs);
                        body.Add(new Evaluate(new Update(target, Require(a, rhs, target.Type), false)));
                    }
                    else body.Add(new Store(target, Require(a, rhs, target.Type)));
                    break;
                case EvaluateContext e:
                    var call = Expr(e.expr());
                    if (call is not (Invoke or Update or Construct)) throw Fail(e, "Expected a call or update");
                    body.Add(new Evaluate(call));
                    break;
            }
        }

        Loop BindLoop(ExprContext? test, BlockContext block, bool post = false)
        {
            Value condition = test == null ? new Constant(Kind.Bool, "true") : Require(test, Expr(test), Kind.Bool);
            var loop = new Loop(condition, [], [], post);
            loopDepth++;
            Block(block.statement(), loop.Body);
            loopDepth--;
            return loop;
        }

        bool Block(StatementContext[] statements, List<Step> body)
        {
            var names = new List<string>();
            bool returned = false;
            foreach (var s in statements)
            {
                if (returned) throw Fail(s, "Unreachable statement");
                switch (s)
                {
                    case BasicContext basic: Simple(basic.simple(), body, names); break;
                    case RetContext r:
                        if ((r.expr() == null) != (fn.Result == Kind.Void)) throw Fail(r, "Return type mismatch");
                        body.Add(new Return(r.expr() == null ? null : Require(r, Expr(r.expr()), fn.Result)));
                        returned = true;
                        break;
                    case ConditionContext b:
                        var branch = new Branch(Require(b, Expr(b.expr()), Kind.Bool), [], []);
                        body.Add(branch);
                        bool yes = Block(b.block(0).statement(), branch.Yes);
                        bool no = b.block().Length == 2 && Block(b.block(1).statement(), branch.No);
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
            return returned;
        }

        Value Call(ExprContext node, string name, ArgumentsContext args, Value? receiver = null)
        {
            if (receiver == null && index.types.TryGetValue(name, out var to))
            {
                if (args.expr().Length != 1) throw Fail(node, "Expected one conversion argument");
                var arg = Expr(args.expr(0));
                if (Numeric(arg.Type) && Numeric(to) || arg.Type == Kind.Ptr && to == Kind.String)
                    return arg.Type == to ? arg : new ConvertValue(to, arg);
                throw Fail(node, $"Invalid conversion from {arg.Type} to {to}");
            }
            var parts = name.Split('.');
            bool inherited = receiver == null && parts.Length > 1 && parts[0] == "base";
            if (inherited && fn.Owner == null) throw Fail(node, "base requires an instance");
            if (receiver == null && parts.Length > 1)
            {
                receiver = inherited ? Self : Find(node, parts[0]);
                if (receiver != null)
                {
                    for (int i = 1; i < parts.Length - 1; i++)
                    {
                        receiver = FieldOf(node, receiver, parts[i], inherited);
                        inherited = false;
                    }
                    name = parts[^1];
                }
            }
            if (receiver == null && fn.Owner != null && fn.Owner.Root.Methods(name).Any()) receiver = Self;
            var values = args.expr().Select(Expr).ToArray();
            if (receiver != null)
            {
                if (receiver.Type.Class is not { } cls) throw Fail(node, "Expected class receiver");
                var methods = cls.Root.Methods(name, inherited).ToArray();
                if (methods.Length == 0) throw Fail(node, $"Unknown method {name} on {cls.Name}");
                var chosen = Select(At(node), "method " + name, methods, values);
                bool direct = inherited || receiver is Adjust { Qualified: true };
                if (direct && chosen.Method.Contract) throw Fail(node, "No direct implementation of " + name);
                if (direct) fn.Calls.Add(chosen.Method);
                else fn.VirtualCalls.Add(chosen.Method);
                var view = chosen.Path.Parent == null ? receiver : new Adjust(receiver, chosen.Path);
                return new Invoke(chosen.Method, Arguments(At(node), chosen.Method, values), view, !direct);
            }
            var target = ResolveCall(node, name);
            if (target.Parameters.Length != values.Length) throw Fail(node, $"Wrong argument count for {target.Name}");
            fn.Calls.Add(target);
            return new Invoke(target, Arguments(At(node), target, values));
        }

        Function ResolveCall(ParserRuleContext node, string name)
        {
            for (string scope = Parent(fn.Name); ; scope = Parent(scope))
            {
                if (index.functions.TryGetValue(Join(scope, name), out var f)) return f;
                if (scope == "") break;
            }
            if (index.globals.TryGetValue((false, name), out var global)) return index.functions[global];
            var found = index.candidates.GetValueOrDefault((false, name)) ?? [];
            return found.Count switch
            {
                1 => index.functions[found[0]],
                0 => throw Fail(node, $"Unknown symbol {name}"),
                _ => throw Fail(node, $"Ambiguous {name}: {string.Join(", ", found)}")
            };
        }

        Value Increment(ExprContext node, ExprContext operand, string op, bool post)
        {
            var target = Writable(operand);
            if (!Numeric(target.Type)) throw Fail(node, "Expected numeric operand");
            return new Update(target, new Operation(target.Type.Tag, op[..1], new Previous(target.Type),
                new Constant(target.Type, target.Type.Tag is Kind.Float or Kind.Double ? "1.0" : "1")), post);
        }
        Value Expr(ExprContext c)
        {
            switch (c)
            {
                case LiteralContext l:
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
                    bool single = text[^1] is 'f' or 'F';
                    if (single || text.Contains('.'))
                    {
                        if (!double.TryParse(text.TrimEnd('f', 'F'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n)
                            || !double.IsFinite(n) || single && !float.IsFinite((float)n)) throw Fail(l, "Invalid floating literal");
                        return new Constant(single ? Kind.Float : Kind.Double, $"0x{BitConverter.DoubleToInt64Bits(single ? (float)n : n):X16}");
                    }
                    if (!long.TryParse(text.TrimEnd('L'), out var number)) throw Fail(l, "Integer out of range");
                    return new Constant(text.EndsWith('L') || number > int.MaxValue ? Kind.Long : Kind.Int, number.ToString());
                case VariableContext v: return Find(v, v.GetText()) ?? throw Fail(v, $"Unknown variable {v.GetText()}");
                case MemberContext m:
                    if (m.expr().GetText() == "base" && fn.Owner != null)
                        return m.arguments() == null ? FieldOf(m, Self, m.ID().GetText(), true) :
                            Call(m, "base." + m.ID().GetText(), m.arguments());
                    var receiver = Expr(m.expr());
                    return m.arguments() == null ? FieldOf(m, receiver, m.ID().GetText()) : Call(m, m.ID().GetText(), m.arguments(), receiver);
                case IndexContext i:
                    var buffer = Expr(i.expr(0));
                    if (buffer.Type != Kind.Ptr && buffer.Type != Kind.String) throw Fail(i, "Expected pointer or string");
                    return new ByteAt(buffer, Require(i, Expr(i.expr(1)), Kind.Long));
                case ParenContext p: return Expr(p.expr());
                case InvokeContext i: return Call(i, i.path().GetText(), i.arguments());
                case ConstructContext ctor:
                    return ConstructObject(At(ctor), Class(ctor.path()), ctor.arguments().expr().Select(Expr).ToArray());
                case PostfixContext p: return Increment(p, p.expr(), p.op.Text, true);
                case UnaryContext u when u.op.Text is "++" or "--": return Increment(u, u.expr(), u.op.Text, false);
                case UnaryContext u:
                    var operand = Expr(u.expr());
                    if (u.op.Text == "!") return new Operation(Kind.Bool, "==", Require(u, operand, Kind.Bool), new Constant(Kind.Bool, "false"));
                    if (!Numeric(operand.Type)) throw Fail(u, "Expected numeric operand");
                    return Binary(u, "-", new Constant(Kind.Int, "0"), operand);
                case BinaryContext b: return Binary(b, b.op.Text, Expr(b.expr(0)), Expr(b.expr(1)));
                default: throw Fail(c, "Expected value or method call");
            }
        }

        Value Binary(ParserRuleContext node, string op, Value a, Value b)
        {
            if (op is "&&" or "||")
                return new Operation(Kind.Bool, op, Require(node, a, Kind.Bool), Require(node, b, Kind.Bool));
            if (a.Type.Class != null && b.Type.Class != null && op is "==" or "!=")
                return new Operation(Kind.Bool, op, a, b);
            if (a.Type.Class != null) b = Require(node, b, a.Type);
            if (b.Type.Class != null) a = Require(node, a, b.Type);
            if (Numeric(a.Type) && Numeric(b.Type))
            {
                var k = (Kind)Math.Max((int)Kind.Int, Math.Max((int)a.Type.Tag, (int)b.Type.Tag));
                if (op == "%" && k >= Kind.Float) throw Fail(node, "Expected integer operands");
                bool comparison = op is "==" or "!=" or "<" or ">" or "<=" or ">=";
                return new Operation(comparison ? Kind.Bool : k, op, Require(node, a, k), Require(node, b, k));
            }
            if (a.Type == Kind.String && b.Type == Kind.String && op == "+") return new Operation(Kind.String, op, a, b);
            if (a.Type == b.Type && a.Type != Kind.Void && op is "==" or "!=")
                return new Operation(Kind.Bool, op, a, b);
            throw Fail(node, $"Invalid operands for {op}: {a.Type}, {b.Type}");
        }
    }
}
