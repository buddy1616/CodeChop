namespace CODE.Compiler;

// Platform ABI details for primitive string operations, independent of the CODE library.
sealed record NativeTarget(string Triple, string CRuntime, bool Windows)
{
    public static readonly NativeTarget WindowsX64 = new("x86_64-pc-windows-msvc", "msvcrt.dll", true);
    public static readonly NativeTarget LinuxX64 = new("x86_64-pc-linux-gnu", "libc.so.6", false);
}
