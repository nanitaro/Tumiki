// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Interop;
using System.Windows.Threading;
using NAudio.Vst3;

namespace Tumiki.PluginHost;

/// <summary>
/// エディタの確認 (--probe-editor): VST3 のクラス 1 つを作り、エディタを見えない窓に載せて外すところまで行い、エディタを持つか (true / false) を標準出力へ出す。
/// 途中で落ちたり固まったりしたら、呼んだ側 (スキャン) が「不明」とみなす。
/// </summary>
internal static class EditorProbe
{
    // 載せる・外す・捨てるを続けて呼ぶと、プラグインが予約した処理が、捨てたあとのビューを触って落ちることがある (TDR Nova 2.2.0)。
    // 利用者がエディタを開いて閉じるときと同じように、間でメッセージを配る
    static readonly TimeSpan s_shown = TimeSpan.FromSeconds(1);
    static readonly TimeSpan s_settle = TimeSpan.FromSeconds(0.5);

    // 呼んだ側の時間切れ (15 秒) より長くする。本体が先に終わったときに、固まったまま残らないための備え
    static readonly TimeSpan s_lifetime = TimeSpan.FromSeconds(20);

    /// <summary>確認して、プロセスを終える (戻らない)。</summary>
    public static void Run(string path, string classId)
    {
        new Thread(() =>
        {
            Thread.Sleep(s_lifetime);
            Exit(3);
        }) { IsBackground = true, Name = "エディタの確認の見張り" }.Start();

        var thread = new Thread(() =>
        {
            try
            {
                var hasEditor = Probe(path, classId);
                Console.Out.Write("\n" + JsonSerializer.Serialize(hasEditor));
                Console.Out.Flush();
                Exit(0);
            }
            catch (Exception ex)
            {
                Console.Error.Write(ex.Message);
                Console.Error.Flush();
                Exit(1);
            }
        }) { Name = "エディタの確認" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
    }

    static bool Probe(string path, string classId)
    {
        // モジュールとプラグインは破棄しない。後始末で落ちて、確かめた結果を失わないように、このままプロセスを終える
        var module = Vst3Module.Load(path);
        var info = module.GetClasses().FirstOrDefault(c => c.IsAudioModule && c.ClassId == classId)
            ?? throw new InvalidOperationException($"クラス {classId} が見つかりません");
        var plugin = module.CreatePlugin(info, 48000, 1024, new Vst3PluginOptions { Realtime = true, AllowAnyChannelCount = true });

        var view = plugin.CreateView();
        if (view == null) return false;

        // WS_VISIBLE を付けないので、載せたエディタも画面には出ない
        const int popup = unchecked((int)0x80000000);
        using (var window = new HwndSource(new HwndSourceParameters("Tumiki.EditorProbe", 1200, 800) { WindowStyle = popup }))
        {
            view.AttachTo(window.Handle);
            Pump(s_shown);
            view.Detach();
            Pump(s_settle);
            view.Dispose();
            Pump(s_settle);
        }
        GC.KeepAlive(plugin);
        GC.KeepAlive(module);
        return true;
    }

    static void Pump(TimeSpan time)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = time };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    /// <summary>プラグインの DLL の後始末を動かさずに、すぐ終える。</summary>
    static void Exit(uint code) => TerminateProcess(GetCurrentProcess(), code);

    [DllImport("kernel32.dll")]
    static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll")]
    static extern bool TerminateProcess(nint process, uint exitCode);
}
