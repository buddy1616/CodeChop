using static CODE.Compiler.CodeParser;

namespace CODE.Compiler;

public sealed partial class Compilation
{
    internal ClassDef? ExceptionClass(string name) => classes.GetValueOrDefault("Exceptions." + name);
    ClassDef ExceptionType(Location at) => ExceptionClass("Exception") ?? throw Problem(at, "Exception handling requires the Exceptions library");

    sealed partial class Binder
    {
        readonly Stack<Slot> catches = new();
        bool BindTry(AttemptContext node, List<Step> body)
        {
            fn.HandlesExceptions = true;
            var root = index.ExceptionType(At(node));
            var step = new TryBlock([], [], [], Temporary(root.Type));
            body.Add(step);
            bool exits = Block(node.block(0).statement(), step.Body);
            foreach (var handler in node.handler())
            {
                facts.Clear();
                var type = index.ResolveType(handler.spec(), scopeName, At(handler));
                var name = handler.ID().GetText();
                if (type.Class is not { } cls || cls.Root.Tree().Count(v => v.Class == root) != 1)
                    throw Fail(handler, "Catch type must derive from Exception");
                if (step.Catches.Any(c => cls.Root.Tree().Any(v => v.Class == c.Class))) throw Fail(handler, "Unreachable catch");
                if (locals.ContainsKey(name) || name is "this" or "base") throw Fail(handler, "Duplicate catch variable");
                var variable = DeclareSlot(name, type);
                var clause = new CatchBlock(cls, variable, []);
                step.Catches.Add(clause);
                // The implicit rethrow owns the original even if the catch local changes.
                catches.Push(step.Suspended);
                exits &= Block(handler.block().statement(), clause.Body);
                catches.Pop();
                locals.Remove(name);
            }
            facts.Clear();
            if (node.block().Length > 1) exits |= Block(node.block(1).statement(), step.Final);
            facts.Clear();
            return exits;
        }
    }
}
