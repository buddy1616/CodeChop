using System.Runtime.InteropServices;

namespace CODE.Compiler;

enum RuntimeProfile { Hosted, Firmware, Bare }
enum ImageFormat { Pe, Elf, Efi, ElfObject }
enum NativePlatform { Windows, Linux, Uefi, Bare }
enum NativeAbi { Microsoft, SystemV, Aapcs64 }

sealed record NativeTarget(string Name, string Triple, NativeAbi Abi, NativePlatform Platform, ImageFormat Format,
    RuntimeProfile Profile, string Extension, string CRuntime = "", string Architecture = "x86_64")
{
    static bool ArmHost => OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64;
    public bool Hosted => Profile == RuntimeProfile.Hosted;
    public bool Firmware => Profile == RuntimeProfile.Firmware;
    public bool Windows => Platform == NativePlatform.Windows;
    public bool Microsoft => Abi == NativeAbi.Microsoft;
    public bool Arm => Architecture == "aarch64";
    public string Compiler => Arm ? Environment.GetEnvironmentVariable("CODE_ARM64_CC") ??
        (ArmHost
            ? "cc" : "aarch64-linux-gnu-gcc") : "cc";
    public string? Sysroot => Arm ? Environment.GetEnvironmentVariable("CODE_ARM64_SYSROOT") : null;
    public string Layout => Arm ? "e-m:e-i8:8:32-i16:16:32-i64:64-i128:128-n32:64-S128" : Microsoft
        ? "e-m:w-p270:32:32-p271:32:32-p272:64:64-i64:64-i128:128-f80:128-n8:16:32:64-S128"
        : "e-m:e-p270:32:32-p271:32:32-p272:64:64-i64:64-i128:128-f80:128-n8:16:32:64-S128";

    public static readonly NativeTarget WindowsX64 = new("win-x64", "x86_64-pc-windows-msvc", NativeAbi.Microsoft,
        NativePlatform.Windows, ImageFormat.Pe, RuntimeProfile.Hosted, ".exe", "msvcrt.dll");
    public static readonly NativeTarget LinuxX64 = new("linux-x64", "x86_64-pc-linux-gnu", NativeAbi.SystemV,
        NativePlatform.Linux, ImageFormat.Elf, RuntimeProfile.Hosted, "", "libc.so.6");
    public static readonly NativeTarget LinuxArm64 = new("linux-arm64", "aarch64-unknown-linux-gnu", NativeAbi.Aapcs64,
        NativePlatform.Linux, ImageFormat.Elf, RuntimeProfile.Hosted, "", "libc.so.6", "aarch64");
    public static readonly NativeTarget Uefi = new("uefi-x64", "x86_64-unknown-windows-msvc", NativeAbi.Microsoft,
        NativePlatform.Uefi, ImageFormat.Efi, RuntimeProfile.Firmware, ".efi");
    public static readonly NativeTarget Bare = new("freestanding-x64", "x86_64-unknown-none-elf", NativeAbi.SystemV,
        NativePlatform.Bare, ImageFormat.ElfObject, RuntimeProfile.Bare, ".o");

    public static NativeTarget Select(string? name, bool run = false)
    {
        var host = OperatingSystem.IsWindows() ? WindowsX64 :
            ArmHost ? LinuxArm64 : LinuxX64;
        var target = name switch
        {
            null => host,
            "win-x64" => WindowsX64,
            "linux-x64" => LinuxX64,
            "linux-arm64" => LinuxArm64,
            "uefi-x64" => Uefi,
            "freestanding-x64" => Bare,
            _ => throw new InvalidDataException("Unknown target " + name)
        };
        if (run && target != host) throw new InvalidOperationException("Cannot run " + target.Name + " on this host");
        return target;
    }
}
