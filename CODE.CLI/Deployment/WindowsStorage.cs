using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace CODE.Deployment;

// All disk mutations are confined to the embedded Windows Storage provider.
// User input travels as JSON on stdin, never as PowerShell program text.
internal sealed class WindowsStorage : IStorage
{
    string? snapshot;
    Device? device;
    string[] roots = [];

    static string ProtectedDrive(string path)
    {
        var full = Path.GetFullPath(path);
        if (full.Length < 3 || !char.IsAsciiLetter(full[0]) || full[1] != ':' || full[2] != '\\')
            throw new IOException("USB builds require local drive paths.");
        for (string? current = full; current != null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("Cannot establish physical storage through a link or mount point: " + current);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return full[..1].ToUpperInvariant();
    }

    public Device Inspect(string drive, IEnumerable<string> protectedPaths)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("-bootusb requires a Windows host.");
        roots = protectedPaths.Select(ProtectedDrive).Distinct().ToArray();
        snapshot = Invoke(drive, "Inspect", null, null);
        return device = JsonSerializer.Deserialize<Device>(snapshot) ?? throw new IOException("Missing USB identity.");
    }

    public void Prepare(Device expected, Preparation operation, string? label) =>
        Checked(expected, operation.ToString(), label);
    public void Flush(Device expected) => Checked(expected, "Flush", null);

    void Checked(Device expected, string action, string? label)
    {
        if (device != expected || snapshot == null) throw new IOException("USB snapshot changed.");
        Invoke(expected.Drive, action, label, snapshot);
    }

    string Invoke(string drive, string action, string? label, string? expected)
    {
        using var resource = typeof(WindowsStorage).Assembly.GetManifestResourceStream("Storage.ps1")!;
        using var reader = new StreamReader(resource);
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardError = true,
            RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8,
            WorkingDirectory = Environment.SystemDirectory
        };
        start.Environment["PSModulePath"] = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\Modules");
        foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand",
            Convert.ToBase64String(Encoding.Unicode.GetBytes(reader.ReadToEnd())) })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        process.StandardInput.WriteLine(JsonSerializer.Serialize(new { drive, action, label, expected, roots }));
        process.StandardInput.Close();
        process.WaitForExit();
        var message = output.Result.Trim();
        if (process.ExitCode != 0)
            throw new IOException($"Windows USB {action} failed: {(message.Length > 0 ? message : error.Result)}");
        return message;
    }
}
