using System.Text.Json.Nodes;
using NexNet.Interop.Hosts;
using NexNet.Interop.Tests.Fake;
using NexNet.InteropServer;
using NexNet.TestNexus.Interop;

namespace NexNet.Interop.Tests;

/// <summary>
/// Op <c>tryInvoke</c> (control protocol section 6.5.1): the try result object as the runner reads and writes it, and
/// the request the remote driver frames for a generated remote proxy's <c>Try</c> member, end to end through the fake
/// host and a C# client.
/// </summary>
public class TryInvokeTests
{
    private const double Wait = 10;

    private static readonly LanguageHostOptions Options = new() { RegisterLanguage = false };

    [Test]
    public async Task TryResultObject_IsReadWithEveryMember()
    {
        var json = (JsonObject)JsonNode.Parse("""
            {"state":4,"name":"Disconnected","result":null,
             "error":{"code":null,"remoteType":null,"remoteMessage":null,"size":null,"limit":null,"cause":null},
             "disconnectReason":"SocketError","thrown":{"kind":"Canceled","message":"gone"}}
            """)!;

        var result = RemoteTryResult.FromJson(json);

        await Assert.That(result.State).IsEqualTo(4);
        await Assert.That(result.Name).IsEqualTo("Disconnected");
        await Assert.That(result.IsSuccess).IsFalse();
        await Assert.That(result.Result).IsNull();
        await Assert.That(result.Error).IsNotNull();
        await Assert.That(result.DisconnectReason).IsEqualTo("SocketError");
        await Assert.That(result.ThrownKind).IsEqualTo("Canceled");
        await Assert.That(result.RemoteErrorCode).IsNull();
        await Assert.That(result.ToString()).IsEqualTo("Disconnected (SocketError)");
    }

    [Test]
    public async Task TryResultObject_RemoteErrorDetails_AreRead()
    {
        var result = RemoteTryResult.FromJson((JsonObject)JsonNode.Parse("""
            {"state":1,"name":"RemoteError","result":null,
             "error":{"code":42,"remoteType":"X.Y","remoteMessage":"boom","size":null,"limit":null,"cause":null},
             "disconnectReason":null,"thrown":{"kind":"RemoteInvocation","message":"boom","detail":{"code":42}}}
            """)!);

        await Assert.That(result.RemoteErrorCode).IsEqualTo(42);
        await Assert.That(result.RemoteExceptionType).IsEqualTo("X.Y");
        await Assert.That(result.RemoteMessage).IsEqualTo("boom");
        await Assert.That(result.ThrownKind).IsEqualTo("RemoteInvocation");
        await Assert.That(result.DisconnectReason).IsNull();
    }

    [Test]
    public async Task TryResultObject_WithoutStateOrName_IsRefused()
    {
        await Assert.ThrowsExactlyAsync<ArgumentException>(
            () => Task.FromResult(RemoteTryResult.FromJson(new JsonObject { ["name"] = "Success" })));
        await Assert.ThrowsExactlyAsync<ArgumentException>(
            () => Task.FromResult(RemoteTryResult.FromJson(new JsonObject { ["state"] = 0 })));
    }

    [Test]
    public async Task TryResultObject_RoundTripsThroughToJson()
    {
        var original = new RemoteTryResult(6, "TooLarge", null,
            new JsonObject { ["code"] = null, ["remoteType"] = null, ["remoteMessage"] = null, ["size"] = 10, ["limit"] = 5, ["cause"] = null },
            null, new JsonObject { ["kind"] = "TooLarge", ["message"] = "big" });

        var json = original.ToJson();
        foreach (var member in new[] { "state", "name", "result", "error", "disconnectReason", "thrown" })
            await Assert.That(json.ContainsKey(member)).IsTrue().Because(member);

        var read = RemoteTryResult.FromJson((JsonObject)JsonNode.Parse(json.ToJsonString())!);
        await Assert.That(read.State).IsEqualTo(6);
        await Assert.That(read.Name).IsEqualTo("TooLarge");
        await Assert.That(read.Error!["size"]!.GetValue<int>()).IsEqualTo(10);
        await Assert.That(read.ThrownKind).IsEqualTo("TooLarge");
    }

