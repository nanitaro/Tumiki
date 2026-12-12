// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using Tumiki.Plugins;

namespace Tumiki.Tests;

/// <summary>
/// ブリッジの制御用のパイプが、別のユーザーや、起動したブリッジ以外のプロセスに設定を渡さないことを確かめる。
/// (既定の権限では Everyone と匿名が読み取りで繋げ、先に繋ぐと最初に送る設定を読めた、という指摘への対策)
/// </summary>
public class BridgeConnectionSecurityTests
{
    static string NewName() => $"TumikiTest_{Guid.NewGuid():N}";

    [Fact]
    public void パイプの権限は自分のユーザーだけで_Everyoneと匿名を含まない()
    {
        using var pipe = BridgeConnection.CreatePipe(NewName());
        var rules = pipe.GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToList();
        var me = WindowsIdentity.GetCurrent().User!;

        Assert.NotEmpty(rules);
        Assert.All(rules, r => Assert.Equal(me, r.IdentityReference));
        Assert.DoesNotContain(rules, r => r.IdentityReference.Equals(new SecurityIdentifier(WellKnownSidType.WorldSid, null)));
        Assert.DoesNotContain(rules, r => r.IdentityReference.Equals(new SecurityIdentifier(WellKnownSidType.AnonymousSid, null)));
    }

    [Fact]
    public void 同じ名前のパイプがすでにあれば作れない()
    {
        var name = NewName();
        using var first = BridgeConnection.CreatePipe(name);
        Assert.ThrowsAny<IOException>(() => BridgeConnection.CreatePipe(name));
    }

    [Fact]
    public async Task 起動したブリッジ以外のプロセスが繋ぐと_切断して待ち直す()
    {
        var name = NewName();
        using var server = BridgeConnection.CreatePipe(name);
        // 期待するプロセス ID は、自分 (テストのプロセス) ではないもの。テストのプロセスからの接続は割り込みになる
        var notMe = Environment.ProcessId + 1;
        var wait = Task.Run(() => BridgeConnection.WaitForClient(server, notMe, TimeSpan.FromSeconds(2)));

        using var intruder = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await intruder.ConnectAsync(5000, TestContext.Current.CancellationToken);

        // 切断されるので、読んでも何も来ない (0 バイトで終わる)
        var buffer = new byte[16];
        var read = await intruder.ReadAsync(buffer, TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(0, read);

        // 正規のブリッジが来ないまま時間切れになる
        Assert.False(await wait);
    }

    [Fact]
    public async Task 起動したブリッジのプロセスが繋ぐと受け入れる()
    {
        var name = NewName();
        using var server = BridgeConnection.CreatePipe(name);
        var wait = Task.Run(() => BridgeConnection.WaitForClient(server, Environment.ProcessId, TimeSpan.FromSeconds(5)));

        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(5000, TestContext.Current.CancellationToken);

        Assert.True(await wait);
        Assert.True(server.IsConnected);
    }

    [Fact]
    public async Task 割り込みを切ったあとも_次の接続を待ち続ける()
    {
        // 割り込みのあとに正規のブリッジが来る流れは、同じプロセスでは作れないので、
        // 割り込みを 2 回続けても、2 回とも受けて切る (1 回で諦めない) ことを確かめる
        var name = NewName();
        using var server = BridgeConnection.CreatePipe(name);
        var wait = Task.Run(() => BridgeConnection.WaitForClient(server, Environment.ProcessId + 1, TimeSpan.FromSeconds(3)));

        for (int i = 0; i < 2; i++)
        {
            using var intruder = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            await intruder.ConnectAsync(5000, TestContext.Current.CancellationToken);
            var read = await intruder.ReadAsync(new byte[1], TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Equal(0, read);
        }

        Assert.False(await wait);
    }
}
