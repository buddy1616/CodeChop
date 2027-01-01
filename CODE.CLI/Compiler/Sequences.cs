using Antlr4.Runtime;
using static CODE.Compiler.CodeParser;

namespace CODE.Compiler;

public sealed partial class Compilation
{
    readonly Dictionary<string, EnumDef> enums = [];
    readonly Dictionary<(EnumDef Enum, string Name), Func<long>> enumInitializers = [];
    readonly HashSet<(EnumDef, string)> pendingEnums = [];

    void DeclareEnum(DeclContext d, string scope)
    {
        var name = Join(scope, d.ID().GetText());
        Register(name, d.access());
        var enumeration = new EnumDef(name, []);
        enums.TryAdd(name, enumeration);
        string? previous = null;
        foreach (var item in d.enumItem())
        {
            var id = item.ID().GetText();
            var location = At(item);
            var before = previous;
            long Initialize()
            {
                if (item.expr() is not { } expr) return before == null ? 0 : 1L + EnumValue(enumeration,before,location);
                var value = EvaluateConstant(expr,scope,location);
                if (!IntegralConstant(value,out long n)) throw Problem(location,"Expected integer enum value");
                return n;
            }
            if (!enumInitializers.TryAdd((enumeration,id),Initialize)) Error(item,"Duplicate enum member");
            previous = id;
        }
    }

    int EnumValue(EnumDef type, string name, Location at)
    {
        if (type.Values.TryGetValue(name,out int value)) return value;
        var key = (type,name);
        if (!enumInitializers.TryGetValue(key,out var initialize)) throw Problem(at,"Unknown enum member " + name);
        if (!pendingEnums.Add(key)) throw Problem(at,"Circular enum value " + name);
        try
        {
            long n = initialize();
            if (n < int.MinValue || n > int.MaxValue) throw Problem(at,"Enum value outside int range");
            return type.Values[name] = (int)n;
        }
        finally { pendingEnums.Remove(key); }
    }

    sealed partial class Binder
    {
        EnumDef? Enumeration(string name, Location at)
        {
            name = index.ExpandName(scopeName, name, at, out var alias);
            if (alias?.Type?.Enum is { } e) return e;
            var found = index.LookupNames(scopeName, name, at, index.enums.ContainsKey);
            if (found.Length > 1) throw Problem(at, "Ambiguous enum " + name);
            return found.Length == 1 ? index.enums[found[0]] : null;
        }

        static Constant Number(int n) => new(Kind.Int, n.ToString());
        Slot Temporary(CodeType t)
        {
            var slot = new Slot(fn.Slots.Count, t);
            fn.Slots.Add(slot);
            return slot;
        }
        Value Expected(ExprContext e, CodeType type)
        {
            if (StaticAddress(e, type) is { } address) return address;
            if (e is ArrayLiteralContext items && type.Array != null) return ArrayItems(items, type.Array);
            if (type.Tag is Kind.Char or Kind.Byte or Kind.Sbyte or Kind.Short or Kind.Ushort or Kind.Uint or Kind.Ulong or Kind.Nint or Kind.Nuint &&
                e is LiteralContext or UnaryContext)
            {
                var literal = e.GetText();
                int bits = type.Size() * 8;
                if (type.Tag.Unsigned() && ulong.TryParse(literal, out var raw) && (bits == 64 || raw < (1UL << bits)))
                    return new Constant(type, raw.ToString());
                if (!type.Tag.Unsigned() && long.TryParse(literal, out var signed) &&
                    (bits == 64 || signed >= -(1L << (bits - 1)) && signed < (1L << (bits - 1))))
                    return new Constant(type, signed.ToString());
            }
            if (type.Class?.Callable is { } callback)
                return Require(e, BindExpression(e, callback) with { Site = At(e) }, type);
            return Require(e, Expr(e), type);
        }
        Value ArrayItems(ArrayLiteralContext node, ArrayDef? expected = null)
        {
            var items = node.expr().Select(e => expected == null ? Expr(e) : Expected(e, expected.Element)).ToArray();
            if (items.Any(Borrowed)) throw Fail(node, "Cannot store a borrowed address in an array");
            if (expected == null)
            {
                var candidates = items.Select(v => v.Type).Distinct().Where(t => t != Kind.Void && items.All(v => Rank(v, t) >= 0)).ToArray();
                if (candidates.Length != 1) throw Fail(node, "Cannot infer array element type");
                expected = new(candidates[0]);
                items = items.Select(v => Coerce(At(node), v, expected.Element)).ToArray();
            }
            return new ArrayNew(expected, Number(items.Length), items) { Site = At(node) };
        }

