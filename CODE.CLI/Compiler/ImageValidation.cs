using System.Reflection.PortableExecutable;

namespace CODE.Compiler;

static class ImageValidation
{
    public static void Efi(string path)
    {
        using var reader = new PEReader(File.OpenRead(path));
        var headers = reader.PEHeaders;
        var pe = headers.PEHeader;
        if (pe == null || headers.CoffHeader.Machine != Machine.Amd64 || pe.Magic != PEMagic.PE32Plus ||
            pe.Subsystem != Subsystem.EfiApplication || pe.AddressOfEntryPoint == 0 ||
            pe.BaseRelocationTableDirectory.Size == 0 || pe.ImportTableDirectory.Size != 0 ||
            pe.DelayImportTableDirectory.Size != 0 || pe.ImportAddressTableDirectory.Size != 0 ||
            pe.ThreadLocalStorageTableDirectory.Size != 0 || headers.CorHeader != null ||
            !headers.SectionHeaders.Any(s => s.SectionCharacteristics.HasFlag(SectionCharacteristics.MemExecute)
                && pe.AddressOfEntryPoint >= s.VirtualAddress && pe.AddressOfEntryPoint < s.VirtualAddress + s.VirtualSize))
            throw new InvalidDataException("Expected a relocatable, import-free x64 EFI application");
    }

    // ELF64 little-endian section and symbol tables. Reject implicit compiler
    // support calls even when a relocatable link would permit unresolved symbols.
    public static void Elf(string path)
    {
        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(stream);
        if (reader.ReadUInt32() != 0x464c457f || reader.ReadByte() != 2 || reader.ReadByte() != 1)
            throw new InvalidDataException("Expected ELF64 little endian");
        stream.Position = 16;
        if (reader.ReadUInt16() != 1 || reader.ReadUInt16() != 62)
            throw new InvalidDataException("Expected x86-64 ELF relocatable object");
        stream.Position = 40;
        long table = reader.ReadInt64();
        stream.Position = 58;
        int width = reader.ReadUInt16(), count = reader.ReadUInt16();
        if (width != 64 || count == 0) throw new InvalidDataException("Unsupported ELF section table");
        for (int i = 1; i < count; i++)
        {
            stream.Position = table + i * width + 4;
            var type = reader.ReadUInt32();
            if ((reader.ReadUInt64() & 0x400) != 0 || type == 6)
                throw new InvalidDataException("TLS and dynamic sections require a runtime");
            if (type != 2) continue;
            stream.Position += 8;
            long offset = reader.ReadInt64(), size = reader.ReadInt64();
            int strings = reader.ReadInt32();
            stream.Position = table + strings * width + 24;
            long names = reader.ReadInt64();
            for (long symbol = offset + 24; symbol < offset + size; symbol += 24)
            {
                stream.Position = symbol;
                uint name = reader.ReadUInt32();
                stream.Position += 2;
                if (reader.ReadUInt16() != 0 || name == 0) continue;
                stream.Position = names + name;
                var bytes = new List<byte>();
                while (reader.ReadByte() is byte b && b != 0) bytes.Add(b);
                throw new InvalidDataException("Unresolved freestanding dependency: " + System.Text.Encoding.UTF8.GetString(bytes.ToArray()));
            }
        }
    }
}
