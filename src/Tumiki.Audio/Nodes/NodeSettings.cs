// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Tumiki.Core.Devices;

namespace Tumiki.Audio.Nodes;

/// <summary>ノードの設定 (JsonObject) の読み書き。</summary>
public static class NodeSettings
{
    static readonly JsonSerializerOptions s_options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public static int GetInt(JsonObject s, string key, int defaultValue) =>
        s.TryGetPropertyValue(key, out var v) && v is JsonValue jv && jv.TryGetValue<int>(out var i) ? i : defaultValue;

    public static bool GetBool(JsonObject s, string key, bool defaultValue) =>
        s.TryGetPropertyValue(key, out var v) && v is JsonValue jv && jv.TryGetValue<bool>(out var b) ? b : defaultValue;

    public static double GetDouble(JsonObject s, string key, double defaultValue) =>
        s.TryGetPropertyValue(key, out var v) && v is JsonValue jv && jv.TryGetValue<double>(out var d) ? d : defaultValue;

    public static T? Get<T>(JsonObject s, string key) where T : class =>
        s.TryGetPropertyValue(key, out var v) && v != null ? v.Deserialize<T>(s_options) : null;

    public static void Set<T>(JsonObject s, string key, T? value)
    {
        s[key] = value == null ? null : JsonSerializer.SerializeToNode(value, s_options);
    }

    public static AudioDeviceRef? GetAudioDevice(JsonObject s) => Get<AudioDeviceRef>(s, "device");

    public static MidiDeviceRef? GetMidiDevice(JsonObject s) => Get<MidiDeviceRef>(s, "device");
}
