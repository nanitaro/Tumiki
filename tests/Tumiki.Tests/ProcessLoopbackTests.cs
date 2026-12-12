// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Diagnostics;
using NAudio.Wave;
using Tumiki.Audio.Devices;
using Tumiki.Audio.Devices.ProcessLoopback;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Devices;

namespace Tumiki.Tests;

/// <summary>
/// プロセスループバック: 対象の指定、プロセスの探し方 (作り物の一覧で)、実機での録音。
/// 実機の録音は、システム全体の音の経路を使うので、実プラグインのテストと同時に動かさない (同時だと、プラグインのテストがネイティブ側で落ちたことがある)。
/// </summary>
[Collection("Plugins")]
public sealed class ProcessLoopbackTests : IDisposable
{
    readonly string _folder;

    public ProcessLoopbackTests()
    {
        _folder = Path.Combine(AppContext.BaseDirectory, "ProcessLoopbackTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder) && Path.GetFullPath(_folder).StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
            Directory.Delete(_folder, recursive: true);
    }

    // ---- 対象の指定 ----

    [Theory]
    [InlineData(@"C:\Program Files\App\Chrome.EXE", "chrome.exe")]
    [InlineData("chrome", "chrome.exe")]
    [InlineData(" \"Foo.exe\" ", "foo.exe")]
    [InlineData("", "")]
    public void 実行ファイル名は_パスを除き小文字にして_exeを付ける(string input, string expected) =>
        Assert.Equal(expected, ProcessLoopbackTarget.NormalizeExecutable(input));

    [Fact]
    public void 対象の指定は_Idに書いて読み戻せる()
    {
        foreach (var target in new[]
        {
            ProcessLoopbackTarget.ExcludeSelf,
            ProcessLoopbackTarget.ForExecutable("Chrome"),
            ProcessLoopbackTarget.ForWindow("notepad.exe", "Notepad", "無題 | メモ帳 - a|b"), // タイトルに '|' が入っても読める
        })
        {
            var parsed = ProcessLoopbackTarget.TryParse(target.ToId());
            Assert.Equal(target, parsed);
            Assert.Equal(AudioApi.WasapiProcessLoopback, target.ToDeviceRef().Api);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("window:only-two|parts")]
    [InlineData("exe:")]
    [InlineData("何かの文字")]
    public void 読めない指定は_nullになる(string? id) => Assert.Null(ProcessLoopbackTarget.TryParse(id));

    [Fact]
    public void 対象の指定は_ノードの設定とプロジェクトの保存を通して戻る()
    {
        var target = ProcessLoopbackTarget.ForWindow("chrome.exe", "Chrome_WidgetWin_1", "動画 - YouTube");
        using var session = new Tumiki.Audio.Session.GraphSession();
        var node = session.AddNode(AudioInputNode.TypeId, 0, 0);
        var settings = (System.Text.Json.Nodes.JsonObject)node.Settings.DeepClone();
        NodeSettings.Set(settings, "device", target.ToDeviceRef());
        session.UpdateNodeSettings(node.Id, settings);

        var json = session.Save().ToJson();
        using var loaded = new Tumiki.Audio.Session.GraphSession();
        loaded.Load(Tumiki.Core.Project.ProjectDocument.FromJson(json));

        var device = NodeSettings.GetAudioDevice(loaded.Graph.FindNode(node.Id)!.Settings);
        Assert.Equal(AudioApi.WasapiProcessLoopback, device?.Api);
        Assert.Equal(target, ProcessLoopbackTarget.TryParse(device?.Id));
    }
    // ---- プロセスの探し方 (作り物の一覧) ----

    static readonly IReadOnlyList<ProcessEntry> Processes =
    [
        new(1, 0, "system.exe"),
        new(100, 1, "tumiki.exe"),
        new(110, 100, "tumiki.pluginhost.exe"),
        new(200, 1, "chrome.exe"),     // 根
        new(210, 200, "chrome.exe"),   // 子 (同じ名前)
        new(220, 210, "chrome.exe"),   // 孫
        new(230, 200, "gpu.exe"),
        new(300, 1, "chrome.exe"),     // もう 1 つの根
        new(400, 110, "chrome.exe"),   // Tumiki の木の中 (対象にしない)
    ];

    [Fact]
    public void 実行ファイル名の根は_親も同じ名前のものを除き_Tumikiの木は対象にしない()
    {
        Assert.Equal([200, 300], ProcessCatalog.FindRoots("Chrome", Processes, selfPid: 100));
        Assert.Empty(ProcessCatalog.FindRoots("firefox", Processes, selfPid: 100));
        Assert.Empty(ProcessCatalog.FindRoots("", Processes, selfPid: 100));
    }

    [Fact]
    public void 木に入っているかは_子孫をたどって調べ_輪になった親でも止まる()
    {
        Assert.True(ProcessCatalog.IsInTree(400, 100, Processes));
        Assert.True(ProcessCatalog.IsInTree(100, 100, Processes));
        Assert.False(ProcessCatalog.IsInTree(200, 100, Processes));

        // PID の再利用で、親が輪になった一覧でも、終わる
        IReadOnlyList<ProcessEntry> loop = [new(5, 6, "a.exe"), new(6, 5, "b.exe")];
        Assert.False(ProcessCatalog.IsInTree(5, 99, loop));
    }

    static readonly IReadOnlyList<WindowEntry> Windows =
    [
        new(1, 200, "chrome.exe", "Chrome_WidgetWin_1", "動画 - YouTube"),
        new(2, 300, "chrome.exe", "Chrome_WidgetWin_1", "メール"),
        new(3, 500, "notepad.exe", "Notepad", "無題"),
        new(4, 100, "tumiki.exe", "HwndWrapper", "Tumiki"),
    ];

    [Fact]
    public void ウィンドウは_実行ファイル名とクラスで探し_タイトルが一致するものを優先する()
    {
        var exact = ProcessLoopbackTarget.ForWindow("chrome.exe", "Chrome_WidgetWin_1", "メール");
        Assert.Equal(300, ProcessCatalog.FindWindow(exact, Windows, selfPid: 100)?.Pid);

        // タイトルが変わっていても (ブラウザのタブなど)、実行ファイル名とクラスで見つかる
        var changed = ProcessLoopbackTarget.ForWindow("chrome.exe", "Chrome_WidgetWin_1", "もう違うタイトル");
        Assert.Equal(200, ProcessCatalog.FindWindow(changed, Windows, selfPid: 100)?.Pid);

        Assert.Null(ProcessCatalog.FindWindow(ProcessLoopbackTarget.ForWindow("chrome.exe", "別のクラス", "メール"), Windows, selfPid: 100));
        Assert.Null(ProcessCatalog.FindWindow(ProcessLoopbackTarget.ForWindow("tumiki.exe", "HwndWrapper", "Tumiki"), Windows, selfPid: 100)); // 自分自身は対象にしない
    }

    [Fact]
    public void 録り方は_指定ごとに決まる()
    {
        var self = ProcessCatalog.Plan(ProcessLoopbackTarget.ExcludeSelf, Processes, Windows, selfPid: 100);
        Assert.True(self.Exclude);
        Assert.Equal([100], self.RootPids);

        var exe = ProcessCatalog.Plan(ProcessLoopbackTarget.ForExecutable("chrome"), Processes, Windows, selfPid: 100);
        Assert.False(exe.Exclude);
        Assert.Equal([200, 300], exe.RootPids);

        var window = ProcessCatalog.Plan(ProcessLoopbackTarget.ForWindow("notepad.exe", "Notepad", "無題"), Processes, Windows, selfPid: 100);
        Assert.Equal([500], window.RootPids);

        var none = ProcessCatalog.Plan(ProcessLoopbackTarget.ForExecutable("nothing"), Processes, Windows, selfPid: 100);
        Assert.True(none.IsWaiting);
    }

    // ---- 実機 ----

    [Fact]
    public void 実際のプロセスとウィンドウの一覧が取れる_自分自身は窓の一覧に出ない()
    {
        var processes = ProcessCatalog.Snapshot();
        var self = processes.Single(p => p.Pid == Environment.ProcessId);
        Assert.EndsWith(".exe", self.Executable);
        Assert.Contains(processes, p => p.Pid == self.ParentPid);

        var windows = ProcessCatalog.EnumerateWindows(processes, Environment.ProcessId);
        Assert.DoesNotContain(windows, w => w.Pid == Environment.ProcessId);
    }

    static bool CanCapture() => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);

    static void WaitUntil(Func<bool> condition, int timeoutMs)
    {
        var end = Environment.TickCount64 + timeoutMs;
        while (!condition() && Environment.TickCount64 < end) Thread.Sleep(50);
    }

    static float Drain(InputBus bus)
    {
        var buffer = new float[bus.Ring.AvailableFrames * bus.Channels];
        bus.Ring.Read(buffer);
        return buffer.Length == 0 ? 0 : buffer.Max(Math.Abs);
    }

    [Fact]
    public void Tumiki以外の録音は_エラーなく始まり_対象が見つからない実行ファイル名は待機する()
    {
        Assert.SkipUnless(CanCapture(), "プロセスループバックは Windows 10 2004 以降です");
        var ctx = new DeviceOpenContext(48000, 480, 20);

        using (var all = new ProcessLoopbackInputDevice(ProcessLoopbackTarget.ExcludeSelf.ToDeviceRef(), ctx))
        {
            all.Start();
            WaitUntil(() => all.Info?.StartsWith("録音中") == true || all.Info?.StartsWith("録音を始められません") == true, 15000);
            Assert.StartsWith("録音中", all.Info);
            Assert.Equal(2, all.Input!.Channels);
        }

        using var missing = new ProcessLoopbackInputDevice(ProcessLoopbackTarget.ForExecutable("no-such-app-for-tumiki-test").ToDeviceRef(), ctx);
        missing.Start();
        WaitUntil(() => missing.Info != "開始前", 5000);
        Assert.Contains("待機中", missing.Info);
        Assert.Null(missing.Error); // 待っているのはエラーではない
    }

    [Fact]
    public void 別のプロセスの音だけが_実行ファイル名の指定で入り_プロセスが終わると待機に戻る()
    {
        Assert.SkipUnless(CanCapture(), "プロセスループバックは Windows 10 2004 以降です");
        var powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        Assert.SkipUnless(File.Exists(powershell), "powershell.exe がありません");
        // 手元で powershell が動いていても (このテストを動かしているシェルなど) 紛れないよう、珍しい名前にコピーして使う
        var player = Path.Combine(_folder, "tumiki-loopback-test-player.exe");
        File.Copy(powershell, player);

        // 小さな音 (約 -30 dB) の 440 Hz を、別のプロセス (powershell) に鳴らさせる。鳴らすのは数秒
        var wav = Path.Combine(_folder, "tone.wav");
        // (System.Media.SoundPlayer は、float の WAV を鳴らせないので、16bit PCM にする)
        using (var writer = new WaveFileWriter(wav, new WaveFormat(48000, 16, 2)))
        {
            for (int i = 0; i < 48000 * 3; i++)
            {
                var s = (short)(0.03 * short.MaxValue * Math.Sin(2 * Math.PI * 440 * i / 48000.0));
                writer.WriteSample(s / 32768f);
                writer.WriteSample(s / 32768f);
            }
        }

        var ctx = new DeviceOpenContext(48000, 480, 20);
        using var device = new ProcessLoopbackInputDevice(ProcessLoopbackTarget.ForExecutable("tumiki-loopback-test-player").ToDeviceRef(), ctx);
        device.Start();
        WaitUntil(() => device.Info != "開始前", 5000);
        Assert.Contains("待機中", device.Info); // まだ動いていない

        // Tumiki (ここではテストを動かしているプロセス) の木の中のプロセスは、対象にしない決まりなので、
        // cmd の start で、木から離して起動する (start が起動したプロセスの親は、すぐ終わる cmd になる)
        var script = $"$p = New-Object Media.SoundPlayer '{wav}'; for ($i = 0; $i -lt 3; $i++) {{ $p.PlaySync() }}";
        var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
        using (var launcher = Process.Start(new ProcessStartInfo("cmd.exe", $"/c start \"\" /min \"{player}\" -NoProfile -EncodedCommand {encoded}")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        })!)
        {
            launcher.WaitForExit();
        }
        float peak = 0;
        WaitUntil(() =>
        {
            peak = Math.Max(peak, Drain(device.Input!));
            return peak > 0.01f;
        }, 20000);
        Assert.True(peak > 0.01f, $"別のプロセスの音が入りません (最大 {peak}, 状態: {device.Info})");
        Assert.StartsWith("録音中", device.Info);

        foreach (var running in Process.GetProcessesByName("tumiki-loopback-test-player"))
        {
            running.Kill(entireProcessTree: true);
            running.WaitForExit();
            running.Dispose();
        }
        WaitUntil(() => device.Info?.Contains("待機中") == true, 10000);
        Assert.Contains("待機中", device.Info);
    }
}
