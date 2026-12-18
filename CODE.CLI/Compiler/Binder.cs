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
        readonly Dictionary<string, string> objects = [];
        BindingError Fail(ParserRuleContext c, string message) =>
            new(new(new(fn.At.File, c.Start.Line, c.Start.Column + 1), message));

        public void Bind(StatementContext[] statements)
        {
            foreach (var p in fn.Parameters) DeclareSlot(p.Name, p.Type);
            if (!Block(statements, fn.Body) && fn.Result != Kind.Void)
                throw new BindingError(new(fn.At, "Missing return value"));
        }

        Slot DeclareSlot(string name, Kind type)
        {
            var slot = new Slot(fn.Slots.Count, type);
            fn.Slots.Add(slot);
            locals.Add(name, slot);
            return slot;
        }

        string Resolve(ParserRuleContext node, string name, bool type)
        {
            bool Exists(string key) => type ? index.classes.Contains(key) : index.functions.ContainsKey(key);
            for (string scope = Parent(fn.Name); ; scope = Parent(scope))
            {
                var candidate = Join(scope, name);
                if (Exists(candidate)) return candidate;
                if (scope == "") break;
            }
            if (index.globals.TryGetValue((type, name), out var global)) return global;
            var found = index.candidates.GetValueOrDefault((type, name)) ?? [];
            return found.Count switch
            {
                1 => found[0],
                0 => throw Fail(node, $"Unknown symbol {name}"),
                _ => throw Fail(node, $"Ambiguous {name}: {string.Join(", ", found)}")
            };
        }

        static bool Numeric(Kind k) => k is >= Kind.Char and <= Kind.Double;
        Value Require(ParserRuleContext node, Value v, Kind kind)
        {
            if (kind == Kind.Void || v.Type == Kind.Void) throw Fail(node, "Expected a value");
            if (v.Type == kind) return v;
            if (Numeric(v.Type) && Numeric(kind) && v.Type < kind) return new ConvertValue(kind, v);
            throw Fail(node, $"Expected {kind}, got {v.Type}");
        }

        Slot Local(ParserRuleContext c, string name) =>
            locals.GetValueOrDefault(name) ?? throw Fail(c, $"Unknown local {name}");

        ByteAt Address(ParserRuleContext c, string name, ExprContext offset, bool write)
        {
            var slot = Local(c, name);
            if (slot.Type != Kind.Ptr && (write || slot.Type != Kind.String))
                throw Fail(c, "Expected byte pointer or readable string");
            return new(new Load(slot), Require(c, Expr(offset), Kind.Long));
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
                    case LocalContext l:
                        string id = l.ID().GetText(), type = l.path().GetText();
                        if (locals.ContainsKey(id) || objects.ContainsKey(id)) throw Fail(l, $"Duplicate local {id}");
                        names.Add(id);
                        if (type == "var") throw Fail(l, "Use let instead of var for inferred declarations");
                        bool infer = type == "let";
                        var initializer = l.expr();
                        while (initializer is ParenContext paren) initializer = paren.expr();

                        // Stateless class locals carry a resolved receiver type, not a runtime slot.
                        var receiver = initializer switch
                        {
                            ConstructContext ctor when ctor.ID() == null => Resolve(l, ctor.path().GetText(), true),
                            VariableContext variable => objects.GetValueOrDefault(variable.GetText()),
                            _ => null
                        };
                        if (receiver != null)
                        {
                            if (!infer && Resolve(l, type, true) != receiver) throw Fail(l, "Class mismatch");
                            objects.Add(id, receiver);
                            break;
                        }

                        var value = Expr(initializer);
                        if (!infer)
                        {
                            if (!index.types.TryGetValue(type, out var kind)) throw Fail(l, $"Unknown type {type}");
                            value = Require(l, value, kind);
                        }
                        if (value.Type == Kind.Void) throw Fail(l, "Cannot store void");
                        body.Add(new Store(DeclareSlot(id, value.Type), value));
                        break;
                    case AssignContext a:
                        var target = Local(a, a.ID().GetText());
                        if (a.expr().Length == 1)
                            body.Add(new Store(target, Require(a, Expr(a.expr(0)), target.Type)));
                        else body.Add(new StoreByte(Address(a, a.ID().GetText(), a.expr(0), true),
                            Require(a, Expr(a.expr(1)), Kind.Int)));
                        break;
                    case EvaluateContext e:
                        var call = Expr(e.expr());
                        if (call is not Invoke) throw Fail(e, "Expected a function call");
                        body.Add(new Evaluate(call));
                        break;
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
                    case LoopContext w:
                        var loop = new Loop(Require(w, Expr(w.expr()), Kind.Bool), []);
                        body.Add(loop);
                        Block(w.block().statement(), loop.Body);
                        break;
                }
            }
            foreach (var name in names) { locals.Remove(name); objects.Remove(name); }
            return returned;
        }

        Value Call(ExprContext node, string name, ArgumentsContext args, string? receiver = null)
        {
            if (receiver == null && index.types.TryGetValue(name, out var to))
            {
                if (args.expr().Length != 1) throw Fail(node, "Expected one conversion argument");
                var arg = Expr(args.expr(0));
                if (Numeric(arg.Type) && Numeric(to) || arg.Type == Kind.Ptr && to == Kind.String)
                    return arg.Type == to ? arg : new ConvertValue(to, arg);
                throw Fail(node, $"Invalid conversion from {arg.Type} to {to}");
            }
            if (objects.TryGetValue(Parent(name), out var cls))
            {
                receiver = cls;
                name = name[(name.LastIndexOf('.') + 1)..];
            }
            var key = receiver == null ? Resolve(node, name, false) : Join(receiver, name);
            if (!index.functions.TryGetValue(key, out var target)) throw Fail(node, $"Unknown method {key}");
            if (target.Instance && receiver == null && (!fn.Instance || Parent(key) != Parent(fn.Name)))
                throw Fail(node, $"Instance required for {key}");
            if (target.Parameters.Length != args.expr().Length) throw Fail(node, $"Wrong argument count for {key}");
            fn.Calls.Add(target);
            return new Invoke(target, args.expr().Select((a, i) => Require(a, Expr(a), target.Parameters[i].Type)).ToArray());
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
                case VariableContext v: return new Load(Local(v, v.GetText()));
                case IndexContext i: return Address(i, i.ID().GetText(), i.expr(), false);
                case ParenContext p: return Expr(p.expr());
                case InvokeContext i: return Call(i, i.path().GetText(), i.arguments());
                case ConstructContext ctor when ctor.ID() != null:
                    return Call(ctor, ctor.ID().GetText(), ctor.arguments(), Resolve(ctor, ctor.path().GetText(), true));
                case UnaryContext u:
                    var operand = Expr(u.expr());
                    if (u.op.Text == "!") return new Operation(Kind.Bool, "==", Require(u, operand, Kind.Bool), new Constant(Kind.Bool, "false"));
                    if (!Numeric(operand.Type)) throw Fail(u, "Expected numeric operand");
                    return Binary(u, "-", new Constant(Kind.Int, "0"), operand);
                case BinaryContext b: return Binary(b, b.op.Text, Expr(b.expr(0)), Expr(b.expr(1)));
                default: throw Fail(c, "Expected value or method call");
            }
        }

        Value Binary(ExprContext node, string op, Value a, Value b)
        {
            if (Numeric(a.Type) && Numeric(b.Type))
            {
                var k = (Kind)Math.Max((int)Kind.Int, Math.Max((int)a.Type, (int)b.Type));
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
