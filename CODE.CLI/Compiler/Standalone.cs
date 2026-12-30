using Antlr4.Runtime;
using static CODE.Compiler.CodeParser;

namespace CODE.Compiler;

internal record NativeAddress(Function Target, CodeType Signature) : Value(Signature);

public sealed partial class Compilation
{
    readonly NativeTarget target;
    internal readonly Dictionary<string, Constant> StaticExports = [];
    internal string? FirmwareEntry { get; private set; }

    // Check the entire input, including uncalled functions. Dead code elimination
    // must never turn an invalid runtime dependency into a successful build.
    void CheckProfile(ParserRuleContext node)
    {
        string? feature = node switch
        {
            DeclContext { shape: not null } => "Managed classes and ordinary structs",
            ArrayNewContext or ArrayLiteralContext or DimensionsContext => "Managed arrays",
            AttemptContext or RaiseContext or FailureContext => "Exceptions and hosted diagnostics",
            AnonymousContext => "Managed closures",
            ExternalContext => "Hosted external imports",
            AtomContext a when a.callback() != null && a.nativeConvention() == null => "Managed function references",
            InvokeContext i when i.path().GetText() is "nativeCallback" or "releaseCallback" => "Managed callback registration",
            _ => null
        };
        if (feature != null) { Error(node, $"{feature} are unavailable on {target.Name}"); return; }
        foreach (var child in node.children?.OfType<ParserRuleContext>() ?? []) CheckProfile(child);
    }

    sealed partial class Binder
    {
        // A statically typed function address needs neither a managed environment
        // nor a registration thunk. Only exact ABI-compatible signatures qualify.
        Value? StaticAddress(ExprContext expr, CodeType type)
        {
            if (index.target.Hosted || type.Signature is not { } signature ||
                expr is not (VariableContext or MemberContext)) return null;
            var name = expr.GetText();
            if (locals.ContainsKey(name.Split('.')[0])) return null;
            var keys = index.LookupNames(scopeName, name, At(expr), index.groups.ContainsKey);
            if (keys.Length == 0) return null;
            var matches = keys.SelectMany(k => index.groups[k]).Where(f =>
                index.Accessible(index.AccessKey(f), scopeName) &&
                f.Result == signature.Contract.Result &&
                f.Parameters.Select(p => p.Type).SequenceEqual(signature.Contract.Parameters.Select(p => p.Type))).ToArray();
            if (matches.Length != 1 || !index.target.Microsoft && signature.Convention != "cdecl")
                throw Fail(expr, "Expected a unique native function matching " + type);
            fn.Calls.Add(matches[0]);
            return new NativeAddress(matches[0], type);
        }
    }

    void NativeRoots(string? mode, string[]? exports, Location at)
    {
        string? entry = mode is null or "Standard" or "Freeball" ? null : mode;
        if (target.Firmware) entry ??= "efiMain";
        var names = new HashSet<string>();
        void Export(string name, bool firmwareEntry)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                Errors.Add(new(at, "Expected a native symbol name"));
                return;
            }
            var key = name.Contains('.') ? name : Join(defaultSpace, name);
            var symbol = Short(key);
            if (symbol is "_fltused" or "memcpy" or "memset" or "memmove" || !names.Add(symbol))
            {
                Errors.Add(new(at, "Duplicate or reserved native symbol " + symbol));
                return;
            }
            if (!firmwareEntry && aliases.TryGetValue(key, out var alias) &&
                (alias.Raw != null || alias.Literal != null))
            {
                try
                {
                    StaticExports.Add(symbol, alias.Raw != null ? new Constant(Kind.String, alias.Raw)
                        : new Binder(this, Entry).Literal(alias.Literal!));
                }
                catch (BindingError e) { Errors.Add(e.Diagnostic); }
                return;
            }
            if (!groups.TryGetValue(key, out var matches) || matches.Count != 1)
            {
                Errors.Add(new(at, "Expected a unique native function " + key));
                return;
            }
            var fn = matches.Single();
            if (Imported(fn.At.File)) throw new InvalidDataException("Cannot re-export imported function " + key);
            if (firmwareEntry && (fn.Result != Kind.Nuint || !fn.Parameters.Select(p => p.Type).SequenceEqual(new CodeType[] { Kind.Ptr, Kind.Ptr })))
            {
                Errors.Add(new(fn.At, $"Expected nuint {name}(Pointer imageHandle, Pointer systemTable) for UEFI"));
                return;
            }
            fn.Symbol = symbol;
            Entry.Calls.Add(fn);
            if (firmwareEntry) FirmwareEntry = symbol;
        }
        if (entry != null) Export(entry, target.Firmware);
        if (exports != null)
            foreach (var name in exports.Where(n => n != entry)) Export(name, false);
        else if (!target.Firmware)
            foreach (var group in groups.Where(g => g.Value.Any(f => !IsLibrary(f) && !Imported(f.At.File) && policies[AccessKey(f)].Own != Access.Private)))
                Export(group.Key, false);
    }
}
