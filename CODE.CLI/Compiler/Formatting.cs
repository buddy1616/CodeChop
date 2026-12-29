namespace CODE.Compiler;

sealed partial class LLVM
{
    // Emit one helper per reachable type. Return either an immortal literal
    // or an owned string using the normal reference-counted allocation.
    readonly Dictionary<CodeType, string> formatters = [];

    string FormatPrimitive(Value source)
    {
        var value = EmitValue(source);
        if (source.Type == Kind.Bool)
            return Temp($"select i1 {value}, ptr {Literal("true")}, ptr {Literal("false")}");
        if (!formatters.TryGetValue(source.Type, out var helper))
            formatters.Add(source.Type, helper = "@code.format." + formatters.Count);
        return Temp($"call ptr {helper}({TypeOf(source.Type)} {value})");
    }

    void EmitFormatters()
    {
        foreach (var (type, helper) in formatters)
        {
            code.AppendLine($"define internal ptr {helper}({TypeOf(type)} %value) {{");
            if (type.Enum is { } enumeration)
            {
                // Dictionary insertion order preserves the first declared alias.
                var members = enumeration.Values.DistinctBy(pair => pair.Value)
                    .Select(pair => (pair.Key, pair.Value, Block: Label())).ToArray();
                var unnamed = Label();
                Line($"switch i32 %value, label %{unnamed} [");
                foreach (var member in members) Line($"i32 {member.Value}, label %{member.Block}");
                Line("]");
                foreach (var member in members)
                {
                    Mark(member.Block);
                    Line($"ret ptr {Literal(member.Key)}");
                }
                Mark(unnamed);
            }
            if (type == Kind.Char) EmitCharacter();
            else EmitNumber(type.Tag);
            code.AppendLine("}");
        }
    }

    void ReturnLiteralIf(string condition, string text)
    {
        string yes = Label(), next = Label();
        Test(condition, yes, next);
        Mark(yes);
        Line($"ret ptr {Literal(text)}");
        Mark(next);
    }

    void EmitCharacter()
    {
        // A CODE char represents U+0000..U+00FF. Encode it as UTF-8.
        ReturnLiteralIf(Temp("icmp eq i8 %value, 0"), "\\0");
        var data = AllocateBytes("3");
        var ascii = Temp("icmp ult i8 %value, 128");
        var lead = Temp("or i8 " + Temp("lshr i8 %value, 6") + ", 192");
        var tail = Temp("or i8 " + Temp("and i8 %value, 63") + ", 128");
        var first = Temp($"select i1 {ascii}, i8 %value, i8 {lead}");
        var second = Temp($"select i1 {ascii}, i8 0, i8 {tail}");
        Line($"store i8 {first}, ptr {data}");
        Line($"store i8 {second}, ptr {Temp($"getelementptr i8, ptr {data}, i64 1")}");
        Line($"store i8 0, ptr {Temp($"getelementptr i8, ptr {data}, i64 2")}");
        Line($"ret ptr {data}");
    }

    void EmitNumber(Kind kind)
    {
        var argument = TypeOf(kind) + " %value";
        bool floating = kind is Kind.Float or Kind.Double;
        // Keep the va_list slot in the entry block for a fixed-size frame.
        if (floating && target.Windows) Line("%slot = alloca double, align 8");
        if (floating)
        {
            // C variadic arguments promote float to double. Handle special
            // values here to keep the spelling independent of the CRT.
            var number = kind == Kind.Float ? Temp("fpext float %value to double") : "%value";
            argument = "double " + number;
            ReturnLiteralIf(Temp($"fcmp uno {argument}, {number}"), "NaN");
            ReturnLiteralIf(Temp($"fcmp oeq {argument}, 0x7FF0000000000000"), "Infinity");
            ReturnLiteralIf(Temp($"fcmp oeq {argument}, 0xFFF0000000000000"), "-Infinity");
        }
        if (((CodeType)kind).Size() < 4)
        {
            var widened = Temp($"{(kind.Unsigned() ? "zext" : "sext")} {argument} to i32");
            argument = "i32 " + widened;
        }
        var pattern = kind switch
        {
            Kind.Ulong or Kind.Nuint => target.Windows ? "%I64u" : "%llu",
            Kind.Uint => "%u",
            Kind.Long or Kind.Nint => target.Windows ? "%I64d" : "%lld",
            Kind.Float => "%.7g",
            Kind.Double => "%.15g",
            _ => "%d"
        };
        // Fixed formats need at most 22 bytes plus the terminator.
        var buffer = AllocateBytes("32");
        if (floating && target.Windows)
        {
            // The x64 va_list points to consecutive eight-byte argument slots.
            // UCRT's _CRT_INTERNAL_PRINTF_STANDARD_ROUNDING (0x20) selects
            // nearest-even at ties and its default exponent width is two.
            const string export = "__stdio_common_vsprintf";
            Register("ucrtbase.dll", export, $"i32 @{export}(i64, ptr, i64, ptr, ptr, ptr)");
            Line($"store {argument}, ptr %slot");
            Line($"call i32 @{export}(i64 32, ptr {buffer}, i64 32, ptr {Literal(pattern)}, ptr null, ptr %slot)");
        }
        else
        {
            Runtime("sprintf", "i32", "ptr, ptr, ...");
            Line($"call i32 (ptr, ptr, ...) @sprintf(ptr {buffer}, ptr {Literal(pattern)}, {argument})");
        }
        Line($"ret ptr {buffer}");
    }
}
