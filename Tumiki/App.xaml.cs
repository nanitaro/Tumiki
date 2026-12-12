// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Windows;
using System.IO;
using Tumiki.Core.Localization;
using Tumiki.Core.Logging;

namespace Tumiki;

public partial class App : Application
{
    public App()
    {
        // 表示言語は、文言を読む前 (ノードの種類の登録や、画面を作る前) に決める
        UiLanguage.ApplySaved();

        // ノード一覧を作る前に、プラグインのノードの種類を登録しておく
        Tumiki.Plugins.PluginNodes.Register();

        AppLog.Initialize();

        // テキストボックスは、欄から抜けたときに加えて、Enter でも反映する (すべての窓の欄に効かせる)
        Views.TextBoxEnterCommit.Register();

        // ログ (オンのときだけ書く)。別のスレッドの例外も、落ちる前に残す
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            AppLog.Error("例外", $"処理されなかった例外 (終了={e.IsTerminating})", e.ExceptionObject as Exception);
            AppLog.Shutdown();
        };
        TaskScheduler.UnobservedTaskException += (_, e) => AppLog.Warning("例外", $"監視されなかったタスクの例外: {e.Exception.GetBaseException().Message}");

        // 処理されなかった例外で落ちる前に、今の状態を自動保存に残す (落ちること自体は止めない)。
        // 別のスレッドの例外では、グラフを画面スレッドからしか触れないので保存しない (定期の自動保存で補う)
        DispatcherUnhandledException += (_, e) =>
        {
            AppLog.Error("例外", "画面スレッドの処理されなかった例外", e.Exception);
            try { (MainWindow?.DataContext as ViewModels.MainViewModel)?.EmergencySave(); }
            catch { }
        };
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        AppLog.Info("アプリ", $"起動: Tumiki {typeof(App).Assembly.GetName().Version}、{Environment.OSVersion}、.NET {Environment.Version}、pid {Environment.ProcessId}");

        // 同意ダイアログが閉じた時点では、まだメイン画面を作っていない。
        // 既定の OnLastWindowClose だと、このタイミングでアプリが終了する。
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        if (!EnsureWindowsSdkTermsAccepted())
        {
            Shutdown();
            return;
        }

        MainWindow = new MainWindow();
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        MainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        AppLog.Info("アプリ", "終了します");
        AppLog.Shutdown();
        base.OnExit(e);
    }

    static bool EnsureWindowsSdkTermsAccepted()
    {
        const string termsVersion = "10.0.19041.87";
        var acceptancePath = Path.Combine(AppContext.BaseDirectory, "UserData", "windows-sdk-terms-accepted.txt");
        try
        {
            if (File.Exists(acceptancePath) && File.ReadAllText(acceptancePath).Trim() == termsVersion)
                return true;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        var dialog = new Views.WindowsSdkTermsWindow();
        if (dialog.ShowDialog() != true)
            return false;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(acceptancePath)!);
            File.WriteAllText(acceptancePath, termsVersion + Environment.NewLine);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        return true;
    }
}
