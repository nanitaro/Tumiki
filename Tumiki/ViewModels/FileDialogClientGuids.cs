// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.ViewModels;

/// <summary>Windows が記憶するダイアログのフォルダなどを、呼び出し元ごとに分ける識別子。</summary>
internal static class FileDialogClientGuids
{
    // 起動やノードの作り直しをまたいで使うため、値を変更・再生成しない。
    // ノードの個体やプラグイン製品では分けず、ノード種別と操作用途で共有する。
    public static readonly Guid Project = new("f1c56b97-d914-4610-a03e-322f00945080");
    public static readonly Guid PluginSearchFolder = new("46280154-7ab0-4f48-884a-5ab19abca91e");

    public static readonly Guid FilePlayerBrowse = new("0f9c8170-9162-4dde-8590-add97b66346d");
    public static readonly Guid MidiFilePlayerBrowse = new("c8d9c29e-688b-4853-b5e4-4e8541ecd0fe");
    public static readonly Guid FileRecorderBrowse = new("4ffb17eb-242a-4ffe-a2da-e30ad164bcea");
    public static readonly Guid MidiFileRecorderBrowse = new("72a7dfdd-8f8d-45df-833d-c9f39394abef");
    public static readonly Guid SoundFontBrowse = new("870ece5b-39a8-4b11-b691-e0b212d96745");

    public static readonly Guid Vst2PresetLoad = new("cc108baa-2abc-4721-8ff7-22d62098f98b");
    public static readonly Guid Vst3PresetLoad = new("692e4362-6058-4ee8-9c9f-2bbd9d8a8b1b");
    public static readonly Guid Vst2PresetSave = new("d910e37e-d6cb-4818-8e68-ac478dd94ab3");
    public static readonly Guid Vst3PresetSave = new("5bb34536-db23-4ab4-8704-90a89917365e");
    public static readonly Guid Vst2ProgramMapFile = new("208eb9ad-b4e7-4c37-9949-f58effaa8ff9");
    public static readonly Guid Vst3ProgramMapFile = new("fd412996-2b43-4be5-8c34-f518c44893b0");
    public static readonly Guid ClapPresetLoad = new("6e0f3b99-731a-4acc-86c8-9d4ae91f023c");
    public static readonly Guid ClapPresetSave = new("445e61a6-5004-4135-93b7-eac7f9c86541");
    public static readonly Guid ClapProgramMapFile = new("089b9cbe-361d-4fd0-a618-544909bda96e");
    public static readonly Guid DxPresetLoad = new("3b7d6a52-1c4e-4f0b-9a8e-6d2f5c1e7a40");
    public static readonly Guid DxPresetSave = new("a4e1c9d3-7b26-4e58-8f1a-2c9d0b6e3f71");
    public static readonly Guid DxProgramMapFile = new("5d82f0b7-e3a1-4c69-b7d4-91e6a2c8f053");
    public static readonly Guid Lv2PresetLoad = new("5597f889-4b4d-4f37-801e-937473a64247");
    public static readonly Guid Lv2PresetSave = new("d4b89638-2bef-48b4-8522-4ab6657c8f2e");
    public static readonly Guid Lv2ProgramMapFile = new("56020fca-4afd-4176-a4bb-18164befc310");

    public static Guid PresetLoad(string format) => format switch { "VST2" => Vst2PresetLoad, "CLAP" => ClapPresetLoad, "DX" => DxPresetLoad, "LV2" => Lv2PresetLoad, _ => Vst3PresetLoad };

    public static Guid PresetSave(string format) => format switch { "VST2" => Vst2PresetSave, "CLAP" => ClapPresetSave, "DX" => DxPresetSave, "LV2" => Lv2PresetSave, _ => Vst3PresetSave };

    public static Guid ProgramMapFile(string format) => format switch { "VST2" => Vst2ProgramMapFile, "CLAP" => ClapProgramMapFile, "DX" => DxProgramMapFile, "LV2" => Lv2ProgramMapFile, _ => Vst3ProgramMapFile };
}
