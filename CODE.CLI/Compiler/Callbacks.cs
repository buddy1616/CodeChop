using Antlr4.Runtime;
using static CODE.Compiler.CodeParser;
namespace CODE.Compiler;

public sealed partial class Compilation
{
    // A function signature is an internal single-method contract. Its native
    // subobject ABI gives closures the same lifetime and dispatch as classes.
    readonly Dictionary<string, ClassDef> signaturesByType = [];
    ClassDef Synthetic(string prefix, Location at)
    {
        var cls = new ClassDef("$" + prefix + serial++, at);
        cls.Root = new View(cls);
        classes.Add(cls.Name, cls);
        return cls;
    }

    ClassDef Callback(CodeType[] inputs, CodeType result, Location at)
    {
        if (inputs.Any(t => t.Referent == Kind.Void)) throw Problem(at, "Void callback parameter");
        var key = "(" + Key(inputs) + ")->" + result;
        if (signaturesByType.TryGetValue(key, out var existing)) return existing;
        var cls = Modular ? new ClassDef("$signature" + Modules.Hash(key)[..24], at) : Synthetic("signature", at);
        if (Modular)
        {
            cls.Root = new View(cls);
            classes.Add(cls.Name, cls);
        }
        var parameters = inputs.Select((t, i) => new Parameter("arg" + i, t)).ToArray();
        cls.Callable = new Function(cls.Name + ".$call", at, result, parameters, null, cls) { Contract = true, Slot = 1 };
        cls.Methods.Add(cls.Callable);
        signaturesByType.Add(key, cls);
        return cls;
    }
    CodeType CallbackType(CallbackContext node, string scope, Location at)
    {
        var types = node.callbackParam().Select(p => ResolveType(p.spec(), scope, at).ByRef(p.modifier != null)).Append(ResolveType(node.spec(), scope, at)).ToArray();
        return Callback(types[..^1], types[^1], at).Type;
    }

    sealed partial class Binder
    {
        Binder? outer;
        bool inferReturn;
        readonly List<FieldInit> captures = [];
        ClassDef? LexicalClass => outer == null ? fn.Owner : outer.LexicalClass;
        Value Capture(string name, Value source)
        {
            var owner = fn.Owner!;
            var field = owner.Fields.Find(f => f.Name == name);
            if (field == null)
            {
                field = new(owner, owner.Fields.Count, name, source.Type);
                owner.Fields.Add(field);
                captures.Add(new(field, null, source));
            }
            return new Member(Self, field);
        }

        // All closures over the same variable share one mutable heap cell.
        Value? CellFor(string name)
        {
            if (locals.TryGetValue(name, out var slot))
            {
                if (slot.IsRef) throw Problem(fn.At, "Cannot capture ref parameter " + name);
                if (slot.AddressTaken || slot.BorrowsFrame) throw Problem(fn.At, "Cannot capture address-taken storage");
                if (slot.Box == null)
                {
                    var box = index.Synthetic("cell", fn.At);
                    slot.Box = new(box, 0, "value", slot.Type);
                    box.Fields.Add(slot.Box);
                    fn.Allocations.Add(box);
                }
                return new Cell(slot);
            }
            if (outer?.CellFor(name) is { } cell) return Capture(name, cell);
            return null;
        }
        Value? Captured(string name)
        {
            if (outer?.CellFor(name) is not { } source) return null;
            return new Member(Capture(name, source), source.Type.Class!.Fields[0]);
        }

        Value MakeClosure(Function method, List<FieldInit> fields)
        {
            var cls = method.Owner!;
            var signature = index.Callback(method.Parameters.Select(p => p.Type).ToArray(), method.Result, method.At);
            cls.Bases.Add(new(signature, null, 0));
            cls.Methods.Add(method);
            cls.Root = new View(cls);
            method.Slot = 1;
            index.BuildHierarchies();
            fn.Allocations.Add(cls);
            return new Adjust(new Closure(cls, fields), cls.Root.Children[0]);
        }

