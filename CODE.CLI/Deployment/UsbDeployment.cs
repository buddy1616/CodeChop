using CODE.Compiler;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace CODE.Deployment;

internal record UsbOptions(string Drive, bool Preserve, string? Label, string? Kernel = null)
{
    public static UsbOptions? Parse(ref string[] args, string action)
    {
        string? drive = null, label = null, kernel = null;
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
                case "-bootkernel":
                    if (kernel != null || ++i >= args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith('-'))
                        throw new ArgumentException("Specify -bootkernel once with a kernel ELF path.");
                    kernel = Path.GetFullPath(args[i]);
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
        if (drive == null && label == null && kernel == null && !preserve) return null;
        if (drive == null || action is not ("build" or "rebuild"))
            throw new ArgumentException("USB options require -bootusb and a UEFI build.");
        return new(drive, preserve, label, kernel);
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
        if (options.Kernel != null)
        {
            ImageValidation.Kernel(options.Kernel);
            if (files.Contains(options.Kernel, StringComparer.OrdinalIgnoreCase))
                throw new IOException("Kernel payload conflicts with compiler input or output.");
            files = files.Append(options.Kernel);
        }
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
        using var kernel = options.Kernel == null ? null : File.OpenRead(options.Kernel);
        if (kernel != null) ImageValidation.Kernel(kernel.Name);
        var payloads = new List<Payload> { new(source, Path.Combine("EFI", "BOOT", "BOOTX64.EFI"), false) };
        if (kernel != null) payloads.Add(new(kernel, Path.Combine("ChopOS", "kernel.elf"), true));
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
        foreach (var item in payloads)
            log.WriteLine($"Install or replace {item.Relative} from {item.Source.Name} (SHA-256 {Convert.ToHexString(item.Hash)})");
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

        var installed = new List<string>();
        try
        {
            foreach (var item in payloads) item.Stage(ready.Root);
            foreach (var item in payloads)
            {
                if (Read() != ready) throw new IOException("USB changed before file replacement.");
                File.Move(item.Temp!, item.Destination!, true);
                item.Temp = null;
                installed.Add(item.Relative);
                Verify(item.Destination!, item.Hash, item.IsKernel);
            }
            storage.Flush(ready);
        }
        catch (Exception e)
        {
            var report = installed.Count == 0 ? "No payloads replaced" :
                $"Incomplete deployment. Replaced {string.Join(", ", installed)}. Do not boot until verified";
            throw new IOException($"{report}. {e.Message}", e);
        }
        finally
        {
            foreach (var item in payloads)
                if (item.Temp != null)
                    try { File.Delete(item.Temp); }
                    catch (IOException e) { log.WriteLine($"Staging cleanup failed: {e.Message}"); }
                    catch (UnauthorizedAccessException e) { log.WriteLine($"Staging cleanup failed: {e.Message}"); }
        }
        log.WriteLine($"{d.Drive}: prepared for x64 UEFI boot. Verified {payloads.Count} SHA-256 hashes. Secure Boot may reject unsigned images.");
    }

    sealed class Payload(FileStream source, string relative, bool kernel)
    {
        public FileStream Source { get; } = source;
        public string Relative { get; } = relative;
        public bool IsKernel { get; } = kernel;
        public byte[] Hash { get; } = SHA256.HashData(source);
        public string? Temp, Destination;
        public void Stage(string root)
        {
            Destination = Path.Combine(root, Relative);
            var directory = Directory.CreateDirectory(Path.GetDirectoryName(Destination)!);
            var temp = Path.Combine(directory.FullName, Path.GetRandomFileName());
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                Temp = temp;
                Source.Position = 0;
                Source.CopyTo(output);
                output.Flush(true);
            }
            Verify(temp, Hash, IsKernel);
        }
    }

    internal static void Verify(string path, byte[] hash, bool kernel = false)
    {
        using var stream = File.OpenRead(path);
        if (!SHA256.HashData(stream).SequenceEqual(hash)) throw new IOException($"SHA-256 verification failed for {path}.");
        if (kernel) ImageValidation.Kernel(path);
        else ImageValidation.Efi(path);
    }
}
