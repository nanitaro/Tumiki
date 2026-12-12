// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Globalization;

namespace Tumiki.Lv2;

/// <summary>
/// 画面や MIDI から変えられる値 1 つ。LV2 には 2 通りある: 制御ポート (float 1 つ) と、patch:Set のメッセージで変えるパラメータ。
/// Key は、制御ポートなら記号 (lv2:symbol)、パラメータなら URI (記号に「:」は使えないので、重ならない)。
/// </summary>
public sealed class Lv2Parameter
{
    internal Lv2Parameter(string key, string name, Lv2ValueInfo info, double sampleRate, int portIndex, int propertyIndex, uint property, uint range)
    {
        Key = key;
        Name = name;
        PortIndex = portIndex;
        PropertyIndex = propertyIndex;
        Property = property;
        Range = range;
        // lv2:sampleRate の付いた範囲は、サンプルレートに対する割合
        Info = info.IsSampleRate ? info with { Minimum = info.Minimum * sampleRate, Maximum = info.Maximum * sampleRate, Default = info.Default * sampleRate } : info;
    }

    public string Key { get; }

    public string Name { get; }

    public Lv2ValueInfo Info { get; }

    /// <summary>制御ポートの番号。patch のパラメータなら -1。</summary>
    internal int PortIndex { get; }

    internal int PropertyIndex { get; }

    internal uint Property { get; }

    internal uint Range { get; }

    /// <summary>段の数 (段階のないものは 0)。</summary>
    public int Steps => Info.IsToggled ? 1
        : Info.IsEnumeration ? Info.ScalePoints.Count - 1
        : Info.IsInteger ? (int)Math.Clamp(Math.Round(Info.Maximum - Info.Minimum), 0, 1_000_000)
        : 0;

    bool UsesLogarithm => Info is { IsLogarithmic: true, Minimum: > 0 } && Info.Maximum > Info.Minimum;

    int NearestPoint(double value)
    {
        var best = 0;
        for (int i = 1; i < Info.ScalePoints.Count; i++)
            if (Math.Abs(Info.ScalePoints[i].Value - value) < Math.Abs(Info.ScalePoints[best].Value - value)) best = i;
        return best;
    }

    /// <summary>プラグインの単位の値を、0〜1 に直す。</summary>
    public double Normalize(double value)
    {
        if (!double.IsFinite(value) || Info.Maximum <= Info.Minimum) return 0;
        if (Info.IsToggled) return value > 0 ? 1 : 0;
        if (Info.IsEnumeration) return NearestPoint(value) / (double)(Info.ScalePoints.Count - 1);
        value = Math.Clamp(value, Info.Minimum, Info.Maximum);
        return UsesLogarithm ? Math.Log(value / Info.Minimum) / Math.Log(Info.Maximum / Info.Minimum) : (value - Info.Minimum) / (Info.Maximum - Info.Minimum);
    }

    /// <summary>0〜1 を、プラグインの単位の値に直す (段階のあるものは、いちばん近い段)。メモリを確保しない。</summary>
    public double Denormalize(double normalized)
    {
        if (double.IsNaN(normalized)) return Info.Default;
        normalized = Math.Clamp(normalized, 0, 1);
        if (Info.IsToggled) return normalized >= 0.5 ? 1 : 0;
        if (Info.IsEnumeration) return Info.ScalePoints[(int)Math.Round(normalized * (Info.ScalePoints.Count - 1))].Value;
        var value = UsesLogarithm ? Info.Minimum * Math.Pow(Info.Maximum / Info.Minimum, normalized) : Info.Minimum + normalized * (Info.Maximum - Info.Minimum);
        return Info.IsInteger ? Math.Round(value) : value;
    }

    /// <summary>画面に出す文字。</summary>
    public string Format(double value)
    {
        if (Info.IsEnumeration) return Info.ScalePoints[NearestPoint(value)] is { Label.Length: > 0 } point ? point.Label : Number(value);
        foreach (var point in Info.ScalePoints)
            if (point.Label.Length > 0 && Math.Abs(point.Value - value) < 1e-6) return point.Label;
        if (Info.IsToggled) return value > 0 ? "On" : "Off";
        return Info.Unit.Length > 0 ? $"{Number(value)} {Info.Unit}" : Number(value);
    }

    static string Number(double value) => value.ToString(Math.Abs(value) >= 1000 ? "0.#" : "0.###", CultureInfo.CurrentCulture);
}