        Value Lambda(LambdaContext node)
        {
            var parameters = node.param().Select(p => new Parameter(p.ID().GetText(), index.ResolveType(p.spec(), scopeName, At(p)).ByRef(p.modifier != null))).ToArray();
            if (parameters.Any(p => p.Type.Referent == Kind.Void || p.Name is "this" or "base") || parameters.DistinctBy(p => p.Name).Count() != parameters.Length)
                throw Fail(node, "Invalid lambda parameters");
            var cls = index.Synthetic("lambda", At(node));
            var method = new Function(cls.Name + ".$call", At(node), Kind.Void, parameters, null, cls);
            var child = new Binder(index, method) { outer = this, scopeName = scopeName, inferReturn = true };
            child.Temporary(cls.Type);
            foreach (var p in parameters) child.DeclareSlot(p.Name, p.Type);
            if (node.expr() is { } expr)
            {
                var value = child.Expr(expr);
                method.Result = value.Type;
                method.Body.Add(value.Type == Kind.Void ? new Evaluate(value) : new Return(child.Returnable(node, value)));
            }
            else if (!child.Block(node.block().statement(), method.Body) && method.Result != Kind.Void)
                throw Fail(node, "Missing lambda return");
            return MakeClosure(method, child.captures);
        }

        Value? Reference(ParserRuleContext node, string name, Value? receiver = null, Function? expected = null)
        {
            bool Matches(Function candidate) => expected == null ||
                (candidate.Result == expected.Result && candidate.Parameters.Select(p => p.Type)
                    .SequenceEqual(expected.Parameters.Select(p => p.Type)));
            Function target;
            if (receiver?.Type.Class is { } owner)
            {
                var choices = owner.Root.Methods(name).Where(m => index.Accessible(index.AccessKey(m.Method), scopeName)).ToArray();
                if (choices.Length == 0) return null;
                if (choices.Length > 1) choices = choices.Where(m => Matches(m.Method)).ToArray();
                if (choices.Length != 1) throw Fail(node, "Ambiguous method reference " + name);
                target = choices[0].Method;
                if (choices[0].Path.Parent != null) receiver = new Adjust(receiver, choices[0].Path);
            }
            else
            {
                if (receiver != null) return null;
                name = index.ExpandName(scopeName, name, At(node), out _);
                var keys = index.LookupNames(scopeName, name, At(node), k => index.groups.ContainsKey(k) && !index.classes.ContainsKey(Parent(k)));
                var choices = keys.SelectMany(k => index.groups[k]).Where(f => index.Accessible(index.AccessKey(f), scopeName)).ToArray();
                if (choices.Length == 0) return null;
                if (choices.Length > 1) choices = choices.Where(Matches).ToArray();
                if (choices.Length != 1) throw Fail(node, "Ambiguous function reference " + name);
                target = choices[0];
            }
            if (!index.target.Hosted) throw Fail(node, "Managed function references require a hosted runtime");
            var cls = index.Synthetic("reference", At(node));
            var method = new Function(cls.Name + ".$call", At(node), target.Result, target.Parameters, null, cls);
            var child = new Binder(index, method);
            child.Temporary(cls.Type);
            var parameters = target.Parameters.Select(p =>
            {
                var local = new Load(child.Temporary(p.Type));
                return p.Type.Tag == Kind.Ref ? (Value)new RefArgument(local) : local;
            }).ToArray();
            var bound = receiver == null ? null : child.Capture("receiver", receiver);
            bool dispatch = bound != null && receiver is not Adjust { Qualified: true };
            if (dispatch) method.VirtualCalls.Add(target);
            else method.Calls.Add(target);
            var call = new Invoke(target, parameters, bound, dispatch);
            method.Body.Add(target.Result == Kind.Void ? new Evaluate(call) : new Return(call));
            return MakeClosure(method, child.captures);
        }
        Value InvokeCallback(ParserRuleContext node, Value reference, Value[] values)
        {
            if (reference.Type.Class?.Root.Methods("nativeTarget").Any() == true)
                reference = Method(node, reference, "nativeTarget");
            if (reference.Type.Signature != null) return NativeInvoke(node, reference, values);
            var target = reference.Type.Class?.Callable ?? throw Fail(node, "Expected function reference");
            if (values.Length != target.Parameters.Length) throw Fail(node, "Wrong callback argument count");
            fn.VirtualCalls.Add(target);
            return new Invoke(target, Arguments(At(node), target, values), reference, true);
        }
    }
}
