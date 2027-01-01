using System.Numerics;

namespace CODE.Compiler;

sealed partial class LLVM
{
    // Allocate temporary record views in the function prologue, including
    // when an rvalue is produced inside a loop.
    int frameStart;
    string Scratch(string type)
    {
        var name = "%record" + serial++;
        code.Insert(frameStart,$"  {name} = alloca {type}, align 8\n");
        return name;
    }

    // Touch only the bytes containing the field. The window can be wider
    // than the declared integer for a packed field crossing a unit boundary.
    string Bits(NativeField field,string address,string? write = null)
    {
        int width = field.Width, shift = field.Shift;
        int bits = (width + shift + 7) / 8 * 8;
        int declared = field.Type.Size() * 8;
        string storage = "i" + bits;
        string value = Temp($"load {storage}, ptr {address}, align 1");
        if (write == null)
        {
            if (shift > 0) value = Temp($"lshr {storage} {value}, {shift}");
            if (width < bits) value = Temp($"trunc {storage} {value} to i{width}");
            if (width < declared)
                value = Temp($"{(field.Type.Tag.Unsigned() ? "zext" : "sext")} i{width} {value} to i{declared}");
            return value;
        }
        var mask = ((BigInteger.One << width) - 1) << shift;
        var kept = Temp($"and {storage} {value}, {~mask}");
        if (declared != bits) write = Temp($"{(declared < bits ? "zext" : "trunc")} i{declared} {write} to {storage}");
        if (shift != 0) write = Temp($"shl {storage} {write}, {shift}");
        var inserted = Temp($"and {storage} {write}, {mask}");
        var result = Temp($"or {storage} {kept}, {inserted}");
        Line($"store {storage} {result}, ptr {address}, align 1");
        return result;
    }
}
