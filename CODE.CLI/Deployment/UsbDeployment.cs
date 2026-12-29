using CODE.Compiler;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace CODE.Deployment;

internal record UsbOptions(string Drive, bool Preserve, string? Label)
{
    public static UsbOptions? Parse(ref string[] args, string action)
    {
        string? drive = null, label = null;
        bool preserve = false;
        var rest = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "-bootusb":
                    if (drive != null || ++i >= args.Length ||
                        !Regex.IsMatch(args[i], @"\A[A-Za-z](?::[\\/]?)?\z"))
                        throw new ArgumentException("Specify -bootusb once with a drive letter such as F:");
                    drive = args[i][..1].ToUpperInvariant();
                    break;
                case "-bootlabel":
                    if (label != null || ++i >= args.Length || args[i].StartsWith('-') ||
                        !Regex.IsMatch(args[i], @"\A[A-Za-z0-9_ -]{1,11}\z") || args[i].Trim() != args[i])
                        throw new ArgumentException("Use one FAT32 label of 1-11 ASCII letters, digits, spaces, _ or - without outer spaces.");
                    label = args[i].ToUpperInvariant();
                    break;
                case "-noformat":
                    if (preserve) throw new ArgumentException("Duplicate -noformat");
                    preserve = true;
                    break;
                default: rest.Add(args[i]); break;
            }
        }
        args = rest.ToArray();
        if (drive == null && label == null && !preserve) return null;
        if (drive == null || action is not ("build" or "rebuild"))
            throw new ArgumentException("USB options require -bootusb and a UEFI build.");
        return new(drive, preserve, label);
    }
}

internal record Device(string Drive, string Identity, string Model, string Bus, long Capacity,
    int Disk, int Partition, long Offset, long Size, string Layout, string Partitions,
    string FileSystem, string Label, string Root, bool Protected, bool ReadOnly, bool Compatible, string? ObjectId = null, string? DeviceId = null);

internal enum Preparation { Preserve, Format, ReplacePartition }

internal interface IStorage
{
    Device Inspect(string drive, IEnumerable<string> protectedPaths);
    void Prepare(Device expected, Preparation operation, string? label);
    void Flush(Device expected);
}

internal sealed class UsbDeployment(UsbOptions options, IStorage storage, TextWriter log)
{
    const long Limit = 30L << 30;
    Device? original;
    string[] paths = [];
    Preparation operation;

    Device Read()
    {
        var d = storage.Inspect(options.Drive, paths);
        if (d.Drive != options.Drive || d.Bus != "USB" || string.IsNullOrWhiteSpace(d.Identity) ||
            d.Disk < 0 || d.Partition < 1 || d.Offset <= 0 || d.Size <= 0 || d.Capacity - d.Size < d.Offset ||
            d.Layout is not ("GPT" or "MBR") || string.IsNullOrWhiteSpace(d.Root))
            throw new IOException("Ambiguous device, unsupported partition layout or non-USB storage.");
        if (new[] { d.Model, d.Identity, d.Label, d.Partitions, d.FileSystem }.Any(s => s.Any(char.IsControl)))
            throw new IOException("Invalid control characters in USB identity.");
        if (d.Protected) throw new IOException("Protected disk contains system, recovery, paging, compiler or build files.");
        if (d.ReadOnly) throw new IOException("USB storage is offline or write-protected.");
        return d;
    }

    public void Inspect(NativeTarget target, IEnumerable<string> files)
    {
        if (!target.Firmware) throw new ArgumentException("-bootusb requires uefi-x64.");
        if (OperatingSystem.IsWindows())
            files = files.Concat([Native.FindLlvmTool("llc", "clang"), Native.FindLlvmTool("lld-link")]);
        paths = files.Concat([Environment.ProcessPath!, AppContext.BaseDirectory, Environment.CurrentDirectory,
            Path.GetTempPath(), Environment.SystemDirectory]).ToArray();
        original = Read();
        operation = options.Preserve ? Preparation.Preserve :
            original.Size > Limit ? Preparation.ReplacePartition : Preparation.Format;
        if (options.Preserve && (!original.Compatible || original.FileSystem != "FAT32"))
            throw new IOException("-noformat requires a compatible FAT32 partition.");
        if (!options.Preserve && original.Size < (512L << 20))
            throw new IOException("Formatting requires a partition of at least 512 MiB.");
    }

