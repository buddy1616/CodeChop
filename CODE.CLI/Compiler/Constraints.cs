using Antlr4.Runtime;
namespace CODE.Compiler;

public sealed partial class Compilation
{
    readonly List<Action> projections = [];
    sealed partial class Binder
    {
        void Narrow(Value condition, bool truth)
        {
            if (condition is Operation { Op: "==", Right: Constant { Data: "false" } } negation)
                Narrow(negation.Left, !truth);
            if (condition is Operation op && op.Op == (truth ? "&&" : "||"))
            {
                Narrow(op.Left, truth);
                Narrow(op.Right, truth);
            }
            if (condition is not Inspect test) return;
            var source = test.Source;
            while (source is Refine r) source = r.Source;
            if (source is not Load l) return;
            var current = Formula.Of(facts.GetValueOrDefault(l.Slot, l.Type));
            var narrowed = new Formula.Pair(current, truth ? test.Test : new Formula.Not(test.Test), true);
            if (!narrowed.Alternatives().Any()) return;
            if (current.Implies(narrowed)) return;
            if (truth && test.Test.Implies(current))
                facts[l.Slot] = new(Kind.Object, null, test.Test);
            else facts[l.Slot] = narrowed.AsType();
        }

        // Check a projection for every concrete root, independently of allocation
        // reachability. A membership test never chooses between repeated views.
        ProjectView ProjectTo(Location at, Value source, ClassDef target) =>
            Routes(at, source, [new Route(target.Root)]);

        ProjectView Routes(Location at, Value source, Route[] choices)
        {
            var routes = new Dictionary<ClassDef, Route>();
            var formula = Formula.Of(source.Type);
            var alternatives = formula.Alternatives().ToArray();
            // Generic subclasses can be discovered in later function bodies.
            index.projections.Add(() =>
            {
                foreach (var cls in index.classes.Values.Where(c => c.Missing.Count == 0 && formula.Matches(c)))
                {
                    var applicable = choices.Length == 1 ? choices : choices.Where((_, i) => alternatives[i].Matches(cls));
                    var paths = (from choice in applicable.Distinct()
                                 from path in cls.Root.Tree()
                                 where path.Class == choice.Path.Class
                                 select choice with { Path = path }).Distinct().ToArray();
                    if (paths.Length > 1 && paths.All(p => p.Method != null) &&
                        paths.Select(p => p.Path.Dispatch[p.Method!]).Distinct().Count() == 1 &&
                        paths.Select(p => p.Path.Class).Distinct().Count() == paths.Length)
                        paths = [paths[0]]; // Identical override and adjusted receiver.
                    if (paths.Length != 1)
                        throw Ambiguous(at, "projection of " + cls.Name, paths.Select(p => p.Path.Label));
                    routes.Add(cls, paths[0]);
                }
            });
            return new(source, choices[0].Path.Class, routes, choices);
        }

        Value BooleanField(ParserRuleContext node, Value source, string name)
        {
            var choices = new List<Route>();
            foreach (var clause in source.Type.Constraint!.Alternatives())
            {
                var paths = clause.Types.SelectMany(c => c.Root.Fields(name)).ToArray();
                var aliases = clause.Types.SelectMany(c => c.Root.Children).Where(p => p.Edge!.Alias == name).ToArray();
                if (aliases.Length != 0)
                {
                    if (aliases.Length != 1 || paths.Length != 0 || !source.Type.Constraint.Implies(new Formula.Named(aliases[0].Parent!.Class)))
                        throw Fail(node, "Ambiguous superclass alias " + name);
                    var owner = ProjectTo(At(node), source, aliases[0].Parent!.Class);
                    return new Adjust(owner, aliases[0], true);
                }
                if (paths.Length == 0) throw Fail(node, "Unavailable field " + name + " on " + source.Type);
                if (paths.Length > 1) throw Ambiguous(At(node), name, paths.Select(p => p.Label));
                var cls = paths[0].Class;
                index.Check(Join(cls.Name, name), scopeName, At(node));
                choices.Add(new(cls.Root, Field: cls.Fields.Single(f => f.Name == name)));
            }
            if (choices.Select(c => c.Field!.Type).Distinct().Count() != 1) throw Fail(node, "Incompatible field " + name);
            return new Member(Routes(At(node), source, choices.ToArray()), choices[0].Field!);
        }

        Value BooleanCall(ParserRuleContext node, Value source, string name, Value[] args)
        {
            var choices = new List<Route>();
            foreach (var clause in source.Type.Constraint!.Alternatives())
            {
                var options = clause.Types.SelectMany(c => c.Root.Methods(name)).Where(m => index.Accessible(index.AccessKey(m.Method), scopeName)).ToArray();
                if (options.Length == 0) throw Fail(node, "Unavailable method " + name + " on " + source.Type);
                var method = Select(At(node), "method " + name, options, args).Method;
                index.Check(index.AccessKey(method), scopeName, At(node));
                choices.Add(new(method.Owner!.Root, method));
                fn.VirtualCalls.Add(method);
            }
            if (choices.Select(c => (c.Method!.Signature, c.Method.Result)).Distinct().Count() != 1)
                throw Fail(node, "Incompatible method " + name);
            var target = choices[0].Method!;
            return new Invoke(target, Arguments(At(node), target, args), Routes(At(node), source, choices.ToArray()), true);
        }
    }
}
