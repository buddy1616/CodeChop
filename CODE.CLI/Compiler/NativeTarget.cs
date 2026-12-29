namespace CODE.Compiler;

enum RuntimeProfile { Hosted, Firmware, Bare }
enum ImageFormat { WindowsExe, LinuxExe, Efi, ElfObject }
enum X64Abi { Microsoft, SystemV }

sealed record NativeTarget(string Name, string Triple, X64Abi Abi, ImageFormat Format,
    RuntimeProfile Profile, string Extension, string CRuntime = "")
{
    public bool Hosted => Profile == RuntimeProfile.Hosted;
    public bool Firmware => Profile == RuntimeProfile.Firmware;
    public bool Windows => Format == ImageFormat.WindowsExe;
    public bool Microsoft => Abi == X64Abi.Microsoft;
    public string Layout => Microsoft
        ? "e-m:w-p270:32:32-p271:32:32-p272:64:64-i64:64-i128:128-f80:128-n8:16:32:64-S128"
        : "e-m:e-p270:32:32-p271:32:32-p272:64:64-i64:64-i128:128-f80:128-n8:16:32:64-S128";

    public static readonly NativeTarget WindowsX64 = new("win-x64", "x86_64-pc-windows-msvc", X64Abi.Microsoft,
        ImageFormat.WindowsExe, RuntimeProfile.Hosted, ".exe", "msvcrt.dll");
    public static readonly NativeTarget LinuxX64 = new("linux-x64", "x86_64-pc-linux-gnu", X64Abi.SystemV,
        ImageFormat.LinuxExe, RuntimeProfile.Hosted, "", "libc.so.6");
    public static readonly NativeTarget Uefi = new("uefi-x64", "x86_64-unknown-windows-msvc", X64Abi.Microsoft,
        ImageFormat.Efi, RuntimeProfile.Firmware, ".efi");
    public static readonly NativeTarget Bare = new("freestanding-x64", "x86_64-unknown-none-elf", X64Abi.SystemV,
        ImageFormat.ElfObject, RuntimeProfile.Bare, ".o");

    public static NativeTarget Select(string? name, bool run = false)
    {
        var host = OperatingSystem.IsWindows() ? WindowsX64 : LinuxX64;
        var target = name switch
        {
            null => host,
            "win-x64" => WindowsX64,
            "linux-x64" => LinuxX64,
            "uefi-x64" => Uefi,
            "freestanding-x64" => Bare,
            _ => throw new InvalidDataException("Unknown target " + name)
        };
        if (run && target != host) throw new InvalidOperationException("Cannot run " + target.Name + " on this host");
        return target;
    }
}
