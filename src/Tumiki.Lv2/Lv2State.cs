// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Tumiki.Lv2.Interop;

namespace Tumiki.Lv2;

/// <summary>プラグインが預けた値 1 つ。番号 (URID) は、このプロセスの中だけのもの。</summary>
internal sealed record Lv2StateValue(uint Key, uint Type, uint Flags, byte[] Data);

/// <summary>
/// プラグインの状態 (制御ポートの値と、state 拡張でプラグインが預けた値)。保存したものも、プリセットも、この形にしてから反映する。
/// URID は起動するたびに変わるので、バイト列にするときは、キー・型・値の中の URID を URI で書き、読むときに今の番号へ直す。
/// </summary>
internal sealed class Lv2StateData
{
    const int Version = 1;
    const int MaxItems = 1_000_000;
    static readonly byte[] s_magic = "TLV2"u8.ToArray();

    /// <summary>キー (ポートの記号、またはパラメータの URI) と、プラグインの単位の値。</summary>
    public List<(string Key, double Value)> Controls { get; } = [];

    public List<Lv2StateValue> Values { get; } = [];

    public byte[] ToBytes()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8);
        writer.Write(s_magic);
        writer.Write(Version);
        writer.Write(Controls.Count);
        foreach (var (key, value) in Controls)
        {
            writer.Write(key);
            writer.Write(value);
        }
        var values = Values.Select(v => (Value: v, Key: Lv2Urid.Unmap(v.Key), Type: Lv2Urid.Unmap(v.Type))).Where(v => v.Key != null && v.Type != null).ToList();
        writer.Write(values.Count);
        foreach (var (value, key, type) in values)
        {
            writer.Write(key!);
            writer.Write(type!);
            writer.Write(value.Flags);
            writer.Write(value.Data.Length);
            writer.Write(value.Data);
            var ids = new List<(int Offset, string Uri)>();
            AtomUrids.Visit(value.Type, value.Data, offset =>
            {
                if (Lv2Urid.Unmap(BitConverter.ToUInt32(value.Data, offset)) is { } uri) ids.Add((offset, uri));
            });
            writer.Write(ids.Count);
            foreach (var (offset, uri) in ids)
            {
                writer.Write(offset);
                writer.Write(uri);
            }
        }
        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>壊れているものは InvalidDataException。</summary>
    public static Lv2StateData FromBytes(byte[] bytes)
    {
        try
        {
            using var reader = new BinaryReader(new MemoryStream(bytes), Encoding.UTF8);
            if (!reader.ReadBytes(4).AsSpan().SequenceEqual(s_magic)) throw new InvalidDataException("LV2 の状態ではありません");
            if (reader.ReadInt32() != Version) throw new InvalidDataException("新しい版の LV2 の状態です");
            var data = new Lv2StateData();
            for (int i = 0, count = ReadCount(reader); i < count; i++) data.Controls.Add((reader.ReadString(), reader.ReadDouble()));
            for (int i = 0, count = ReadCount(reader); i < count; i++)
            {
                var key = Lv2Urid.Map(reader.ReadString());
                var type = Lv2Urid.Map(reader.ReadString());
                var flags = reader.ReadUInt32();
                var length = reader.ReadInt32();
                if (length < 0 || length > bytes.Length) throw new InvalidDataException("LV2 の状態が壊れています");
                var value = reader.ReadBytes(length);
                if (value.Length != length) throw new InvalidDataException("LV2 の状態が壊れています");
                for (int j = 0, ids = ReadCount(reader); j < ids; j++)
                {
                    var offset = reader.ReadInt32();
                    var uri = reader.ReadString();
                    if (offset < 0 || offset > length - 4) throw new InvalidDataException("LV2 の状態が壊れています");
                    BitConverter.TryWriteBytes(value.AsSpan(offset), Lv2Urid.Map(uri));
                }
                data.Values.Add(new Lv2StateValue(key, type, flags, value));
            }
            return data;
        }
        catch (Exception ex) when (ex is EndOfStreamException or FormatException or ArgumentException)
        {
            throw new InvalidDataException("LV2 の状態が壊れています", ex);
        }
    }

    static int ReadCount(BinaryReader reader)
    {
        var count = reader.ReadInt32();
        return count is >= 0 and <= MaxItems ? count : throw new InvalidDataException("LV2 の状態が壊れています");
    }
}

