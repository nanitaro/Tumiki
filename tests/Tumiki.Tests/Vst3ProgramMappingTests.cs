// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Reflection;
using NAudio.Vst3;
using Tumiki.Plugins;

namespace Tumiki.Tests;

public class Vst3ProgramMappingTests
{
    // NAudio の公開メタデータ型は内部で構築されるため、テストではコンストラクターだけ呼ぶ。
    // 値の読み書きは行わず、ネイティブのプラグインを必要としない。
    static T Metadata<T>(params object?[] args) => (T)Activator.CreateInstance(typeof(T),
        BindingFlags.Instance | BindingFlags.NonPublic, null, args, null)!;

    static Vst3Parameter Parameter(uint id, string title = "Program", int unit = 0, bool program = true) =>
        Metadata<Vst3Parameter>(null, id, title, "", "", 127, 0d, unit,
            program ? Vst3ParameterFlags.IsProgramChange : (Vst3ParameterFlags)0);

    static Vst3ParameterCollection Parameters(params Vst3Parameter[] items) =>
        Metadata<Vst3ParameterCollection>((object)items.ToList());

    [Fact]
    public void 単一の音色パラメータは全チャンネルに共有する()
    {
        var program = Parameter(10);
        var (parameters, _) = Vst3ProgramMapping.Build(Parameters(Parameter(20, program: false), program), [], [],
            _ => throw new InvalidOperationException("単一の場合は問い合わせない"), new Dictionary<int, uint>());
        Assert.Equal(16, parameters.Length);
        Assert.All(parameters, p => Assert.Same(program, p));
    }

    [Fact]
    public void 明示的な対応が一部でもあれば残りを推測で埋めない()
    {
        var first = Parameter(10, "Ch 1");
        var second = Parameter(20, "Ch 2");
        var calls = new List<int>();
        var (parameters, _) = Vst3ProgramMapping.Build(Parameters(first, second), [], [], ch =>
        {
            calls.Add(ch);
            return ch == 5 ? second : null;
        }, new Dictionary<int, uint>());
        Assert.Equal(Enumerable.Range(0, 16), calls);
        Assert.Same(second, parameters[5]);
        Assert.All(parameters.Where((_, i) => i != 5), p => Assert.Null(p));
    }

    [Fact]
    public void 名前の番号をユニット名より優先し重複は先に宣言されたものを使う()
    {
        var first = Parameter(10, "CH 02", 1);
        var duplicate = Parameter(20, "Channel 2");
        var byUnit = Parameter(30, "Program", 2);
        var unknown = Parameter(40);
        var (parameters, _) = Vst3ProgramMapping.Build(Parameters(first, duplicate, byUnit, unknown),
            [Metadata<Vst3Unit>(1, -1, "Ch 1", -1), Metadata<Vst3Unit>(2, -1, "Channel 16", -1)], [],
            _ => null, new Dictionary<int, uint>());
        Assert.Same(first, parameters[1]);
        Assert.Same(byUnit, parameters[15]);
        Assert.All(parameters.Where((_, i) => i is not (1 or 15)), p => Assert.Null(p));
    }

    [Fact]
    public void 有効な番号がなければ宣言順で十六個まで使う()
    {
        var items = Enumerable.Range(0, 18).Select(i => Parameter((uint)i, i % 2 == 0 ? "Ch 0" : "Channel 17")).ToArray();
        var (parameters, _) = Vst3ProgramMapping.Build(Parameters(items), [], [], _ => null, new Dictionary<int, uint>());
        Assert.Equal(items.Take(16), parameters);
    }

    [Fact]
    public void 設定による上書きは最後に適用し無効な番号とIDを無視する()
    {
        var first = Parameter(10, "Ch 1");
        var second = Parameter(20, "Ch 2");
        var explicitParameter = Parameter(30, program: false);
        var (parameters, _) = Vst3ProgramMapping.Build(Parameters(first, second, explicitParameter), [], [],
            ch => ch == 0 ? first : null,
            new Dictionary<int, uint> { [0] = 20, [17] = 20, [1] = 30, [2] = 999, [16] = 20 });
        Assert.Same(explicitParameter, parameters[0]);
        Assert.Null(parameters[1]);
        Assert.Same(second, parameters[15]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void 音色名はユニットのリストと同じIDと唯一のリストの順に選ぶ(int scenario)
    {
        var parameter = Parameter(10, unit: 1);
        var unitList = Metadata<Vst3ProgramList>(99, "unit", new[] { "Unit" });
        var idList = Metadata<Vst3ProgramList>(10, "id", new[] { "Id" });
        var other = Metadata<Vst3ProgramList>(88, "other", new[] { "Other" });
        IReadOnlyList<Vst3ProgramList> lists = scenario switch
        {
            0 => [idList, unitList, other],
            1 => [other, idList],
            2 => [other],
            _ => [other, unitList],
        };
        var (_, names) = Vst3ProgramMapping.Build(Parameters(parameter),
            [Metadata<Vst3Unit>(1, -1, "Part", scenario == 0 ? 99 : -1)], lists,
            _ => null, new Dictionary<int, uint>());
        IReadOnlyList<string>? expected = scenario switch
        {
            0 => unitList.Programs,
            1 => idList.Programs,
            2 => other.Programs,
            _ => null,
        };
        Assert.All(names, actual => Assert.Same(expected, actual));
    }

    [Fact]
    public void 音色パラメータがなくても明示的な設定は使える()
    {
        var parameter = Parameter(10, program: false);
        var (parameters, _) = Vst3ProgramMapping.Build(Parameters(parameter), [], [],
            _ => throw new InvalidOperationException("候補がなければ問い合わせない"), new Dictionary<int, uint> { [3] = 10 });
        Assert.Same(parameter, parameters[2]);
        Assert.All(parameters.Where((_, i) => i != 2), p => Assert.Null(p));
    }
}
