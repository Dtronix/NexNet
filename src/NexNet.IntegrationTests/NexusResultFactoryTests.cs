using NexNet.Invocation;
using NexNet.Messages;

namespace NexNet.IntegrationTests;

/// <summary>
/// The public factories of <see cref="NexusResult{T}"/>, <see cref="NexusResult"/> and <see cref="NexusSendResult"/>
/// (for mocking a proxy's Try surface): each builds the state it names, and the result throws what a runtime result of
/// the same state throws.
/// </summary>
internal class NexusResultFactoryTests
{
    [Test]
    public async Task GenericFactories_SetStateErrorAndReason()
    {
        var success = NexusResult<string>.Success("v");
        await Assert.That(success.State).IsEqualTo(NexusResultState.Success);
        await Assert.That(success.Value).IsEqualTo("v");
        await Assert.That(success.GetValueOrThrow()).IsEqualTo("v");
        await Assert.That(success.Error).IsNull();

        var remote = new ProxyRemoteInvocationException(7, "System.Exception", "boom");
        var remoteError = NexusResult<string>.RemoteError(remote);
        await Assert.That(remoteError.State).IsEqualTo(NexusResultState.RemoteError);
        await Assert.That(remoteError.Error).IsSameReferenceAs(remote);
        await Assert.That(remoteError.RemoteErrorCode).IsEqualTo(7);
        await Assert.That(remoteError.RemoteExceptionType).IsEqualTo("System.Exception");
        await Assert.That(remoteError.RemoteMessage).IsEqualTo("boom");
        await Assert.That(remoteError.Value).IsNull();
        await Assert.That(Assert.Throws<ProxyRemoteInvocationException>(() => remoteError.GetValueOrThrow())).IsSameReferenceAs(remote);

        var unauthorized = NexusResult<string>.Unauthorized();
        await Assert.That(unauthorized.State).IsEqualTo(NexusResultState.Unauthorized);
        await Assert.That(unauthorized.Error).IsNull();
        Assert.Throws<ProxyUnauthorizedException>(() => unauthorized.GetValueOrThrow());

        var canceled = NexusResult<string>.Canceled();
        await Assert.That(canceled.State).IsEqualTo(NexusResultState.Canceled);
        Assert.Throws<TaskCanceledException>(() => canceled.GetValueOrThrow());

        var disconnected = NexusResult<string>.Disconnected(DisconnectReason.Timeout);
        await Assert.That(disconnected.State).IsEqualTo(NexusResultState.Disconnected);
        await Assert.That(disconnected.DisconnectReason).IsEqualTo(DisconnectReason.Timeout);
        await Assert.That(disconnected.Error).IsNull();
        Assert.Throws<TaskCanceledException>(() => disconnected.GetValueOrThrow());

        var sendFailure = new IOException("closed");
        var disconnectedSend = NexusResult<string>.Disconnected(DisconnectReason.SocketError, sendFailure);
        await Assert.That(disconnectedSend.Error).IsSameReferenceAs(sendFailure);
        await Assert.That(Assert.Throws<IOException>(() => disconnectedSend.GetValueOrThrow())).IsSameReferenceAs(sendFailure);

        var notConnected = NexusResult<string>.NotConnected();
        await Assert.That(notConnected.State).IsEqualTo(NexusResultState.NotConnected);
        await Assert.That(Assert.Throws<InvalidOperationException>(() => notConnected.GetValueOrThrow())!.Message)
            .IsEqualTo("Session is not connected");

        var size = new NexusMessageTooLargeException(10, 5);
        var tooLarge = NexusResult<string>.TooLarge(size);
        await Assert.That(tooLarge.State).IsEqualTo(NexusResultState.TooLarge);
        await Assert.That(Assert.Throws<NexusMessageTooLargeException>(() => tooLarge.GetValueOrThrow())).IsSameReferenceAs(size);

        var local = new NexusBusyException("busy");
        var localFailure = NexusResult<string>.LocalFailure(local);
        await Assert.That(localFailure.State).IsEqualTo(NexusResultState.LocalFailure);
        await Assert.That(Assert.Throws<NexusBusyException>(() => localFailure.GetValueOrThrow())).IsSameReferenceAs(local);
    }

