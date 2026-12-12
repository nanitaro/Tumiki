// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Tumiki.Plugins;
using Tumiki.PluginUi;

namespace Tumiki.Ui.Tests;

/// <summary>
/// エディタの親の窓を、変わっていないのに動かさないこと。
/// 位置か大きさの付いた WM_WINDOWPOSCHANGING が届くと、JUCE 製のプラグインは、開いているメニューを閉じる。
/// </summary>
public sealed class PluginEditorHostTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void 別の窓のレイアウトでは_エディタの窓を動かさない(bool unaware) => WithHost(unaware, (host, child, other, moves) =>
    {
        var layouts = 0;
        host.LayoutUpdated += (_, _) => layouts++;
        moves.Clear();
        for (int i = 1; i <= 5; i++)
        {
            other.Text = new string('8', i);
            Pump();
        }
        Assert.True(layouts >= 5, $"レイアウトの知らせが届いていません ({layouts} 回)"); // 届いていなければ、このテストは何も確かめていない
        Assert.Empty(moves);
    });

    [Fact]
    public void 大きさを変えると_エディタの窓の大きさも変わる() => WithHost(false, (host, child, other, moves) =>
    {
        host.Width = 320;
        host.Height = 180;
        Pump();
        var dpi = VisualTreeHelper.GetDpi(host).DpiScaleX;
        var (width, height) = SizeOf(child);
        Assert.Equal(320 * dpi, width, 1.0);
        Assert.Equal(180 * dpi, height, 1.0);
        Assert.NotEmpty(moves);
    });

    [Fact]
    public void 外から大きさを変えようとしても_レイアウトの大きさのまま() => WithHost(false, (host, child, other, moves) =>
    {
        // 変わっていなければ SetWindowPos を呼び直さないので、HwndHost がその場で断ってくれることが前提
        var before = SizeOf(child);
        SetWindowPos(child, 0, 0, 0, 50, 40, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
        Assert.Equal(before, SizeOf(child));
    });

    static void WithHost(bool unaware, Action<PluginEditorHost, IntPtr, TextBlock, List<uint>> test)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            Window? window = null, otherWindow = null;
            try
            {
                var host = new PluginEditorHost(new FakeEditor(), 1f, unaware) { Width = 200, Height = 100 };
                // DPI 非対応の子を持てる窓にする (PluginEditorWindow と同じ)
                var previous = SetThreadDpiHostingBehavior(1);
                window = OffScreen(new Grid { Children = { host } });
                window.Show();
                SetThreadDpiHostingBehavior(previous);

                var text = new TextBlock { HorizontalAlignment = HorizontalAlignment.Left, Text = "0" };
                otherWindow = OffScreen(text);
                otherWindow.Show();

                var moves = new List<uint>();
                host.MessageHook += (IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled) =>
                {
                    if (msg == WM_WINDOWPOSCHANGING)
                    {
                        var flags = Marshal.PtrToStructure<WindowPos>(l).Flags;
                        if ((flags & (SWP_NOMOVE | SWP_NOSIZE)) != (SWP_NOMOVE | SWP_NOSIZE)) moves.Add(flags);
                    }
                    return IntPtr.Zero;
                };
                Pump();
                test(host, host.Handle, text, moves);
            }
            catch (Exception ex) { error = ex; }
            finally
            {
                window?.Close();
                otherWindow?.Close();
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "エディタの窓のテストが完了しませんでした。");
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    static Window OffScreen(UIElement content) => new()
    {
        Content = content,
        Width = 600,
        Height = 400,
        Left = -20000,
        Top = -20000,
        WindowStartupLocation = WindowStartupLocation.Manual,
        ShowActivated = false,
        ShowInTaskbar = false,
    };

    /// <summary>溜まっている処理 (レイアウトと、その後の窓の移動) を済ませる。</summary>
    static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    static (int Width, int Height) SizeOf(IntPtr hwnd)
    {
        Assert.True(GetWindowRect(hwnd, out var r));
        return (r.Right - r.Left, r.Bottom - r.Top);
    }

    sealed class FakeEditor : IPluginEditor
    {
        public bool CanResize => true;
        public event Action<int, int>? Resized { add { } remove { } }
        public (int Width, int Height) GetSize() => (200, 100);
        public void Attach(nint parentWindow, float scale) { }
        public void Detach() { }
        public void SetSize(int width, int height) { }
        public (int Width, int Height) ConstrainSize(int width, int height) => (width, height);
        public void SetScale(float scale) { }
        public void Idle() { }
        public void Dispose() { }
    }

    const int WM_WINDOWPOSCHANGING = 0x0046;
    const uint SWP_NOSIZE = 0x0001;
    const uint SWP_NOMOVE = 0x0002;
    const uint SWP_NOZORDER = 0x0004;
    const uint SWP_NOACTIVATE = 0x0010;

    [StructLayout(LayoutKind.Sequential)]
    readonly record struct WindowPos(IntPtr Hwnd, IntPtr After, int X, int Y, int Width, int Height, uint Flags);

    [StructLayout(LayoutKind.Sequential)]
    readonly record struct NativeRect(int Left, int Top, int Right, int Bottom);

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    static extern int SetThreadDpiHostingBehavior(int value);
}
