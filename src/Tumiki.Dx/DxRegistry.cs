// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Microsoft.Win32;

namespace Tumiki.Dx;

/// <summary>登録から見つけた DX / DXi 1 つ。</summary>
/// <param name="ClassId">CLSID ("{...}" の形)。</param>
/// <param name="Path">InprocServer32 の DLL。見つからなければ空。</param>
/// <param name="Is64BitView">64bit のレジストリで見つけたか (false なら 32bit 側だけにある)。</param>
public sealed record DxRegistration(string ClassId, string Name, string Path, bool IsInstrument, bool Is64BitView);

/// <summary>登録を読む口 (テストでは偽物に差し替える)。</summary>
public interface IDxRegistrySource
{
    /// <summary>HKCR の下の key (CakewalkPlugIns / MfxSoftSynths) にある CLSID と説明。</summary>
    IEnumerable<(string ClassId, string? Description)> Entries(string key);

    /// <summary>CLSID の InprocServer32 の既定値。view64 が true なら 64bit、false なら 32bit のレジストリを見る。</summary>
    string? ServerPath(string classId, bool view64);

    /// <summary>CLSID のキーの既定値 (クラスの名前)。</summary>
    string? ClassName(string classId);
}

/// <summary>
/// DX / DXi を、登録 (レジストリ) から探す。DLL は読み込まない (スキャンで落ちることがない)。
/// DX は HKCR\CakewalkPlugIns\{CLSID}、DXi は HKCR\MfxSoftSynths\{CLSID} に、説明 (Description) つきで登録される
/// (DXi 2 SDK の DllRegisterServer と同じ)。実体の DLL は HKCR\CLSID\{CLSID}\InprocServer32 で、64bit と 32bit の両方の表示を見る。
/// </summary>
public static class DxRegistry
{
    public const string EffectKey = "CakewalkPlugIns";
    public const string InstrumentKey = "MfxSoftSynths";

    public static IReadOnlyList<DxRegistration> Enumerate() => Enumerate(new WindowsRegistrySource());

    public static IReadOnlyList<DxRegistration> Enumerate(IDxRegistrySource source)
    {
        var result = new Dictionary<string, DxRegistration>(StringComparer.OrdinalIgnoreCase);
        // 同じ CLSID が両方にあれば、音源 (MfxSoftSynths) を優先する
        foreach (var (key, instrument) in new[] { (InstrumentKey, true), (EffectKey, false) })
        {
            foreach (var (rawId, description) in source.Entries(key))
            {
                if (!Guid.TryParse(rawId, out var guid)) continue;
                var id = guid.ToString("B").ToUpperInvariant();
                if (result.ContainsKey(id)) continue;
                var path64 = source.ServerPath(id, true);
                var path32 = source.ServerPath(id, false);
                // 64bit 側を優先する。32bit 側にしかないものは、ブリッジ (x86) で動かす
                var (path, view64) = !string.IsNullOrWhiteSpace(path64) ? (path64!, true)
                    : !string.IsNullOrWhiteSpace(path32) ? (path32!, false)
                    : ("", true);
                path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
                var name = !string.IsNullOrWhiteSpace(description) ? description!.Trim()
                    : source.ClassName(id)?.Trim() is { Length: > 0 } n ? n
                    : System.IO.Path.GetFileNameWithoutExtension(path);
                if (name.Length == 0) name = id;
                result[id] = new DxRegistration(id, name, path, instrument, view64);
            }
        }
        return [.. result.Values.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>本物のレジストリ。</summary>
    sealed class WindowsRegistrySource : IDxRegistrySource
    {
        public IEnumerable<(string ClassId, string? Description)> Entries(string key)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<(string, string?)>();
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var root = RegistryKey.OpenBaseKey(RegistryHive.ClassesRoot, view);
                    using var k = root.OpenSubKey(key);
                    if (k == null) continue;
                    foreach (var name in k.GetSubKeyNames())
                    {
                        if (!seen.Add(name)) continue;
                        using var sub = k.OpenSubKey(name);
                        list.Add((name, sub?.GetValue("Description") as string));
                    }
                }
                catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
                {
                    // 読めないキーは飛ばす
                }
            }
            return list;
        }

        public string? ServerPath(string classId, bool view64)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(RegistryHive.ClassesRoot, view64 ? RegistryView.Registry64 : RegistryView.Registry32);
                using var k = root.OpenSubKey($@"CLSID\{classId}\InprocServer32");
                return k?.GetValue("") as string;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                return null;
            }
        }

        public string? ClassName(string classId)
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var root = RegistryKey.OpenBaseKey(RegistryHive.ClassesRoot, view);
                    using var k = root.OpenSubKey($@"CLSID\{classId}");
                    if (k?.GetValue("") is string s && s.Length > 0) return s;
                }
                catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
                {
                }
            }
            return null;
        }
    }
}