        Value[] CallValues(ParserRuleContext node, Value? receiver, string name, ExprContext[] expressions)
        {
            if (!expressions.Any(e => e is ArrayLiteralContext or MemberContext or VariableContext)) return expressions.Select(Expr).ToArray();
            IEnumerable<Function> options = receiver?.Type.Class is { } cls ?
                cls.Root.Methods(name).Select(m => m.Method) :
                index.LookupNames(scopeName, name, At(node), k => index.groups.ContainsKey(k) && !index.classes.ContainsKey(Parent(k)))
                    .SelectMany(k => index.groups[k]);
            var matching = options.Where(f => f.Parameters.Length == expressions.Length && index.Accessible(index.AccessKey(f), scopeName)).ToArray();
            if (matching.Length != 1) return expressions.Select(Expr).ToArray();
            return expressions.Select((e, i) =>
            {
                var type = matching[0].Parameters[i].Type;
                if (e is ArrayLiteralContext items && type.Array is { } array) return ArrayItems(items, array);
                return type.Class?.Callable != null ? Expected(e, type) : Expr(e);
            }).ToArray();
        }

        Value Method(ParserRuleContext node, Value receiver, string name, params Value[] args) =>
            Call(node, name, null, receiver, args) with { Site = At(node) };

        Scope ForEach(EachContext node)
        {
            var name = node.ID().GetText();
            if (node.spec()?.GetText() == "let") throw Fail(node, "Omit let in foreach declarations");
            var field = fn.Owner?.Root.Fields(name).Any(p => index.Accessible(Join(p.Class.Name, name), scopeName)) == true;
            if (name is "this" or "base" || locals.ContainsKey(name) || field ||
                fn.Owner?.Bases.Any(b => b.Alias == name) == true || index.aliases.ContainsKey(Join(scopeName, name)))
                throw Fail(node, "Duplicate iteration variable " + name);
            var source = Expr(node.expr());
            facts.Clear();
            var scope = new Scope([]);
            var array = source.Type.Array != null;
            var iterator = array ? source : Method(node, source, "iterator");
            if (iterator.Type == Kind.Void) throw Fail(node, "Expected iterator object");
            var holder = Temporary(iterator.Type);
            scope.Steps.Add(new Declare(holder, iterator));
            var read = new Load(holder);
            Loop loop;
            Value current;
            if (array)
            {
                var counter = Temporary(Kind.Int);
                scope.Steps.Add(new Declare(counter, Number(0)));
                var i = new Load(counter);
                loop = new(new Operation(Kind.Bool, "<", i, new ArrayLength(read) { Site = At(node.expr()) }), [], [new Store(i, new Operation(Kind.Int, "+", i, Number(1)))], false);
                current = new Element(read, i) { Site = At(node.expr()) };
            }
            else
            {
                loop = new(Require(node, Method(node, read, "moveNext"), Kind.Bool), [], [], false);
                current = Method(node, read, "current");
            }
            if (current.Type == Kind.Void) throw Fail(node, "Expected iteration value");
            if (node.spec() != null) current = Require(node, current, index.ResolveType(node.spec(), scopeName, At(node)));
            loop.Body.Add(new Declare(DeclareSlot(name, current.Type), current));
            loopDepth++;
            Block(node.block().statement(), loop.Body);
            loopDepth--;
            locals.Remove(name);
            facts.Clear();
            scope.Steps.Add(loop);
            return scope;
        }

        Scope Switch(SelectionContext node, out bool returns)
        {
            var value = Expr(node.expr());
            if (value.Type.Tag is not (Kind.Int or Kind.Long or Kind.String or Kind.Enum)) throw Fail(node, "Invalid switch type");
            var slot = Temporary(value.Type);
            var scope = new Scope([new Declare(slot, value)]);
            var tail = scope.Steps;
            var seen = new HashSet<string>();
            var pending = new List<ExprContext>();
            List<Step>? fallback = null;
            returns = true;
            foreach (var arm in node.arm())
            {
                pending.AddRange(arm.expr());
                var statements = arm.statement();
                if (statements.Length == 0 && arm.expr().Length != 0 && arm != node.arm().Last()) continue;
                if (statements.LastOrDefault() is TransferContext { op.Text: "break" }) statements = statements[..^1];
                var body = new List<Step>();
                facts.Clear();
                returns &= Block(statements, body);
                if (arm.expr().Length == 0)
                {
                    if (fallback != null) throw Fail(arm, "Duplicate default");
                    fallback = body;
                }
                Value? test = null;
                foreach (var expr in pending)
                {
                    var label = ConstantExpression(expr);
                    if (!seen.Add(label.Data)) throw Fail(expr, "Duplicate case " + label.Data);
                    var match = Binary(expr, "==", new Load(slot), Require(expr, label, value.Type));
                    test = test == null ? match : new Operation(Kind.Bool, "||", test, match);
                }
                if (test != null)
                {
                    var branch = new Branch(test, body, []);
                    tail.Add(branch);
                    tail = branch.No;
                }
                pending.Clear();
            }
            if (fallback != null) tail.AddRange(fallback);
            else returns = false;
            facts.Clear();
            return scope;
        }
    }
}