    // Keep console input outside the provider. No command line or pipe may approve a write.
    public void Deploy(string image) => Deploy(image, () =>
    {
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
            throw new IOException("USB deployment requires an interactive console.");
        return Console.ReadLine();
    });

    internal void Deploy(string image, Func<string?> readLetter)
    {
        var d = original ?? throw new InvalidOperationException("USB preflight required.");
        using var source = File.OpenRead(image);
        ImageValidation.Efi(image);
        var hash = SHA256.HashData(source);
        source.Position = 0;
        string? label = options.Label ?? (options.Preserve ? null : "CODEBOOT");
        if (Read() != d) throw new IOException("USB device or partition changed during compilation.");
        log.WriteLine($"{d.Drive}: {d.Model} | {d.Bus} | {d.Capacity:N0} bytes | PhysicalDrive{d.Disk} {d.Identity}");
        log.WriteLine($"{d.Layout} {d.Partitions}\nSelected partition {d.Partition}, {d.Size:N0} bytes, {d.FileSystem}, label '{d.Label}'");
        log.WriteLine(operation switch
        {
            Preparation.ReplacePartition => "WARNING: DELETE the selected partition and ALL its data. Create a 30 GiB FAT32 partition at the same offset, leaving remaining space unallocated.",
            Preparation.Format => "WARNING: ERASE ALL data on the selected partition by formatting it FAT32.",
            _ => @"Preserve other files. Create or REPLACE EFI\BOOT\BOOTX64.EFI."
        });
        if (label != null) log.WriteLine($"Set volume label to {label}.");
        log.Write($"Type {d.Drive} to proceed or press Enter to cancel: ");
        if (!string.Equals(readLetter(), d.Drive, StringComparison.OrdinalIgnoreCase))
            throw new OperationCanceledException("Deployment cancelled.");
        if (Read() != d) throw new IOException("USB device or partition changed before deployment.");
        if (!options.Preserve || label != null) storage.Prepare(d, operation, label);
        var ready = Read();
        if (ready.Identity != d.Identity || ready.Disk != d.Disk || ready.Layout != d.Layout || ready.Offset != d.Offset ||
            ready.Size != (operation == Preparation.ReplacePartition ? Limit : d.Size) ||
            ready.FileSystem != "FAT32" || !ready.Compatible ||
            (options.Preserve && ready.Root != d.Root) ||
            !string.Equals(ready.Label, label ?? d.Label, StringComparison.OrdinalIgnoreCase))
            throw new IOException("USB identity, FAT32 partition or label verification failed.");

        var directory = Directory.CreateDirectory(Path.Combine(ready.Root, "EFI", "BOOT")).FullName;
        var file = Path.Combine(directory, "BOOTX64.EFI");
        var temp = Path.Combine(directory, Path.GetRandomFileName());
        var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write);
        try
        {
            using (output)
            {
                source.CopyTo(output);
                output.Flush(true);
            }
            Verify(temp, hash);
            if (Read() != ready) throw new IOException("USB changed before file replacement.");
            File.Move(temp, file, true);
            Verify(file, hash);
            storage.Flush(ready);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        log.WriteLine($"{d.Drive}: prepared for x64 UEFI boot. SHA-256 {Convert.ToHexString(hash)}. Secure Boot may reject unsigned images.");
    }

    internal static void Verify(string path, byte[] hash)
    {
        using var stream = File.OpenRead(path);
        if (!SHA256.HashData(stream).SequenceEqual(hash)) throw new IOException("EFI SHA-256 verification failed.");
        ImageValidation.Efi(path);
    }
}
