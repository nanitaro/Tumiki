// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Core.Devices;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

public sealed record ApiItem<T>(T Api, string Label);

/// <summary>デバイスの選択肢。Ref が null の項目は「マスターデバイス」や「なし」を表す。</summary>
public sealed record DeviceItem<T>(T? Ref, string Label) where T : class;

public static class ApiLabels
{
    public static string Of(AudioApi api) => api switch
    {
        AudioApi.WinMM => "WinMM (MME)",
        AudioApi.DirectSound => "DirectSound",
        AudioApi.WasapiShared => Strings.Api_WasapiShared,
        AudioApi.WasapiExclusive => Strings.Api_WasapiExclusive,
        AudioApi.WasapiLoopback => Strings.Api_WasapiLoopback,
        AudioApi.Asio => "ASIO",
        AudioApi.WasapiProcessLoopback => Strings.Api_WasapiProcessLoopback,
        _ => api.ToString(),
    };

    public static string Of(MidiApi api) => api switch
    {
        MidiApi.WinMM => "WinMM",
        MidiApi.WinRT => "WinRT (Windows.Devices.Midi)",
        _ => api.ToString(),
    };
}