/// <summary>atom の中の URID の位置を、入れ子までたどって探す。</summary>
internal static class AtomUrids
{
    const int MaxDepth = 32;

    public static void Visit(uint type, byte[] data, Action<int> found) => Body(type, data, 0, data.Length, found, 0);

    static uint Read(byte[] data, int offset) => BitConverter.ToUInt32(data, offset);

    static void Id(byte[] data, int offset, Action<int> found)
    {
        if (Read(data, offset) != 0) found(offset);
    }

    static int Next(int offset, uint size) => (int)Math.Min(int.MaxValue - 64, offset + (((long)size + 7) & ~7L));

    /// <param name="start">本体の先頭。</param>
    static void Body(uint type, byte[] data, int start, int size, Action<int> found, int depth)
    {
        if (depth > MaxDepth) return;
        var end = start + size;
        if (type == Urids.Urid)
        {
            if (size >= 4) Id(data, start, found);
        }
        else if (type == Urids.Literal)
        {
            if (size < 8) return;
            Id(data, start, found);
            Id(data, start + 4, found);
        }
        else if (type == Urids.Object || type == Urids.Resource || type == Urids.Blank)
        {
            if (size < 8) return;
            // Blank の ID は、URI の番号ではない
            if (type != Urids.Blank) Id(data, start, found);
            Id(data, start + 4, found);
            for (var p = start + 8; p + 16 <= end;) p = Property(data, p, end, found, depth);
        }
        else if (type == Urids.Property)
        {
            if (size >= 16) Property(data, start, end, found, depth);
        }
        else if (type == Urids.Tuple)
        {
            for (var p = start; p + 8 <= end;) p = Atom(data, p, end, found, depth);
        }
        else if (type == Urids.Vector)
        {
            if (size < 8) return;
            Id(data, start + 4, found);
            if (Read(data, start) == 4 && Read(data, start + 4) == Urids.Urid)
                for (var p = start + 8; p + 4 <= end; p += 4) Id(data, p, found);
        }
        else if (type == Urids.Sequence)
        {
            if (size < 8) return;
            Id(data, start, found);
            for (var p = start + 8; p + 16 <= end;) p = Atom(data, p + 8, end, found, depth);
        }
    }

    static int Property(byte[] data, int p, int end, Action<int> found, int depth)
    {
        Id(data, p, found);
        Id(data, p + 4, found);
        return Atom(data, p + 8, end, found, depth);
    }

    /// <summary>atom 1 つ (大きさ、型、本体)。次の位置を返す。</summary>
    static int Atom(byte[] data, int p, int end, Action<int> found, int depth)
    {
        var size = Read(data, p);
        Id(data, p + 4, found);
        if (size > end - p - 8) return end;
        Body(Read(data, p + 4), data, p + 8, (int)size, found, depth + 1);
        return Next(p + 8, size);
    }
}

public sealed unsafe partial class Lv2Plugin
{
    /// <summary>今の状態を書き出す。オーディオの処理を止めた状態で呼ぶ。</summary>
    public byte[] SaveState()
    {
        ObjectDisposedException.ThrowIf(_handle == null, this);
        var data = new Lv2StateData();
        foreach (var port in Info.Ports)
            if (port is { Type: Lv2PortType.Control, IsInput: true } && port.Designation != Lv2Uris.FreeWheeling) data.Controls.Add((port.Symbol, _controls[port.Index]));
        if (_state != null && _state->Save != null)
        {
            var handle = GCHandle.Alloc(data);
            try
            {
                var status = _state->Save(_handle, &Store, (void*)GCHandle.ToIntPtr(handle), (uint)(Lv2StateFlags.IsPod | Lv2StateFlags.IsPortable), _stateFeatures);
                if (status != Lv2StateStatus.Success) throw new InvalidOperationException($"プラグインが状態を書き出せませんでした (エラー {status})");
            }
            finally
            {
                handle.Free();
            }
        }
        else
        {
            // state 拡張がなければ、patch のパラメータの値は、ホストが覚えておくしかない
            foreach (var p in _properties) data.Controls.Add((p.Key, _propertyValues[p.PropertyIndex]));
        }
        return data.ToBytes();
    }

