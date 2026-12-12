// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;

namespace Tumiki.Views;

internal sealed record WindowPlacement(double Left, double Top, double Width, double Height,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? AlwaysOnTop = null);

/// <summary>独立した窓の座標を覚える。窓ごとの最前面設定や全画面の扱いは、呼び出し側で決める。</summary>
internal static class WindowPlacementStore
{
    public static WindowPlacement? Restore(Window window, string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var placement = JsonSerializer.Deserialize<WindowPlacement>(File.ReadAllText(path));
            if (placement == null || placement.Width < window.MinWidth || placement.Height < window.MinHeight) return null;
            var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            // モニターが減ったときも、タイトルバーを掴める位置にあるものだけ戻す。
            if (!screen.Contains(new Point(placement.Left + 40, placement.Top + 20))) return null;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = placement.Left;
            window.Top = placement.Top;
            window.Width = placement.Width;
            window.Height = placement.Height;
            return placement;
        }
        catch
        {
            // 壊れていたら、既定の位置のまま。
            return null;
        }
    }

    public static void Save(string path, Rect bounds, bool? alwaysOnTop = null)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(new WindowPlacement(
                bounds.Left, bounds.Top, bounds.Width, bounds.Height, alwaysOnTop)));
        }
        catch
        {
            // 覚えられなくても、窓の動作には影響しない。
        }
    }
}
