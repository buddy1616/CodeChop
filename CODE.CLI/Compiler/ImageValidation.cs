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

    // The same bounded, two-segment profile is enforced by Loader.uefi.code.
    public static void Kernel(string path, ulong? requested = null)
    {
        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(stream);
        ulong length = (ulong)stream.Length;
        void Require(bool ok, string field)
        {
            if (!ok) throw new InvalidDataException("Invalid ELF64 kernel " + field);
        }
        Require(length is >= 176 and <= 67108864, "size");
        Require(reader.ReadUInt32() == 0x464c457f && reader.ReadUInt32() == 0x10102, "identity");
        stream.Position = 16;
        Require(reader.ReadUInt16() == 2 && reader.ReadUInt16() == 62 && reader.ReadUInt32() == 1, "architecture");
        ulong entry = reader.ReadUInt64();
        Require(reader.ReadUInt64() == 64, "program table");
        ulong sections = reader.ReadUInt64();
        Require(reader.ReadUInt32() == 0 && reader.ReadUInt16() == 64 && reader.ReadUInt16() == 56 &&
            reader.ReadUInt16() == 2 && reader.ReadUInt16() == 64, "header");
        uint count = reader.ReadUInt16();
        Require(count is >= 2 and <= 128 && reader.ReadUInt16() < count &&
            sections % 8 == 0 && sections + count * 64UL == length && sections < length, "section table");
        ulong start = 0, end = 0, fileEnd = 176;
        for (int i = 0; i < 2; i++)
        {
            Require(reader.ReadUInt32() == 1 && reader.ReadUInt32() == (i == 0 ? 5u : 6u), "segment flags");
            ulong offset = reader.ReadUInt64(), address = reader.ReadUInt64();
            Require(reader.ReadUInt64() == address && address is >= 0x100000 and < 0x100000000 &&
                address % 4096 == 0 && offset % 4096 == 0 && offset >= fileEnd, "load address");
            ulong size = reader.ReadUInt64(), memory = reader.ReadUInt64();
            Require(reader.ReadUInt64() == 4096 && size > 0 && offset <= sections && size <= sections - offset &&
                size <= memory && memory <= 0x100000000UL - address, "segment bounds");
            if (i == 0)
            {
                start = address;
                Require((requested == null || requested == start) && entry >= start && entry < start + size, "entry");
            }
            else Require(address == end && address + memory - start <= 67108864, "segment layout");
            end = (address + memory + 4095) & ~4095UL;
            fileEnd = offset + size;
        }
        for (uint i = 0; i < count; i++)
        {
            stream.Position = (long)sections + 64L * i + 4;
            uint type = reader.ReadUInt32();
            Require((i == 0 ? type == 0 : type is 1 or 3 or 8) && (reader.ReadUInt64() & 0x400) == 0,
                "section type (relocations, dynamic linking and TLS unsupported)");
            stream.Position += 8;
            ulong offset = reader.ReadUInt64(), size = reader.ReadUInt64();
            Require(offset <= sections && (type == 8 || size <= sections - offset), "section bounds");
        }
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
