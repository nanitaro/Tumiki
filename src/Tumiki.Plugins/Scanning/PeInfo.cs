// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Plugins.Scanning;

/// <summary>PE ヘッダーの読み取り (プラグインを読み込まずにビット数を調べる)。</summary>
public static class PeInfo
{
    /// <summary>32 / 64 を返す。PE でない・ARM64 など対応していないものは 0。</summary>
    public static int GetBitness(string binaryPath)
    {
        try
        {
            using var stream = File.OpenRead(binaryPath);
            using var reader = new BinaryReader(stream);
            if (stream.Length < 0x40 || reader.ReadUInt16() != 0x5A4D) return 0; // 'MZ'
            stream.Position = 0x3C;
            var peOffset = reader.ReadInt32();
            if (peOffset < 0 || peOffset + 6 > stream.Length) return 0;
            stream.Position = peOffset;
            if (reader.ReadUInt32() != 0x00004550) return 0; // 'PE\0\0'
            return reader.ReadUInt16() switch
            {
                0x8664 => 64,
                0x014C => 32,
                _ => 0,
            };
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>DLL が、指定のどれかの名前の関数を輸出しているか (読み込まずに PE の輸出表だけを読む)。</summary>
    public static bool ExportsAny(string binaryPath, params string[] names)
    {
        try
        {
            using var stream = File.OpenRead(binaryPath);
            using var reader = new BinaryReader(stream);
            if (stream.Length < 0x40 || reader.ReadUInt16() != 0x5A4D) return false;
            stream.Position = 0x3C;
            var pe = reader.ReadInt32();
            stream.Position = pe + 4;
            reader.ReadUInt16();                      // machine
            var sectionCount = reader.ReadUInt16();
            stream.Position += 12;                    // 時刻、シンボル表の位置と数
            var optionalSize = reader.ReadUInt16();
            stream.Position += 2;                     // characteristics
            var optionalStart = stream.Position;
            var pe32Plus = reader.ReadUInt16() == 0x20B;
            stream.Position = optionalStart + (pe32Plus ? 112 : 96); // データディレクトリの先頭 = 輸出表
            var exportRva = reader.ReadUInt32();
            if (exportRva == 0) return false;

            var sections = new List<(uint Virtual, uint Size, uint Raw)>();
            stream.Position = optionalStart + optionalSize;
            for (int i = 0; i < sectionCount; i++)
            {
                stream.Position += 8;                 // 名前
                var virtualSize = reader.ReadUInt32();
                var virtualAddress = reader.ReadUInt32();
                var rawSize = reader.ReadUInt32();
                var rawPointer = reader.ReadUInt32();
                stream.Position += 16;
                sections.Add((virtualAddress, Math.Max(virtualSize, rawSize), rawPointer));
            }

            long ToOffset(uint rva)
            {
                foreach (var s in sections)
                    if (rva >= s.Virtual && rva < s.Virtual + s.Size) return s.Raw + (rva - s.Virtual);
                return -1;
            }

            var exportOffset = ToOffset(exportRva);
            if (exportOffset < 0) return false;
            stream.Position = exportOffset + 24;
            var nameCount = reader.ReadUInt32();
            stream.Position = exportOffset + 32;
            var namesOffset = ToOffset(reader.ReadUInt32());
            if (namesOffset < 0 || nameCount > 100_000) return false;

            for (uint i = 0; i < nameCount; i++)
            {
                stream.Position = namesOffset + i * 4;
                var nameOffset = ToOffset(reader.ReadUInt32());
                if (nameOffset < 0) continue;
                stream.Position = nameOffset;
                var bytes = new List<byte>(32);
                for (int b = reader.ReadByte(); b != 0 && bytes.Count < 256; b = reader.ReadByte()) bytes.Add((byte)b);
                if (names.Contains(System.Text.Encoding.ASCII.GetString(bytes.ToArray()))) return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>.vst3 (バンドルのフォルダまたは単体の DLL) から、実際のバイナリのパスを探す。</summary>
    public static string? ResolveVst3Binary(string path)
    {
        if (File.Exists(path)) return path;
        if (!Directory.Exists(path)) return null;
        var name = Path.GetFileName(path);
        foreach (var arch in new[] { "x86_64-win", "x86-win", "arm64ec-win", "arm64-win" })
        {
            var candidate = Path.Combine(path, "Contents", arch, name);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }
}