    [Test]
    public async Task TryMember_SendsTryInvoke_AndReadsEachOutcome()
    {
        await using var server = await InteropServerHost.StartAsync<InteropServerNexus, InteropServerNexus.ClientProxy>(() => new InteropServerNexus());
        var launcher = new FakeHostLauncher();
        await using var host = new LanguageHost("fake", FakeHostLauncher.Config(), launcher, Options);
        await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(20));
        var launched = launcher.Launched.TryPeek(out var process);
        await Assert.That(launched).IsTrue();
        var fake = await process!.Host.WaitAsync(TimeSpan.FromSeconds(Wait));

        await using var client = await host.DriverFactory.CreateAsync<InteropClientNexus, InteropClientNexus.ServerProxy>(
            new ClientTarget("fake", ClientTransport.Tcp), ClientSpec.ForEndpoint(server.Endpoints, ClientTransport.Tcp));
        await client.ConnectAsync().WaitAsync(TimeSpan.FromSeconds(Wait));
        var proxy = client.Proxy<Remote_IInteropServerNexus>();

        // Success with a value: the request is a tryInvoke with the invoke members and no detach.
        var echoed = await proxy.Try.EchoInt32(7).AsTask().WaitAsync(TimeSpan.FromSeconds(Wait));
        await Assert.That(echoed.State).IsEqualTo(0);
        await Assert.That(echoed.Name).IsEqualTo("Success");
        await Assert.That(echoed.Value).IsEqualTo(7);
        await Assert.That(echoed.Error).IsNull();
        await Assert.That(echoed.Thrown).IsNull();

        var request = fake.Requests.Last(r => r.Op == "tryInvoke").Args;
        await Assert.That(request["h"]!.GetValue<string>()).IsNotNull();
        await Assert.That(request["method"]!["name"]!.GetValue<string>()).IsEqualTo(nameof(IInteropServerNexus.EchoInt32));
        await Assert.That(request["args"]!.AsArray().Count).IsEqualTo(1);
        await Assert.That(request.ContainsKey("detach")).IsFalse();
        await Assert.That(request.ContainsKey("cancel")).IsFalse();
        await Assert.That(request.ContainsKey("pipe")).IsFalse();

        // A remote error with an application code and message.
        var remote = await proxy.Try.ThrowWithCode(42, "boom").AsTask().WaitAsync(TimeSpan.FromSeconds(Wait));
        await Assert.That(remote.State).IsEqualTo(1);
        await Assert.That(remote.Name).IsEqualTo("RemoteError");
        await Assert.That(remote.RemoteErrorCode).IsEqualTo(42);
        await Assert.That(remote.RemoteMessage).IsEqualTo("boom");
        await Assert.That(remote.ThrownKind).IsEqualTo("RemoteInvocation");

        // A ValueTask method and a fire-and-forget method.
        var pinged = await proxy.Try.Ping().AsTask().WaitAsync(TimeSpan.FromSeconds(Wait));
        await Assert.That(pinged.Name).IsEqualTo("Success");
        var sent = await proxy.Try.Notify("n").AsTask().WaitAsync(TimeSpan.FromSeconds(Wait));
        await Assert.That(sent.State).IsEqualTo(0);
        await Assert.That(sent.Name).IsEqualTo("Sent");

        // A token canceled before the call: still handed to the Try surface, which reports Canceled.
        using (var canceled = new CancellationTokenSource())
        {
            await canceled.CancelAsync();
            var result = await proxy.Try.Delay(10, 1, canceled.Token).AsTask().WaitAsync(TimeSpan.FromSeconds(Wait));
            await Assert.That(result.State).IsEqualTo(3);
            await Assert.That(result.ThrownKind).IsEqualTo("Canceled");
            var cancelRequest = fake.Requests.Last(r => r.Op == "tryInvoke").Args;
            await Assert.That(cancelRequest["cancel"]!["token"]!.GetValue<string>()).IsNotNull();
        }

        // A host-side timer.
        var timed = await proxy.Try.Delay(5000, 2, RemoteCancel.After(100)).AsTask().WaitAsync(TimeSpan.FromSeconds(Wait));
        await Assert.That(timed.State).IsEqualTo(3);
        await Assert.That(fake.Requests.Last(r => r.Op == "tryInvoke").Args["cancel"]!["afterMs"]!.GetValue<int>()).IsEqualTo(100);

        // Every tryInvoke completed: none is left pending on the host (the client itself is still open here).
        var report = await client.EndTestAuditAsync();
        await Assert.That(report.ToString()).Contains("invocations=0");
    }
}
