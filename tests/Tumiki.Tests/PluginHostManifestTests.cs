// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text;
using Tumiki.Plugins;

namespace Tumiki.Tests;

/// <summary>
/// ブリッジの実行ファイルの manifest の見張り。
/// x86 (32bit のプラグインを動かす側) は、requestedExecutionLevel を持たない: 持つと、Windows のレジストリとファイルの仮想化が無効になり、
/// 古い 32bit のプラグインが HKLM や Program Files に書く設定が、書き込み拒否で保存されない
/// (Synth1 DXi v1.07 は、Panel Size などを HKLM に保存する。一般ユーザーでは書けず、再起動しても戻った)。
/// x64 は仮想化の対象にならないので、既定 (asInvoker) のまま。
/// </summary>
public class PluginHostManifestTests
{
    static bool HasRequestedExecutionLevel(int bitness)
    {
        var path = PluginHostPaths.Executable(bitness);
        Assert.True(File.Exists(path), $"ブリッジの実行ファイルがありません: {path}");
        // manifest は、実行ファイルのリソースに、UTF-8 の文字列として入っている
        return Encoding.ASCII.GetString(File.ReadAllBytes(path)).Contains("requestedExecutionLevel", StringComparison.Ordinal);
    }

    [Fact]
    public void x86のブリッジは仮想化を有効にする_requestedExecutionLevelを持たない()
    {
        Assert.False(HasRequestedExecutionLevel(32), "x86 のブリッジの manifest に requestedExecutionLevel があると、レジストリの仮想化が無効になる (src/Tumiki.PluginHost/app.x86.manifest を確かめる)");
    }

    [Fact]
    public void x64のブリッジは既定の_manifestのまま()
    {
        Assert.True(HasRequestedExecutionLevel(64));
    }
}