    [Test]
    public async Task ValuelessFactories_SetStateErrorAndReason()
    {
        var success = NexusResult.Success();
        await Assert.That(success.State).IsEqualTo(NexusResultState.Success);
        success.ThrowIfFailed();

        var remote = new ProxyRemoteInvocationException(null, null, "boom");
        var remoteError = NexusResult.RemoteError(remote);
        await Assert.That(remoteError.State).IsEqualTo(NexusResultState.RemoteError);
        await Assert.That(remoteError.RemoteMessage).IsEqualTo("boom");
        await Assert.That(Assert.Throws<ProxyRemoteInvocationException>(() => remoteError.ThrowIfFailed())).IsSameReferenceAs(remote);

        await Assert.That(NexusResult.Unauthorized().State).IsEqualTo(NexusResultState.Unauthorized);
        Assert.Throws<ProxyUnauthorizedException>(() => NexusResult.Unauthorized().ThrowIfFailed());

        await Assert.That(NexusResult.Canceled().State).IsEqualTo(NexusResultState.Canceled);
        Assert.Throws<TaskCanceledException>(() => NexusResult.Canceled().ThrowIfFailed());

        var disconnected = NexusResult.Disconnected(DisconnectReason.ServerShutdown);
        await Assert.That(disconnected.State).IsEqualTo(NexusResultState.Disconnected);
        await Assert.That(disconnected.DisconnectReason).IsEqualTo(DisconnectReason.ServerShutdown);
        Assert.Throws<TaskCanceledException>(() => disconnected.ThrowIfFailed());

        await Assert.That(NexusResult.NotConnected().State).IsEqualTo(NexusResultState.NotConnected);
        Assert.Throws<InvalidOperationException>(() => NexusResult.NotConnected().ThrowIfFailed());

        var size = new NexusMessageTooLargeException(10, 5);
        await Assert.That(NexusResult.TooLarge(size).State).IsEqualTo(NexusResultState.TooLarge);
        await Assert.That(NexusResult.TooLarge(size).Error).IsSameReferenceAs(size);

        var local = new InvalidOperationException("local");
        await Assert.That(NexusResult.LocalFailure(local).State).IsEqualTo(NexusResultState.LocalFailure);
        await Assert.That(Assert.Throws<InvalidOperationException>(() => NexusResult.LocalFailure(local).ThrowIfFailed())).IsSameReferenceAs(local);
    }

    [Test]
    public async Task SendFactories_SetStateErrorAndReason()
    {
        var sent = NexusSendResult.Sent();
        await Assert.That(sent.State).IsEqualTo(NexusSendState.Sent);
        await Assert.That(sent.IsSent).IsTrue();
        sent.ThrowIfFailed();

        var disconnected = NexusSendResult.Disconnected(DisconnectReason.Graceful);
        await Assert.That(disconnected.State).IsEqualTo(NexusSendState.Disconnected);
        await Assert.That(disconnected.DisconnectReason).IsEqualTo(DisconnectReason.Graceful);
        Assert.Throws<TaskCanceledException>(() => disconnected.ThrowIfFailed());

        var sendFailure = new IOException("closed");
        var disconnectedSend = NexusSendResult.Disconnected(DisconnectReason.SocketError, sendFailure);
        await Assert.That(Assert.Throws<IOException>(() => disconnectedSend.ThrowIfFailed())).IsSameReferenceAs(sendFailure);

        var notConnected = NexusSendResult.NotConnected();
        await Assert.That(notConnected.State).IsEqualTo(NexusSendState.NotConnected);
        await Assert.That(Assert.Throws<InvalidOperationException>(() => notConnected.ThrowIfFailed())!.Message)
            .IsEqualTo("Session is not connected");

        var size = new NexusMessageTooLargeException(10, 5);
        var tooLarge = NexusSendResult.TooLarge(size);
        await Assert.That(tooLarge.State).IsEqualTo(NexusSendState.TooLarge);
        await Assert.That(Assert.Throws<NexusMessageTooLargeException>(() => tooLarge.ThrowIfFailed())).IsSameReferenceAs(size);

        var local = new NexusBusyException("busy");
        var localFailure = NexusSendResult.LocalFailure(local);
        await Assert.That(localFailure.State).IsEqualTo(NexusSendState.LocalFailure);
        await Assert.That(localFailure.Error).IsSameReferenceAs(local);
    }

    [Test]
    public async Task SuccessFactories_EqualDefault()
    {
        await Assert.That(NexusResult<int>.Success(0)).IsEqualTo(default(NexusResult<int>));
        await Assert.That(NexusResult.Success()).IsEqualTo(default(NexusResult));
        await Assert.That(NexusSendResult.Sent()).IsEqualTo(default(NexusSendResult));
    }

    [Test]
    public async Task FactoriesRequiringAnException_RejectNull()
    {
        await Assert.That(Assert.Throws<ArgumentNullException>(() => NexusResult<int>.RemoteError(null!))!.ParamName).IsEqualTo("exception");
        Assert.Throws<ArgumentNullException>(() => NexusResult<int>.TooLarge(null!));
        Assert.Throws<ArgumentNullException>(() => NexusResult<int>.LocalFailure(null!));
        Assert.Throws<ArgumentNullException>(() => NexusResult.RemoteError(null!));
        Assert.Throws<ArgumentNullException>(() => NexusResult.TooLarge(null!));
        Assert.Throws<ArgumentNullException>(() => NexusResult.LocalFailure(null!));
        Assert.Throws<ArgumentNullException>(() => NexusSendResult.TooLarge(null!));
        await Assert.That(Assert.Throws<ArgumentNullException>(() => NexusSendResult.LocalFailure(null!))!.ParamName).IsEqualTo("exception");
    }
}
