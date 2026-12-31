using Antlr4.Runtime;

namespace CODE.Compiler;

public sealed partial class Compilation
{
    bool Modular => Modules?.Building == true || Modules?.Imports.Count > 0;
    readonly Dictionary<string,string> hiddenDependencies = [];
    readonly HashSet<string> distributed = [];
    bool interfacesBound;
    readonly HashSet<Function> closedMethods = [];

    void RequireAvailable(string source, string id, Location at)
    {
        if (Modules != null && Modules.Imports.TryGetValue(source, out var m) &&
            interfacesBound && !m.ExportGenericTemplates && !distributed.Contains(id))
            throw Problem(at, "Specialization is unavailable in compiled library " + m.Name + ": " + id);
    }

    // Resolve explicit signatures with the ordinary type parser and constraint
    // checker in both producer and consumer before building the public layout.
    List<string> PrepareSpecializations(Interface m, string? path)
    {
        var classesToBind = new List<string>();
        var at = new Location(path ?? m.Name,1,1);
        foreach (var request in m.Specializations)
        {
            var parser = new CodeParser(new CommonTokenStream(new CodeLexer(new AntlrInputStream(request))));
            parser.RemoveErrorListeners();
            var spec = parser.atom();
            if (parser.NumberOfSyntaxErrors != 0 || parser.CurrentToken.Type != -1 ||
                spec.path() == null || spec.typeArgs() == null || spec.dimensions().Length != 0)
                throw Problem(at, "Invalid closed specialization " + request);
            var key = spec.path().GetText();
            var types = spec.typeArgs().spec().Select(s => ResolveType(s, m.DefaultNamespace, at)).ToArray();
            var id = key + "<" + Key(types) + ">";
            distributed.Add(id);
            if (templates.ContainsKey(key) && m.Exports.Contains(key))
            {
                var cls = Instantiate(key,types,at).Class!;
                classesToBind.Add(cls.Name);
            }
            else if (genericFunctions.TryGetValue(key,out var template) &&
                     m.Exports.Contains(template.Owner?.Name ?? key))
            {
                var fn = Specialize(key,template,types,[],at);
                if (template.Owner == null)
                {
                    functionKeys[fn] = overloadKeys[(key,template.Syntax)];
                    if (!groups[key].Contains(fn)) groups[key].Add(fn);
                }
                else
                {
                    closedMethods.Add(fn);
                    virtualFamilies.Add((template.Owner, Short(key), types, at));
                }
            }
            else throw Problem(at, "Expected exported generic class, function or method " + key);
        }
        if (!m.ExportGenericTemplates)
            foreach (var key in m.Exports)
            {
                if ((templates.ContainsKey(key) || genericFunctions.ContainsKey(key)) &&
                    !m.Specializations.Any(s => s.StartsWith(key + "<",StringComparison.Ordinal)))
                    throw Problem(at, "Specify specializations or enable exportGenericTemplates for " + key);
            }
        return classesToBind;
    }
}
