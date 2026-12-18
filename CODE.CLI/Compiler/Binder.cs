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
            // Allocation zeroes storage. Establish non-null empty strings before any user code.
            foreach (var field in owner.Fields.Where(f => f.Type == Kind.String))
                fn.Body.Add(new Store(new Member(Self, field), new Constant(Kind.String, "")));
            foreach (var field in owner.Fields)
            {
                if (fields[field.Index].expr() is { } expr)
                    fn.Body.Add(new Store(new Member(Self, field), Require(expr, Expr(expr), field.Type)));
            }
        }

        public void Bind(StatementContext[] statements)
        {
            Parameters();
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
        static bool Compatible(Value v, CodeType type) =>
            v.Type == type || Numeric(v.Type) && Numeric(type) && v.Type.Tag < type.Tag ||
            type.Class != null && v is Constant { Data: "null" } && v.Type == Kind.Ptr;

        Value Require(ParserRuleContext node, Value v, CodeType type)
        {
            if (type == Kind.Void || v.Type == Kind.Void) throw Fail(node, "Expected a value");
            if (v.Type == type) return v;
            if (!Compatible(v, type)) throw Fail(node, $"Expected {type}, got {v.Type}");
            return Coerce(v, type);
        }

        public Construct ConstructObject(Location at, ClassDef cls, Value[] args)
        {
            var matches = cls.Constructors.Where(c => c.Parameters.Length == args.Length &&
                c.Parameters.Select((p, i) => Compatible(args[i], p.Type)).All(x => x)).ToArray();
            var exact = matches.Where(c => c.Parameters.Select(p => p.Type).SequenceEqual(args.Select(a => a.Type))).ToArray();
            if (exact.Length == 1) matches = exact;
            if (matches.Length != 1)
                throw new BindingError(new(at, (matches.Length == 0 ? "No matching" : "Ambiguous") + $" constructor for {cls.Name}"));
            var ctor = matches[0];
            fn.Calls.Add(cls.Initialize);
            fn.Calls.Add(ctor);
            return new(cls, ctor, args.Select((a, i) => Coerce(a, ctor.Parameters[i].Type)).ToArray());
        }

        static Value Coerce(Value v, CodeType type) => v.Type == type ? v :
            type.Class != null ? new Constant(type, "null") : new ConvertValue(type.Tag, v);

        Value? Find(string name)
        {
            if (locals.TryGetValue(name, out var slot)) return new Load(slot);
            var field = fn.Owner?.Fields.Find(f => f.Name == name);
            return field == null ? null : new Member(Self, field);
        }

        Member FieldOf(ParserRuleContext node, Value receiver, string name)
        {
            var field = receiver.Type.Class?.Fields.Find(f => f.Name == name);
            return field == null ? throw Fail(node, $"Unknown field {name} on {receiver.Type}") : new(receiver, field);
        }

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
                    if (id == "this" || locals.ContainsKey(id)) throw Fail(l, $"Duplicate local {id}");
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
            if (receiver == null && parts.Length > 1 && Find(parts[0]) is { } root)
            {
                receiver = root;
                for (int i = 1; i < parts.Length - 1; i++) receiver = FieldOf(node, receiver, parts[i]);
                name = parts[^1];
            }
            Function target;
            if (receiver != null)
                target = receiver.Type.Class?.Methods.GetValueOrDefault(name) ?? throw Fail(node, $"Unknown method {name} on {receiver.Type}");
            else
            {
                target = ResolveCall(node, name);
                if (target.Owner != null)
                {
                    if (target.Owner != fn.Owner) throw Fail(node, $"Instance required for {target.Name}");
                    receiver = Self;
                }
            }
            if (target.Parameters.Length != args.expr().Length) throw Fail(node, $"Wrong argument count for {target.Name}");
            fn.Calls.Add(target);
            return new Invoke(target, args.expr().Select((a, i) => Require(a, Expr(a), target.Parameters[i].Type)).ToArray(), receiver);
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
                case VariableContext v: return Find(v.GetText()) ?? throw Fail(v, $"Unknown variable {v.GetText()}");
                case MemberContext m:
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
