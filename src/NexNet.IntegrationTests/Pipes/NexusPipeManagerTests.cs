using System.Buffers;
using NexNet.IntegrationTests.SessionManagement;
using NexNet.Messages;
using NexNet.Pipes;

namespace NexNet.IntegrationTests.Pipes;
internal class NexusPipeManagerTests
{
    private static NexNet.Transports.TcpServerConfig CreateConfig() =>
        new() { EndPoint = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0) };

    [Test]
    public async Task BufferIncomingData_UnknownPipe_IsProtocolError()
    {
        var manager = new NexusPipeManager();
        manager.Setup(new MockNexusSession());

        // Pipes stay known while closing, so data the peer sent before learning of a close is still accepted. An ID
        // that is neither open nor closing is a protocol violation.
        var result = manager.BufferIncomingData(NexusPipeManager.ComposeId(1, 1), new ReadOnlySequence<byte>(new byte[10]));

        await Assert.That(result).IsEqualTo(DisconnectReason.ProtocolError);
    }

    [Test]
    public async Task AddCredit_UnknownPipe_IsIgnored()
    {
        var manager = new NexusPipeManager();
        manager.Setup(new MockNexusSession());

        // A grant can race with this side freeing the pipe.
        await Assert.That(manager.AddCredit(NexusPipeManager.ComposeId(1, 1), 1024)).IsEqualTo(DisconnectReason.None);
    }

    [Test]
    public async Task RentPipe_BeyondMaxPipes_ThrowsBusy()
    {
        var session = new MockNexusSession { Config = CreateConfig() };
        session.Config.MaxPipes = 2;
        var manager = new NexusPipeManager();
        manager.Setup(session);

        manager.RentPipe();
        manager.RentPipe();

        Assert.ThrowsExactly<NexusBusyException>(() => manager.RentPipe());
    }

    [Test]
    public async Task RentPipe_BeyondBudget_ThrowsBusyAndReservesNothing()
    {
        var session = new MockNexusSession { Config = CreateConfig() };
        session.Budget = new NexNet.Internals.SessionBudget(session.Config.PipeWindow);
        var manager = new NexusPipeManager();
        manager.Setup(session);

        manager.RentPipe();
        await Assert.That(session.Budget.Reserved).IsEqualTo(session.Config.PipeWindow);

        Assert.ThrowsExactly<NexusBusyException>(() => manager.RentPipe());
        await Assert.That(session.Budget.Reserved).IsEqualTo(session.Config.PipeWindow);
    }

    private static readonly ushort PartialId = NexusPipeManager.ComposeId(1, 0);
    private static readonly ushort FullId = NexusPipeManager.ComposeId(1, 1);

    private static (NexusPipeManager Manager, MockNexusSession Session, RentedNexusDuplexPipe Pipe) RentOnClient()
    {
        var session = new MockNexusSession { Config = CreateConfig(), IsServer = false, PoolManager = new NexNet.Pools.PoolManager() };
        var manager = new NexusPipeManager();
        manager.Setup(session);
        session.PipeManager = manager;
        return (manager, session, (RentedNexusDuplexPipe)manager.RentPipe()!);
    }

    [Test]
    public async Task DisposedBeforeSent_IsFreedAtOnce()
    {
        var (manager, session, pipe) = RentOnClient();

        await pipe.DisposeAsync();

        await Assert.That(manager.OpenPipes).IsEqualTo(0);
        await Assert.That(session.Budget.Reserved).IsEqualTo(0);
        Assert.ThrowsExactly<InvalidOperationException>(() => pipe.MarkInvoked());
    }

    [Test]
    public async Task MarkInvoked_Twice_Throws()
    {
        var (_, _, pipe) = RentOnClient();
        pipe.MarkInvoked();

        Assert.ThrowsExactly<InvalidOperationException>(() => pipe.MarkInvoked());
    }

    [Test]
    public async Task DisposedWhileInFlight_KeepsItsIdUntilTheCloseIsExchanged()
    {
        var (manager, session, pipe) = RentOnClient();
        pipe.MarkInvoked();
        await pipe.DisposeAsync();

        await Assert.That(manager.OpenPipes).IsEqualTo(1);
        await Assert.That(session.SentMessages).IsEmpty();

        // The peer's method may return at once, so its Complete can arrive before the deferred one is sent.
        await Assert.That(manager.UpdateState(FullId, NexusDuplexPipe.State.Ready, 1024)).IsEqualTo(DisconnectReason.None);
        await Assert.That(manager.UpdateState(FullId, NexusDuplexPipe.State.Complete)).IsEqualTo(DisconnectReason.None);

        await manager.WaitFreedAsync(pipe).Timeout(5);
        await Assert.That(manager.OpenPipes).IsEqualTo(0);
        await Assert.That(session.Budget.Reserved).IsEqualTo(0);
        await Assert.That(session.SentMessages.Count).IsEqualTo(1).Because("Complete is sent once");
    }

    [Test]
    public async Task DisposedWhileInFlight_IsFreedWhenRefused()
    {
        var (manager, session, pipe) = RentOnClient();
        pipe.MarkInvoked();
        await pipe.DisposeAsync();

        await Assert.That(manager.UpdateState(PartialId, NexusDuplexPipe.State.Refused)).IsEqualTo(DisconnectReason.None);

        await Assert.That(manager.OpenPipes).IsEqualTo(0);
        await Assert.That(session.SentMessages).IsEmpty();
    }

    [Test]
    public async Task DisposedWhileSending_IsFreedWhenTheSendFails()
    {
        var (manager, _, pipe) = RentOnClient();
        pipe.MarkInvoked();
        await pipe.DisposeAsync();
        await Assert.That(manager.OpenPipes).IsEqualTo(1);

        manager.InvocationNotSent(pipe);

        await Assert.That(manager.OpenPipes).IsEqualTo(0);
    }

    [Test]
    public async Task NotSent_CanBeSentAgainOrDisposed()
    {
        var (manager, _, pipe) = RentOnClient();
        pipe.MarkInvoked();
        manager.InvocationNotSent(pipe);

        pipe.MarkInvoked();
        manager.InvocationNotSent(pipe);
        await pipe.DisposeAsync();

        await Assert.That(manager.OpenPipes).IsEqualTo(0);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task RefusedStreamedArgument_RefusesThePipe(bool afterTheLastChunk)
    {
        var (manager, session, pipe) = RentOnClient();
        var ids = ((MockSessionInvocationStateManager)session.SessionInvocationStateManager).ReleasedIds;
        pipe.MarkInvoked();
        manager.TrackStreamedOpen(7, pipe);

        if (afterTheLastChunk)
            manager.StreamedOpenSent(pipe);
        await Assert.That(ids).IsEmpty().Because("the peer can still refuse the argument");
        manager.RefuseStreamedOpen(7);
        if (!afterTheLastChunk)
        {
            await Assert.That(ids).IsEmpty().Because("the stream still uses the ID");
            manager.StreamedOpenSent(pipe);
        }

        await Assert.That(ids).IsEquivalentTo(new ushort[] { 7 });
        await Assert.ThrowsExactlyAsync<NexusBusyException>(async () => await pipe.ReadyTask);
        await pipe.DisposeAsync();
        await Assert.That(manager.OpenPipes).IsEqualTo(0);
        await Assert.That(session.Budget.Reserved).IsEqualTo(0);
    }

    [Test]
    public async Task RefusedStreamedArgument_FreesAPipeDisposedBefore()
    {
        var (manager, _, pipe) = RentOnClient();
        pipe.MarkInvoked();
        manager.TrackStreamedOpen(7, pipe);
        manager.StreamedOpenSent(pipe);
        await pipe.DisposeAsync();
        await Assert.That(manager.OpenPipes).IsEqualTo(1);

        manager.RefuseStreamedOpen(7);

        await Assert.That(manager.OpenPipes).IsEqualTo(0);
    }

    [Test]
    [Arguments("ready")]
    [Arguments("refused")]
    [Arguments("not sent")]
    public async Task AnsweredStreamedOpen_ReleasesItsIdOnce(string answer)
    {
        var (manager, session, pipe) = RentOnClient();
        pipe.MarkInvoked();
        manager.TrackStreamedOpen(7, pipe);
        manager.StreamedOpenSent(pipe);

        if (answer == "ready")
            manager.UpdateState(FullId, NexusDuplexPipe.State.Ready, 1024);
        else if (answer == "refused")
            manager.UpdateState(PartialId, NexusDuplexPipe.State.Refused);
        else
            manager.InvocationNotSent(pipe);

        // The ID may belong to another invocation now.
        manager.RefuseStreamedOpen(7);

        await Assert.That(((MockSessionInvocationStateManager)session.SessionInvocationStateManager).ReleasedIds)
            .IsEquivalentTo(new ushort[] { 7 });
        if (answer == "ready")
            await Assert.That(pipe.ReadyTask.IsCompletedSuccessfully).IsTrue();
    }
}