    /// <summary>状態を戻す。オーディオの処理を止めた状態で呼ぶ。</summary>
    public void LoadState(byte[] state) => ApplyState(Lv2StateData.FromBytes(state));

    /// <summary>プリセットを読み込む。オーディオの処理を止めた状態で呼ぶ。</summary>
    public void LoadPreset(Lv2PresetInfo preset) => ApplyState(Lv2Presets.Read(preset));

    internal void ApplyState(Lv2StateData data)
    {
        ObjectDisposedException.ThrowIf(_handle == null, this);
        if (data.Values.Count > 0 && _state != null && _state->Restore != null)
        {
            using var reader = new StateReader(data);
            var handle = GCHandle.Alloc(reader);
            try
            {
                var status = _state->Restore(_handle, &Retrieve, (void*)GCHandle.ToIntPtr(handle), 0, _stateFeatures);
                if (status != Lv2StateStatus.Success) throw new InvalidOperationException($"プラグインが状態を受け付けませんでした (エラー {status})");
            }
            finally
            {
                handle.Free();
            }
        }
        // プリセットの値は、復元でプラグインが書き換えた値より優先する
        foreach (var (key, value) in data.Controls)
        {
            if (!double.IsFinite(value)) continue;
            if (Info.Ports.FirstOrDefault(p => p.Type == Lv2PortType.Control && p.IsInput && p.Symbol == key) is { } port)
            {
                if (port.Designation != Lv2Uris.FreeWheeling) WriteControl(port.Index, (float)value);
            }
            else if (_properties.FirstOrDefault(p => p.Key == key) is { } property) SetValue(property, value);
        }
        // patch のパラメータの写しを、プラグインに聞き直す
        _requestProperties = _properties.Length > 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static int Store(void* handle, uint key, void* value, nuint size, uint type, uint flags)
    {
        try
        {
            if (GCHandle.FromIntPtr((nint)handle).Target is not Lv2StateData data || key == 0 || type == 0 || value == null && size > 0 || size > int.MaxValue / 4) return Lv2StateStatus.ErrorUnknown;
            // そのままコピーできない値 (中にポインターを持つもの) は、保存できない
            if ((flags & (uint)Lv2StateFlags.IsPod) == 0) return Lv2StateStatus.ErrorBadFlags;
            data.Values.RemoveAll(v => v.Key == key);
            data.Values.Add(new Lv2StateValue(key, type, flags, new ReadOnlySpan<byte>(value, (int)size).ToArray()));
            return Lv2StateStatus.Success;
        }
        catch
        {
            return Lv2StateStatus.ErrorUnknown;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void* Retrieve(void* handle, uint key, nuint* size, uint* type, uint* flags)
    {
        try
        {
            if (size != null) *size = 0;
            if (type != null) *type = 0;
            if (flags != null) *flags = 0;
            if (GCHandle.FromIntPtr((nint)handle).Target is not StateReader reader || reader.Find(key) is not { } value) return null;
            if (size != null) *size = (nuint)value.Data.Length;
            if (type != null) *type = value.Type;
            if (flags != null) *flags = value.Flags;
            return reader.Pointer(value);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>復元の間だけ、値をネイティブのメモリ (8 バイトの境界) に置く。</summary>
    sealed class StateReader(Lv2StateData data) : IDisposable
    {
        readonly NativeArena _memory = new();
        readonly Dictionary<uint, nint> _pointers = [];

        public Lv2StateValue? Find(uint key) => data.Values.Find(v => v.Key == key);

        public void* Pointer(Lv2StateValue value)
        {
            if (_pointers.TryGetValue(value.Key, out var p)) return (void*)p;
            // 文字列を 0 で終えずに預けたプラグインのために、後ろに 0 を足しておく
            var memory = (byte*)_memory.Allocate(value.Data.Length + 8);
            value.Data.CopyTo(new Span<byte>(memory, value.Data.Length));
            _pointers[value.Key] = (nint)memory;
            return memory;
        }

        public void Dispose() => _memory.Dispose();
    }
}
