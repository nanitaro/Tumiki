// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Project;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Session;

/// <summary>開くときに知らせる項目の種類。</summary>
public enum ProjectOpenIssueKind
{
    /// <summary>録音ノードが待機している (エンジンを動かすと、すぐ録音が始まる)。</summary>
    ArmedRecorder,

    /// <summary>OSC を、ネットワークのほかの機器からも受け取る (認証がないので、誰でも操作できる)。</summary>
    RemoteOsc,

    /// <summary>ネットワーク上のファイルを読み書きする (開いただけで、Windows の認証情報が送られることがある)。</summary>
    NetworkPath,
}

/// <summary>開くときに知らせる項目 1 つ。</summary>
public sealed record ProjectOpenIssue(ProjectOpenIssueKind Kind, string NodeName, string Detail);

/// <summary>
/// プロジェクトのファイルを開く前に、利用者に知らせるべき設定を探す。他人から受け取ったファイルでは、設定がそのまま効くと、
/// マイクの音を勝手に録ってネットワークの共有へ書く、OSC をネットワークへ開く、開いただけでネットワークの共有へ接続する、ということが起きる。
/// プラグインの読み込みは、別の仕組み (Tumiki.Plugins の PluginTrust) が止める。画面には依存しない。
/// </summary>
public static class ProjectOpenCheck
{
    /// <summary>「安全に開く」で、ネットワークのパスを読まないことにしたノードの設定に付ける印。</summary>
    public const string PathBlockedKey = "pathBlocked";

    /// <summary>利用者がファイルを選んだ (選び直した) ときに、パスを書き、読まない印を消す (利用者が自分で選んだものは、ネットワーク上でも使う)。</summary>
    public static void SetPath(JsonObject settings, string path)
    {
        settings["path"] = path;
        settings.Remove(PathBlockedKey);
    }

    static readonly HashSet<string> s_recorders = [FileRecorderNode.TypeId, MidiFileRecorderNode.TypeId];

    static readonly HashSet<string> s_fileNodes =
        [FilePlayerNode.TypeId, MidiFilePlayerNode.TypeId, SoundFontNode.TypeId, FileRecorderNode.TypeId, MidiFileRecorderNode.TypeId];

    /// <summary>
    /// ネットワークのパス (または、ふつうのローカルのファイルではないもの) か。危ない形を並べるのではなく、
    /// ドライブの絶対パス (C:\…、C:/…) と、ドライブを含まない相対パスだけを安全とみなし、それ以外はすべて確認の対象にする。
    /// 区切り文字を混ぜた UNC (\/server/…、/\server\…) は Windows が UNC に直し、\??\UNC\… は NT のパスとしてそのまま通るので、
    /// 先頭の \\ と // だけを見ると、すり抜ける (指摘を受けて直した)。URL (http:、file: など)、デバイスのパス (\\.\、\\?\)、
    /// ルート相対 (\music\…)、ドライブ相対 (C:a.wav) も含む。割り当てたドライブ (Z: など) は、文字列だけでは見分けられないので含めない。
    /// </summary>
    public static bool IsNetworkPath(string path)
    {
        var p = path.Trim().Trim('"').Replace('/', '\\');
        if (p.Length == 0) return false;
        if (p.Length >= 3 && char.IsAsciiLetter(p[0]) && p[1] == ':' && p[2] == '\\') return false; // ドライブの絶対パス
        return p[0] == '\\' || p.Contains(':');
    }

    /// <summary>
    /// URL か (http://…、file://… など、2 文字以上のスキーム)。ファイルのノードは URL を前提にしていないので、
    /// 利用者が選んだものでも読まない (Media Foundation に渡すと、その先へ接続しに行く)。C:\… は 1 文字なので URL ではない。
    /// </summary>
    public static bool IsUrl(string path)
    {
        var p = path.Trim().Trim('"');
        var colon = p.IndexOf(':');
        if (colon < 2 || !char.IsAsciiLetter(p[0])) return false;
        for (var i = 1; i < colon; i++)
        {
            if (!char.IsAsciiLetterOrDigit(p[i]) && p[i] is not ('+' or '.' or '-')) return false;
        }
        return true;
    }

    /// <summary>知らせる項目をすべて集める (全パッチと、サブグラフの中まで)。</summary>
    public static IReadOnlyList<ProjectOpenIssue> Find(ProjectDocument document)
    {
        var issues = new List<ProjectOpenIssue>();
        if (document.Control.OscEnabled && document.Control.OscAllowRemote)
            issues.Add(new ProjectOpenIssue(ProjectOpenIssueKind.RemoteOsc, "", string.Format(Strings.Session_UdpPort, document.Control.OscPort)));
        foreach (var (typeId, name, settings) in EnumerateNodes(document))
        {
            var path = settings["path"]?.GetValue<string>() ?? "";
            if (s_recorders.Contains(typeId) && settings["armed"]?.GetValue<bool>() == true)
                issues.Add(new ProjectOpenIssue(ProjectOpenIssueKind.ArmedRecorder, name, path));
            if (s_fileNodes.Contains(typeId) && IsNetworkPath(path) && settings[PathBlockedKey]?.GetValue<bool>() != true)
                issues.Add(new ProjectOpenIssue(ProjectOpenIssueKind.NetworkPath, name, path));
        }
        // 同じノードが、今のグラフとパッチの両方に入っていることがあるので、まとめる
        return [.. issues.Distinct()];
    }

    /// <summary>
    /// 安全な形に書き換える (その場で)。録音の待機を解き、OSC はこのパソコンの中だけにし、ネットワークのパスには読まない印を付ける
    /// (パスは残す。設定欄でファイルを選び直せば使える)。
    /// </summary>
    public static void MakeSafe(ProjectDocument document)
    {
        document.Control.OscAllowRemote = false;
        foreach (var (typeId, _, settings) in EnumerateNodes(document))
        {
            if (s_recorders.Contains(typeId) && settings["armed"] is not null) settings["armed"] = false;
            if (s_fileNodes.Contains(typeId) && IsNetworkPath(settings["path"]?.GetValue<string>() ?? "")) settings[PathBlockedKey] = true;
        }
    }

    /// <summary>
    /// すべてのノード (今のグラフ、全パッチ、サブグラフの中) の種類・名前・設定。設定は、元の <see cref="JsonObject"/> そのもの
    /// (書き換えると、ドキュメントに反映される)。サブグラフの中は、設定の nodes (<see cref="SubgraphDefinition"/> と同じ形) をたどる。
    /// </summary>
    public static IEnumerable<(string TypeId, string Name, JsonObject Settings)> EnumerateNodes(ProjectDocument document)
    {
        foreach (var node in document.Nodes.Concat(document.Patches.SelectMany(p => p.Nodes)))
        {
            foreach (var item in Expand(node.TypeId, node.Name, node.Settings, 0)) yield return item;
        }
    }

    /// <summary>入れ子にできるサブグラフの深さの上限 (細工したファイルで、深く潜らないように)。</summary>
    const int MaxDepth = 32;

    static IEnumerable<(string, string, JsonObject)> Expand(string typeId, string name, JsonObject settings, int depth)
    {
        yield return (typeId, name, settings);
        if (typeId != SubgraphNode.TypeId || depth >= MaxDepth || settings["nodes"] is not JsonArray inner) yield break;
        foreach (var item in inner)
        {
            if (item is not JsonObject child || child["settings"] is not JsonObject childSettings) continue;
            var childType = GetString(child, "typeId");
            foreach (var nested in Expand(childType, GetString(child, "name"), childSettings, depth + 1)) yield return nested;
        }
    }

    static string GetString(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
}
