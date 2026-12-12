// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Globalization;
using System.Text;

namespace Tumiki.Lv2.Turtle;

/// <summary>
/// Turtle (RDF の書式。LV2 のプラグインの説明) を読む。LV2 のバンドルに要る範囲は、Turtle 1.1 のほぼすべて。
/// ファイルは信用できないので、大きさ・入れ子・文の数に上限を付ける。URI の先を取りに行くことはない。
/// </summary>
public sealed class TurtleParser
{
    /// <summary>1 つのファイルの大きさの上限。</summary>
    public const int MaxFileBytes = 32 * 1024 * 1024;

    /// <summary>空白ノードとコレクションの入れ子の上限 (再帰で読むので、スタックを使い切らないように)。</summary>
    const int MaxDepth = 64;

    readonly string _text;
    readonly RdfGraph _graph;
    readonly Dictionary<string, string> _prefixes = new(StringComparer.Ordinal);
    readonly Dictionary<string, RdfTerm> _blanks = new(StringComparer.Ordinal);
    string _base;
    int _pos;
    int _depth;

    TurtleParser(string text, string baseUri, RdfGraph graph)
    {
        _text = text;
        _base = baseUri;
        _graph = graph;
    }

    /// <summary>ファイルを読んで、graph に足す。相対の URI は、ファイルの場所を基準にする。</summary>
    public static void ParseFile(string path, RdfGraph graph)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException($"ファイルがありません: {path}", path);
        if (info.Length > MaxFileBytes) throw new InvalidDataException($"Turtle のファイルが大きすぎます: {path}");
        try
        {
            Parse(File.ReadAllText(path, Encoding.UTF8), new Uri(info.FullName).AbsoluteUri, graph);
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException($"{info.Name}: {ex.Message}", ex);
        }
    }

    public static void Parse(string text, string baseUri, RdfGraph graph) => new TurtleParser(text, baseUri, graph).Run();

    void Run()
    {
        if (_text.Length > 0 && _text[0] == '﻿') _pos = 1;
        while (true)
        {
            SkipSpace();
            if (_pos >= _text.Length) return;
            ReadStatement();
        }
    }

    InvalidDataException Error(string message)
    {
        var line = 1;
        for (int i = 0; i < _pos && i < _text.Length; i++)
            if (_text[i] == '\n') line++;
        return new InvalidDataException($"{line} 行目: {message}");
    }

    char Peek(int ahead = 0) => _pos + ahead < _text.Length ? _text[_pos + ahead] : '\0';

    void SkipSpace()
    {
        while (_pos < _text.Length)
        {
            var c = _text[_pos];
            if (c is ' ' or '\t' or '\r' or '\n') _pos++;
            else if (c == '#')
                while (_pos < _text.Length && _text[_pos] is not ('\n' or '\r')) _pos++;
            else return;
        }
    }

    void Expect(char c)
    {
        SkipSpace();
        if (Peek() != c) throw Error($"「{c}」がありません");
        _pos++;
    }

    bool TryKeyword(string keyword, bool ignoreCase)
    {
        if (string.Compare(_text, _pos, keyword, 0, keyword.Length, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) != 0) return false;
        // 「base:foo」のような、接頭辞の付いた名前と取り違えない
        if (Peek(keyword.Length) is not (' ' or '\t' or '\r' or '\n' or '<')) return false;
        _pos += keyword.Length;
        return true;
    }

    void ReadStatement()
    {
        if (TryKeyword("@prefix", false)) { ReadPrefix(); Expect('.'); return; }
        if (TryKeyword("@base", false)) { ReadBase(); Expect('.'); return; }
        if (TryKeyword("PREFIX", true)) { ReadPrefix(); return; }
        if (TryKeyword("BASE", true)) { ReadBase(); return; }

        RdfTerm subject;
        if (Peek() == '[')
        {
            subject = ReadBlankProperties();
            SkipSpace();
            // 「[ … ] .」は、それだけで 1 つの文
            if (Peek() == '.') { _pos++; return; }
        }
        else subject = Peek() == '(' ? ReadCollection() : ReadResource();
        ReadPredicates(subject);
        Expect('.');
    }

    void ReadPrefix()
    {
        SkipSpace();
        var start = _pos;
        while (_pos < _text.Length && _text[_pos] != ':' && !char.IsWhiteSpace(_text[_pos])) _pos++;
        if (Peek() != ':') throw Error("接頭辞の名前が正しくありません");
        var name = _text[start.._pos];
        _pos++;
        SkipSpace();
        _prefixes[name] = ReadUriRef();
    }

    void ReadBase()
    {
        SkipSpace();
        _base = ReadUriRef();
    }

    void ReadPredicates(RdfTerm subject)
    {
        SkipSpace();
        while (true)
        {
            string predicate;
            if (Peek() == 'a' && (char.IsWhiteSpace(Peek(1)) || Peek(1) is '<' or '[')) { _pos++; predicate = Lv2Uris.RdfType; }
            else
            {
                var term = ReadResource();
                if (!term.IsUri) throw Error("述語が URI ではありません");
                predicate = term.Value;
            }

            while (true)
            {
                SkipSpace();
                _graph.Add(subject, predicate, ReadObject());
                SkipSpace();
                if (Peek() != ',') break;
                _pos++;
            }

            // 「;」は続けて書いてよく、文の終わりの前にあってもよい
            if (Peek() != ';') return;
            while (Peek() == ';')
            {
                _pos++;
                SkipSpace();
            }
            if (Peek() is '.' or ']' or '\0') return;
        }
    }

    RdfTerm ReadObject()
    {
        var c = Peek();
        switch (c)
        {
            case '[': return ReadBlankProperties();
            case '(': return ReadCollection();
            case '"' or '\'': return ReadString();
        }
        if (c is '+' or '-' || char.IsAsciiDigit(c) || c == '.' && char.IsAsciiDigit(Peek(1))) return ReadNumber();
        if (TryBoolean("true") || TryBoolean("false")) return new RdfTerm(RdfKind.Literal, _text[_pos - 1] == 'e' && _text[_pos - 2] == 'u' ? "true" : "false", Lv2Uris.XsdBoolean);
        return ReadResource();
    }

    bool TryBoolean(string word)
    {
        if (string.CompareOrdinal(_text, _pos, word, 0, word.Length) != 0) return false;
        var next = Peek(word.Length);
        if (char.IsLetterOrDigit(next) || next is ':' or '_' or '-') return false;
        _pos += word.Length;
        return true;
    }

    /// <summary>URI、接頭辞の付いた名前、名前の付いた空白ノード。</summary>
    RdfTerm ReadResource()
    {
        if (Peek() == '<') return RdfTerm.Uri(ReadUriRef());
        if (Peek() == '_' && Peek(1) == ':')
        {
            _pos += 2;
            var label = ReadLocalName();
            if (label.Length == 0) throw Error("空白ノードの名前がありません");
            if (!_blanks.TryGetValue(label, out var blank)) _blanks[label] = blank = new RdfTerm(RdfKind.Blank, _graph.NewBlank());
            return blank;
        }

        var start = _pos;
        while (_pos < _text.Length && (char.IsLetterOrDigit(_text[_pos]) || _text[_pos] is '_' or '-' or '.')) _pos++;
        if (Peek() != ':')
        {
            _pos = start;
            throw Error("URI か名前が要るところに、ほかの文字があります");
        }
        var prefix = _text[start.._pos];
        _pos++;
        if (!_prefixes.TryGetValue(prefix, out var ns)) throw Error($"接頭辞「{prefix}:」が決められていません");
        return RdfTerm.Uri(ns + ReadLocalName());
    }

    string ReadLocalName()
    {
        var start = _pos;
        StringBuilder? escaped = null;
        while (_pos < _text.Length)
        {
            var c = _text[_pos];
            if (c == '\\' && _pos + 1 < _text.Length)
            {
                escaped ??= new StringBuilder(_text, start, _pos - start, 64);
                escaped.Append(_text[_pos + 1]);
                _pos += 2;
                continue;
            }
            if (!(char.IsLetterOrDigit(c) || char.IsSurrogate(c) || c is '_' or '-' or ':' or '.' or '%')) break;
            // 名前の途中の「.」は名前の一部、最後の「.」は文の終わり
            if (c == '.')
            {
                var ahead = 1;
                while (Peek(ahead) == '.') ahead++;
                var next = Peek(ahead);
                if (!(char.IsLetterOrDigit(next) || next is '_' or '-' or ':' or '%' or '\\')) break;
            }
            escaped?.Append(c);
            _pos++;
        }
        return escaped?.ToString() ?? _text[start.._pos];
    }

    string ReadUriRef()
    {
        if (Peek() != '<') throw Error("「<」がありません");
        _pos++;
        var start = _pos;
        var end = _text.IndexOf('>', _pos);
        if (end < 0) throw Error("URI が閉じていません");
        var raw = _text[start..end];
        if (raw.AsSpan().ContainsAny("\n\r<\"")) throw Error("URI に使えない文字があります");
        _pos = end + 1;
        return Resolve(raw.Contains('\\') ? Unescape(raw) : raw);
    }

    string Resolve(string uri)
    {
        // スキームのあるものは、書かれたまま使う (System.Uri は書き方を直してしまい、DLL の中の URI と一致しなくなる)
        var colon = uri.IndexOf(':');
        if (colon > 0 && char.IsAsciiLetter(uri[0]) && uri.AsSpan(0, colon).IndexOfAnyExcept("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+-.") < 0) return uri;
        if (uri.Length == 0) return _base.Split('#')[0];
        if (uri[0] == '#') return _base.Split('#')[0] + uri;
        return Uri.TryCreate(_base, UriKind.Absolute, out var b) && Uri.TryCreate(b, uri, out var resolved) ? resolved.AbsoluteUri : uri;
    }

    string Unescape(string text)
    {
        var result = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '\\') { result.Append(text[i]); continue; }
            if (++i >= text.Length) throw Error("「\\」のあとに文字がありません");
            switch (text[i])
            {
                case 't': result.Append('\t'); break;
                case 'n': result.Append('\n'); break;
                case 'r': result.Append('\r'); break;
                case 'b': result.Append('\b'); break;
                case 'f': result.Append('\f'); break;
                case '"' or '\'' or '\\': result.Append(text[i]); break;
                case 'u' or 'U':
                    var digits = text[i] == 'u' ? 4 : 8;
                    if (i + digits >= text.Length || !uint.TryParse(text.AsSpan(i + 1, digits), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code) || !Rune.IsValid(code))
                        throw Error("文字の番号が正しくありません");
                    result.Append(new Rune(code).ToString());
                    i += digits;
                    break;
                default: throw Error($"「\\{text[i]}」は使えません");
            }
        }
        return result.ToString();
    }

    RdfTerm ReadString()
    {
        var quote = Peek();
        var isLong = Peek(1) == quote && Peek(2) == quote;
        _pos += isLong ? 3 : 1;
        var start = _pos;
        while (true)
        {
            if (_pos >= _text.Length) { _pos = start; throw Error("文字列が閉じていません"); }
            var c = _text[_pos];
            if (c == '\\') { _pos += 2; continue; }
            if (c == quote && (!isLong || Peek(1) == quote && Peek(2) == quote && Peek(3) != quote)) break;
            if (!isLong && c is ('\n' or '\r')) { _pos = start; throw Error("文字列が行の中で閉じていません"); }
            _pos++;
        }
        var raw = _text[start.._pos];
        _pos += isLong ? 3 : 1;
        var value = raw.Contains('\\') ? Unescape(raw) : raw;

        if (Peek() == '@')
        {
            var langStart = ++_pos;
            while (char.IsAsciiLetterOrDigit(Peek()) || Peek() == '-') _pos++;
            return new RdfTerm(RdfKind.Literal, value, null, _text[langStart.._pos]);
        }
        if (Peek() == '^' && Peek(1) == '^')
        {
            _pos += 2;
            SkipSpace();
            return new RdfTerm(RdfKind.Literal, value, ReadResource().Value);
        }
        return new RdfTerm(RdfKind.Literal, value);
    }

    RdfTerm ReadNumber()
    {
        var start = _pos;
        var type = Lv2Uris.XsdInteger;
        if (Peek() is '+' or '-') _pos++;
        while (char.IsAsciiDigit(Peek())) _pos++;
        // 「1.」の「.」は文の終わり。数字が続くときだけ、小数点
        if (Peek() == '.' && (char.IsAsciiDigit(Peek(1)) || Peek(1) is 'e' or 'E' && (char.IsAsciiDigit(Peek(2)) || Peek(2) is '+' or '-')))
        {
            type = Lv2Uris.XsdDecimal;
            _pos++;
            while (char.IsAsciiDigit(Peek())) _pos++;
        }
        if (Peek() is 'e' or 'E' && (char.IsAsciiDigit(Peek(1)) || Peek(1) is '+' or '-' && char.IsAsciiDigit(Peek(2))))
        {
            type = Lv2Uris.XsdDouble;
            _pos += 2;
            while (char.IsAsciiDigit(Peek())) _pos++;
        }
        var value = _text[start.._pos];
        if (!value.AsSpan().ContainsAnyInRange('0', '9')) { _pos = start; throw Error("数値が正しくありません"); }
        return new RdfTerm(RdfKind.Literal, value, type);
    }

    void Enter()
    {
        if (++_depth > MaxDepth) throw Error("入れ子が深すぎます");
    }

    RdfTerm ReadBlankProperties()
    {
        Enter();
        Expect('[');
        var blank = new RdfTerm(RdfKind.Blank, _graph.NewBlank());
        SkipSpace();
        if (Peek() != ']') ReadPredicates(blank);
        Expect(']');
        _depth--;
        return blank;
    }

    RdfTerm ReadCollection()
    {
        Enter();
        Expect('(');
        var nil = RdfTerm.Uri(Lv2Uris.RdfNil);
        RdfTerm? head = null, last = null;
        while (true)
        {
            SkipSpace();
            if (Peek() == ')') break;
            var node = new RdfTerm(RdfKind.Blank, _graph.NewBlank());
            _graph.Add(node, Lv2Uris.RdfFirst, ReadObject());
            if (last != null) _graph.Add(last, Lv2Uris.RdfRest, node);
            head ??= node;
            last = node;
        }
        _pos++;
        if (last != null) _graph.Add(last, Lv2Uris.RdfRest, nil);
        _depth--;
        return head ?? nil;
    }
}
