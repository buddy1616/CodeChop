#:property PublishAot=false
#:property AssemblyName=UsbTests
#:project ../CODE.CLI/CODE.CLI.csproj
using CODE.Compiler;
using CODE.Deployment;

static void Check(bool test, string name)
{
    if (!test) throw new Exception(name);
    Console.WriteLine("PASS " + name);
}
static void Reject(Action run, string message)
{
    try { run(); }
    catch (Exception e) when (e.Message.Contains(message, StringComparison.OrdinalIgnoreCase))
    {
        Check(true, message);
        return;
    }
    throw new Exception("Expected failure: " + message);
}
foreach (var drive in new[] { "f", "F:", @"f:\" })
{
    string[] cli = ["test.code", "-bootusb", drive, "-bootlabel", "ChopOS", "-noformat"];
    Check(UsbOptions.Parse(ref cli, "build") == new UsbOptions("F", true, "CHOPOS") &&
        cli is ["test.code"], "normalize " + drive);
}
foreach (string[] bad in new string[][] { ["-noformat"], ["-bootusb", "F:bad"], ["-bootusb", "1"],
    ["-bootusb", "F", "-bootlabel", "bad*"], ["-bootusb", "F", "-bootlabel", "too-long-label"] })
    Reject(() => { var cli = bad; UsbOptions.Parse(ref cli, "build"); }, bad[^1] switch
    {
        "-noformat" => "require", "1" or "F:bad" => "letter", _ => "FAT32"
    });

var work = Directory.CreateTempSubdirectory();
try
{
    var root = work.CreateSubdirectory("media").FullName;
    var device = new Device("F", "serial", "model", "USB", 64L << 30, 1, 1, 1048576, 2L << 30,
        "MBR", "data", "FAT32", "OLD", root, false, false, true);
    var mock = new MockStorage(device);
    var source = Path.GetFullPath("examples/Firmware/Hello.code");
    var image = Path.Combine(work.FullName, "Hello.efi");
    var deployed = Path.Combine(root, "EFI", "BOOT", "BOOTX64.EFI");
    var marker = Path.Combine(root, "keep");
    File.WriteAllText(marker, "data");
    UsbDeployment Plan(bool preserve = false, string? label = null) =>
        new(new("F", preserve, label), mock, TextWriter.Null);
    var job = Plan();
    foreach (var target in new[] { NativeTarget.WindowsX64, NativeTarget.LinuxX64, NativeTarget.Bare })
        Reject(() => job.Inspect(target, []), "requires uefi");
    foreach (var invalid in new[] { device with { Bus = "SATA" }, device with { Bus = "Network" },
        device with { Identity = "" }, device with { Layout = "RAW" } })
    {
        mock.Disk = invalid;
        Reject(() => job.Inspect(NativeTarget.Uefi, []), "ambiguous");
    }
    mock.Disk = device with { Protected = true };
    Reject(() => job.Inspect(NativeTarget.Uefi, []), "protected disk");
    mock.Disk = device with { ReadOnly = true };
    Reject(() => job.Inspect(NativeTarget.Uefi, []), "write-protected");
    mock.Disk = device with { FileSystem = "NTFS" };
    Reject(() => Plan(true).Inspect(NativeTarget.Uefi, []), "compatible FAT32");
    mock.Disk = device;
    var options = new BuildOptions(Target: "uefi-x64") { BeforeCompile = job.Inspect };
    var broken = Path.Combine(work.FullName, "bad.code");
    File.WriteAllText(broken, "invalid !!!");
    Reject(() => Project.BuildSources([broken], image, options).GetAwaiter().GetResult(), "uefi-x64");
    Check(mock.Paths.Contains(broken) && mock.Paths.Contains(image) &&
        mock.Paths.Contains(AppContext.BaseDirectory), "protect sources, compiler and output before compilation");
    await Project.BuildSources([source], image, options);
    Reject(() => job.Deploy(image, () => "Y"), "cancelled");
    Reject(() => job.Deploy(image, () => { mock.Disk = device with { Identity = "replacement" }; return "F"; }), "changed");
    Check(mock.Mutations == 0 && File.Exists(marker), "failure, cancellation and device swap preserve data");
    mock.Disk = device;
    var keep = Plan(true);
    keep.Inspect(NativeTarget.Uefi, []);
    keep.Deploy(image, () => "f");
    Check(File.ReadAllBytes(image).SequenceEqual(File.ReadAllBytes(deployed)) && mock.Mutations == 0 &&
        mock.Flushed && mock.Disk.Label == "OLD", "no-format creation and flush");
    File.WriteAllText(deployed, "old");
    var relabel = Plan(true, "NEW");
    relabel.Inspect(NativeTarget.Uefi, []);
    relabel.Deploy(image, () => "F");
    Check(File.ReadAllText(marker) == "data" && mock.Disk.Label == "NEW" &&
        File.ReadAllBytes(image).SequenceEqual(File.ReadAllBytes(deployed)), "replace only boot file and requested label");
    Reject(() => UsbDeployment.Verify(deployed, new byte[32]), "SHA-256");
    var elf = Path.Combine(work.FullName, "kernel.elf");
    string[] flags = ["-bootusb", "F", "-bootkernel", elf, "-noformat"];
    var pair = UsbOptions.Parse(ref flags, "build")!;
    Check(pair.Kernel == elf && flags.Length == 0, "parse kernel payload");
    var log = new StringWriter();
    var two = new UsbDeployment(pair, mock, log);
    Reject(() => two.Inspect(NativeTarget.Uefi, []), "kernel.elf");
    File.WriteAllText(elf, "malformed");
    Reject(() => two.Inspect(NativeTarget.Uefi, []), "Invalid ELF64");
    File.Delete(elf);
    await Project.Build("examples/ChopOS/Kernel/Kernel.codeproj", options: new BuildOptions(Output: elf));
    two.Inspect(NativeTarget.Uefi, []);
    Check(mock.Paths.Contains(elf), "protect kernel drive");
    Reject(() => two.Deploy(image, () => ""), "cancelled");
    Check(log.ToString().Contains("BOOTX64.EFI") && log.ToString().Contains("kernel.elf"), "both files in confirmation");
    var folder = Path.Combine(root, "ChopOS");
    var targetElf = Path.Combine(folder, "kernel.elf");
    File.WriteAllText(deployed, "original");
    File.WriteAllText(folder, "blocked");
    Reject(() => two.Deploy(image, () => "F"), "No payloads replaced");
    Check(File.ReadAllText(deployed) == "original", "second staging failure preserves EFI");
    File.Delete(folder);
    Directory.CreateDirectory(targetElf);
    Reject(() => two.Deploy(image, () => "F"), "Incomplete deployment");
    Directory.Delete(targetElf);
    two.Deploy(image, () => "F");
    Check(File.ReadAllBytes(targetElf).SequenceEqual(File.ReadAllBytes(elf)) &&
        File.ReadAllBytes(image).SequenceEqual(File.ReadAllBytes(deployed)) && File.Exists(marker), "two verified files");
    var digest = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(elf));
    File.AppendAllText(targetElf, "bad");
    Reject(() => UsbDeployment.Verify(targetElf, digest, true), "SHA-256");
    var valid = File.ReadAllBytes(elf);
    foreach (int offset in new[] { 0, 4, 16, 18, 26, 32, 42, 56, 64, 72, 88, 105, 120, 136 })
    {
        var copy = valid.ToArray();
        copy[offset] ^= 127;
        File.WriteAllBytes(elf, copy);
        Reject(() => ImageValidation.Kernel(elf), "Invalid ELF64");
    }
    mock.Disk = device with { FileSystem = "exFAT" };
    job.Inspect(NativeTarget.Uefi, []);
    job.Deploy(image, () => "F");
    Check(!File.Exists(marker) && mock.Disk.Label == "CODEBOOT" && File.Exists(deployed), "format selected volume");
    mock.Disk = device with { Size = 50L << 30 };
    job.Inspect(NativeTarget.Uefi, []);
    job.Deploy(image, () => "F");
    Check(mock.Disk.Size == 30L << 30, "bounded replacement partition");
    mock.Fail = true;
    job.Inspect(NativeTarget.Uefi, []);
    Reject(() => job.Deploy(image, () => "F"), "format failed");
}
finally { work.Delete(true); }

sealed class MockStorage(Device initial) : IStorage
{
    public Device Disk = initial;
    public string[] Paths = [];
    public int Mutations;
    public bool Flushed, Fail;
    public Device Inspect(string drive, IEnumerable<string> protectedPaths)
    {
        Paths = protectedPaths.ToArray();
        return Disk;
    }
    public void Prepare(Device expected, Preparation operation, string? label)
    {
        if (Fail) throw new IOException("Format failed");
        if (Disk != expected) throw new IOException("Device changed");
        Mutations++;
        if (operation != Preparation.Preserve)
        {
            Directory.Delete(initial.Root, true);
            Directory.CreateDirectory(initial.Root);
        }
        Disk = Disk with { Label = label!, FileSystem = "FAT32",
            Size = operation == Preparation.ReplacePartition ? 30L << 30 : Disk.Size };
    }
    public void Flush(Device expected) => Flushed = true;
}
