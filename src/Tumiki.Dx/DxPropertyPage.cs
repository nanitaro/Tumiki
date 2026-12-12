// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Dx.Interop;

namespace Tumiki.Dx;

/// <summary>
/// DX / DXi のプロパティページ (IPropertyPage) を、ホストの窓の子として載せる。DX プラグインのエディタは、これが唯一の画面。
/// 画面スレッドから使う。
/// </summary>
public sealed unsafe class DxPropertyPage : IDisposable
{
    const uint SW_HIDE = 0;
    const uint SW_SHOW = 5;

    readonly DxPlugin _plugin;
    readonly DxPropertyPageSite _site = new();
    nint _page;
    bool _active;
    bool _disposed;

    DxPropertyPage(DxPlugin plugin, nint page)
    {
        _plugin = plugin;
        _page = page;
    }

    internal static DxPropertyPage? Create(DxPlugin plugin, Guid clsid)
    {
        var obj = DxModule.Create(plugin.Path, clsid, out _);
        if (obj == 0) return null;
        var page = Com.Query(obj, DxGuids.IID_IPropertyPage);
        Com.Release(obj);
        if (page == 0) return null;
        var result = new DxPropertyPage(plugin, page);
        try
        {
            // 大きさを問い合わせる前に、ページサイトを渡す (MFC のページは、サイトがないと正しい大きさを返さない。SDK の注意書きの 9 番)
            PropertyPageCalls.SetPageSite(page, result._site.AddRefPointer());
            var unknown = plugin.Unknown;
            var hr = PropertyPageCalls.SetObjects(page, 1, &unknown);
            if (hr < 0) throw new InvalidOperationException($"プロパティページにプラグインを渡せませんでした (0x{hr:X8})");
            PropPageInfo info = default;
            info.Size = (uint)sizeof(PropPageInfo);
            if (PropertyPageCalls.GetPageInfo(page, &info) >= 0)
            {
                result.Width = Math.Max(1, info.Width);
                result.Height = Math.Max(1, info.Height);
                result.Title = DxModule.TakeString(info.Title);
                DxModule.TakeString(info.DocString);
                DxModule.TakeString(info.HelpFile);
            }
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    /// <summary>ページの大きさ (ピクセル)。</summary>
    public int Width { get; private set; } = 400;

    public int Height { get; private set; } = 300;

    public string? Title { get; private set; }

    /// <summary>
    /// 親の窓に載せる。載せたあとで、実際のページの中身の大きさを測り、<see cref="Width"/> と <see cref="Height"/> を直す。
    /// GetPageInfo はダイアログの雛形の大きさを返すが、雛形が中身 (絵とつまみ) より大きいページがある (Cakewalk の Para-Q は、
    /// 雛形が 1.5 倍ほど大きく、右と下に何もない帯が出る)。そこで、ページの中の見えている子の窓をすべて囲む大きさにする
    /// (はみ出た部分は、ホストの窓の外で切れる)。
    /// 大きさが変わったら true を返す。大きさは、呼んだスレッドの DPI の扱い (画面のピクセル、または DPI 非対応のピクセル) で測る。
    /// </summary>
    public bool Attach(nint parent)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_active) return false;
        var before = Children(parent);
        var rect = new NativeRect { Left = 0, Top = 0, Right = Width, Bottom = Height };
        var hr = PropertyPageCalls.Activate(_page, parent, &rect, false);
        if (hr < 0) throw new InvalidOperationException($"プロパティページを開けませんでした (0x{hr:X8})");
        _active = true;
        PropertyPageCalls.Show(_page, SW_SHOW);

        // Activate で増えた子の窓が、ページの窓
        foreach (var page in Children(parent))
        {
            if (before.Contains(page) || !Native.GetWindowRect(page, out var r)) continue;
            var (w, h) = (r.Right - r.Left, r.Bottom - r.Top);
            if (w <= 0 || h <= 0) return false;
            // 中身 (見えている子の窓) を囲む大きさ。中身が小さすぎるとき (子の窓を使わず、ダイアログに直接描くページ) は、ページの大きさのまま
            int right = 0, bottom = 0;
            foreach (var control in Children(page))
            {
                if (!Native.IsWindowVisible(control) || !Native.GetWindowRect(control, out var c)) continue;
                right = Math.Max(right, c.Right - r.Left);
                bottom = Math.Max(bottom, c.Bottom - r.Top);
            }
            if (right >= w / 2 && bottom >= h / 2)
            {
                w = Math.Min(w, right);
                h = Math.Min(h, bottom);
            }
            if (w == Width && h == Height) return false;
            (Width, Height) = (w, h);
            return true;
        }
        return false;
    }

    static List<nint> Children(nint parent)
    {
        var list = new List<nint>();
        for (var h = Native.GetWindow(parent, Native.GW_CHILD); h != 0 && list.Count < 256; h = Native.GetWindow(h, Native.GW_HWNDNEXT)) list.Add(h);
        return list;
    }

    /// <summary>親の窓を壊す前に外す。何度呼んでもよい。</summary>
    public void Detach()
    {
        if (!_active || _page == 0) return;
        _active = false;
        ApplyIfDirty();
        PropertyPageCalls.Show(_page, SW_HIDE);
        PropertyPageCalls.Deactivate(_page);
    }

    /// <summary>画面スレッドから定期的に呼ぶ。ページが「変わった」と知らせてきたら、プラグインへ反映させる (Apply)。</summary>
    public void Idle() => ApplyIfDirty();

    void ApplyIfDirty()
    {
        if (_page == 0 || !_site.Dirty) return;
        _site.Dirty = false;
        if (PropertyPageCalls.IsPageDirty(_page) == HResult.S_OK) PropertyPageCalls.Apply(_page);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            Detach();
            // SetObjects(0, NULL) (プラグインを手放させる決まりの呼び方) は呼ばない。Hyper Canvas DXi は、これで必ず落ちる
            // (Deactivate の前でも、SetPageSite(0) の後でも、NULL の代わりに空の配列を渡しても落ちた)。呼ばなくても、
            // ページを Release すればプラグインの参照は戻る (Cakewalk の DX・Groove・Synth1 DXi・Hyper Canvas DXi で確かめた。DxProbe の --page-close)
            if (_page != 0) PropertyPageCalls.SetPageSite(_page, 0);
        }
        finally
        {
            Com.Clear(ref _page);
            _site.Dispose();
        }
        GC.KeepAlive(_plugin);
    }
}
