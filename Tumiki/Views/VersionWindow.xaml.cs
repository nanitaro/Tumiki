// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media.Imaging;
using Tumiki.Core.Localization;
using Tumiki.Resources;

namespace Tumiki.Views;

public partial class VersionWindow : Window
{
    public VersionWindow()
    {
        InitializeComponent();
        // 高 DPI でも鮮明に表示できるよう、ICO 内の 256×256 フレームを使用する。
        using (var iconStream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Tumiki.ico")).Stream)
        {
            var decoder = new IconBitmapDecoder(iconStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var icon = decoder.Frames.First(frame => frame.PixelWidth == 256 && frame.PixelHeight == 256);
            icon.Freeze();
            _appIcon.Source = icon;
        }
        // SDK が付加するコミット ID は表示せず、設定されたバージョンを表示する。
        _versionText.Text = typeof(VersionWindow).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
            ?? Strings.Common_Unknown;
        _licenseText.Text = ReadNotice("LICENSE");
        ShowThirdPartyNotice(ReadNotice("THIRD-PARTY-NOTICES.txt"));
    }

    void ShowThirdPartyNotice(string notice)
    {
        var document = _thirdPartyText.Document;
        document.Blocks.Clear();
        TableRowGroup? rows = null;
        foreach (var line in notice.Replace("\r\n", "\n").Split('\n'))
        {
            if (line.StartsWith("コンポーネント") || line.StartsWith("Component ") || rows != null && !string.IsNullOrWhiteSpace(line))
            {
                // 通知ファイルの表は、2 個以上の空白で列を区切る。
                var columns = Regex.Split(line, @" {2,}", RegexOptions.None, TimeSpan.FromSeconds(1));
                if (columns.Length == 3)
                {
                    if (rows == null)
                    {
                        var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 8, 0, 8) };
                        table.Columns.Add(new TableColumn { Width = new GridLength(3, GridUnitType.Star) });
                        table.Columns.Add(new TableColumn { Width = new GridLength(2, GridUnitType.Star) });
                        table.Columns.Add(new TableColumn { Width = new GridLength(3, GridUnitType.Star) });
                        rows = new TableRowGroup();
                        table.RowGroups.Add(rows);
                        document.Blocks.Add(table);
                    }
                    var row = new TableRow();
                    foreach (var column in columns)
                        row.Cells.Add(new TableCell(CreateNoticeParagraph(column)) { Padding = new Thickness(4) });
                    if (rows.Rows.Count == 0) row.FontWeight = FontWeights.Bold;
                    rows.Rows.Add(row);
                    continue;
                }
            }
            rows = null;
            document.Blocks.Add(CreateNoticeParagraph(line));
        }
    }

    Paragraph CreateNoticeParagraph(string text)
    {
        var paragraph = new Paragraph { Margin = new Thickness(0) };
        var offset = 0;
        // 英語の文では、ファイル名のすぐ後ろに文末のピリオドが来るので、末尾の「.」は名前に含めない。
        foreach (Match match in Regex.Matches(text, @"licenses/[A-Za-z0-9_.-]*[A-Za-z0-9_-]|\bLICENSE\b",
                     RegexOptions.None, TimeSpan.FromSeconds(1)))
        {
            paragraph.Inlines.Add(new Run(text[offset..match.Index]));
            var fileName = match.Value;
            var link = new Hyperlink(new Run(fileName)) { ToolTip = string.Format(Strings.Version_ShowFile, fileName) };
            link.Click += (_, _) => ShowLicense(fileName);
            paragraph.Inlines.Add(link);
            offset = match.Index + match.Length;
        }
        paragraph.Inlines.Add(new Run(text[offset..]));
        return paragraph;
    }

    void ShowLicense(string fileName)
    {
        var viewer = new Window
        {
            Title = fileName,
            Owner = this,
            Width = 800,
            Height = 600,
            MinWidth = 400,
            MinHeight = 300,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Content = new TextBox
            {
                Text = ReadNotice(fileName),
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(12)
            }
        };
        // 別ウィンドウでも、本文のテキストカーソルをスクロールバーに引き継がせない。
        viewer.Resources.Add(typeof(ScrollBar), Resources[typeof(ScrollBar)]);
        viewer.ShowDialog();
    }

    static string ReadNotice(string fileName)
    {
        try
        {
            return File.ReadAllText(UiLanguage.LocalizedDocument(Path.Combine(AppContext.BaseDirectory, fileName), CultureInfo.CurrentUICulture));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return string.Format(Strings.Common_LicenseFileMissing, fileName);
        }
    }
}
