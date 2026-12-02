package com.dtronix.nexnet.invocation;

import static com.dtronix.nexnet.invocation.Peer.array;
import static com.dtronix.nexnet.invocation.Peer.bin;
import static org.junit.jupiter.api.Assertions.assertArrayEquals;
import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertInstanceOf;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertSame;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;

import com.dtronix.nexnet.CancellationTokenSource;
import com.dtronix.nexnet.DisconnectReason;
import com.dtronix.nexnet.NexusBusyException;
import com.dtronix.nexnet.NexusCallError;
import com.dtronix.nexnet.NexusException;
import com.dtronix.nexnet.NexusMessageTooLargeException;
import com.dtronix.nexnet.NexusRemoteInvocationException;
import com.dtronix.nexnet.NexusResult;
import com.dtronix.nexnet.NexusResultState;
import com.dtronix.nexnet.NexusRuntime;
import com.dtronix.nexnet.NexusSendResult;
import com.dtronix.nexnet.NexusSendState;
import com.dtronix.nexnet.NexusUnauthorizedException;
import com.dtronix.nexnet.serialization.Formatter;
import com.dtronix.nexnet.serialization.MsgPackReader;
import com.dtronix.nexnet.serialization.MsgPackWriter;
import com.dtronix.nexnet.session.FakeServer;
import com.dtronix.nexnet.session.LoopbackTransport;
import com.dtronix.nexnet.session.ManualTimers;
import com.dtronix.nexnet.session.MessageTypes;
import com.dtronix.nexnet.session.NexusSession;
import com.dtronix.nexnet.session.SessionClosedException;
import com.dtronix.nexnet.session.SessionOptions;
import com.dtronix.nexnet.spi.ArgumentWriter;
import com.dtronix.nexnet.spi.ClientNexusBase;
import com.dtronix.nexnet.spi.HandshakeDescriptor;
import com.dtronix.nexnet.spi.InvocationContext;
import com.dtronix.nexnet.transport.Transport;
import java.lang.reflect.Field;
import java.util.ArrayList;
import java.util.List;
import java.util.Set;
import java.util.concurrent.CancellationException;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.ExecutionException;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicReference;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.Timeout;

/**
 * The Try surface (runtime contract section 3.7): every way a call ends maps to one state on the Try surface and to
 * the same exception on both surfaces, through the one mapping in the completion code.
 */
@Timeout(30)
class TryInvocationTest {
    static final int CLIENT_HASH = -987654321;
    static final HandshakeDescriptor HANDSHAKE =
        new HandshakeDescriptor(NexusRuntime.VERSION, "v2", 123456789, CLIENT_HASH, new int[] {0});
    static final byte[] SMALL_ARGS = {(byte) 0x91, 0x05};

    static final class TestNexus extends ClientNexusBase<Object> {
        @Override
        protected CompletableFuture<Void> dispatch(int methodId, MsgPackReader arguments, InvocationContext context) {
            throw new IllegalArgumentException("Unknown method id " + methodId);
        }
    }

    /** A result formatter that cannot read the value. */
    static final Formatter<byte[]> UNREADABLE = new Formatter<byte[]>() {
        @Override
        public void write(MsgPackWriter writer, byte[] value) {
            throw new UnsupportedOperationException();
        }

        @Override
        public byte[] read(MsgPackReader reader) {
            throw new IllegalArgumentException("unreadable");
        }
    };

    private final AtomicReference<Thread> callbackThread = new AtomicReference<>();
    private final ExecutorService callbacks = Executors.newSingleThreadExecutor(r -> {
        Thread thread = new Thread(r, "test-callbacks");
        thread.setDaemon(true);
        callbackThread.set(thread);
        return thread;
    });
    private final List<NexusSession> sessions = new ArrayList<>();
    private NexusSession session;
    private InvocationRuntime runtime;
    private Peer peer;

    private void connect(Transport transport, FakeServer server, int serverCredits) throws Exception {
        session = NexusSession.builder(transport, HANDSHAKE).name("t").timers(new ManualTimers())
            .options(SessionOptions.defaults().withInvocationCredits(2).withDisconnectDelayMillis(0)).build();
        sessions.add(session);
        runtime = InvocationRuntime.builder(session, HANDSHAKE, new TestNexus()).codec(TestCodec.INSTANCE)
            .callbackExecutor(callbacks).build();
        session.setMessageHandler(runtime);
        CompletableFuture<Void> ready = session.start();
        peer = new Peer(server);
        server.readHandshake();
        server.write(FakeServer.PREAMBLE);
        server.write(FakeServer.serverGreeting(CLIENT_HASH, 1, 4 * 1024 * 1024, serverCredits));
        ready.get(5, TimeUnit.SECONDS);
        runtime.connected();
        runtime.startDispatching();
    }

    private void connect(int serverCredits) throws Exception {
        LoopbackTransport transport = new LoopbackTransport();
        connect(transport, transport.server(), serverCredits);
    }

    private void connect() throws Exception {
        connect(32);
    }

    /** Connects over a gated transport that lets the MessageStart and one chunk through. */
    private GatedTransport gatedConnect() throws Exception {
        GatedTransport transport = new GatedTransport();
        connect(transport, transport.inner().server(), 32);
        transport.limit(12 + 6 + 65_535);
        return transport;
    }

    @AfterEach
    void tearDown() throws Exception {
        for (NexusSession s : sessions) {
            s.abort(DisconnectReason.GRACEFUL);
            assertTrue(s.awaitThreads(), "threads ended");
        }
        callbacks.shutdown();
        assertTrue(callbacks.awaitTermination(5, TimeUnit.SECONDS), "callbacks ended");
    }

    // ------------------------------------------------------------------ helpers

    private static <T> T await(CompletableFuture<T> future) throws Exception {
        return future.get(5, TimeUnit.SECONDS);
    }

    /** What the throwing future completed with: the cause of the ExecutionException, or the CancellationException. */
    private static Throwable failure(CompletableFuture<?> future) throws Exception {
        try {
            future.get(5, TimeUnit.SECONDS);
        } catch (ExecutionException e) {
            return e.getCause();
        } catch (CancellationException e) {
            return e;
        }
        throw new AssertionError("The future completed normally.");
    }

    /** Awaits a Try future: it completes normally. */
    private static <T> T awaitTry(CompletableFuture<T> future) throws Exception {
        await(future);
        assertFalse(future.isCompletedExceptionally());
        assertFalse(future.isCancelled());
        return future.join();
    }

    private static Throwable thrownBy(NexusResult<?> result) {
        Throwable thrown = assertThrows(RuntimeException.class, result::getValueOrThrow);
        Throwable again = assertThrows(RuntimeException.class, result::throwIfFailed);
        assertSame(thrown.getClass(), again.getClass());
        return thrown;
    }

    /** The two surfaces report the same failure: same class, message and cause class. */
    private static void assertSameFailure(Throwable expected, Throwable actual) {
        assertSame(expected.getClass(), actual.getClass(), "exception class");
        assertEquals(expected.getMessage(), actual.getMessage(), "message");
        if (expected.getCause() == null) {
            assertNull(actual.getCause(), "cause");
        } else {
            assertNotNull(actual.getCause(), "cause");
            assertSame(expected.getCause().getClass(), actual.getCause().getClass(), "cause class");
            assertEquals(expected.getCause().getMessage(), actual.getCause().getMessage(), "cause message");
        }
    }

    private static int idOf(Peer.Msg msg) {
        WireIn r = new WireIn(msg.body, 0, msg.body.length);
        r.arrayHeader();
        return r.readUnsigned(0xFFFF);
    }

    private static byte[] largeArguments(int size) {
        byte[] value = bin(size);
        byte[] args = new byte[1 + value.length];
        args[0] = (byte) 0x91;
        System.arraycopy(value, 0, args, 1, value.length);
        return args;
    }

    private static void waitFor(java.util.function.BooleanSupplier condition) throws InterruptedException {
        long deadline = System.nanoTime() + TimeUnit.SECONDS.toNanos(5);
        while (!condition.getAsBoolean()) {
            if (System.nanoTime() > deadline) {
                throw new AssertionError("Condition not met.");
            }
            Thread.sleep(2);
        }
    }

    // ------------------------------------------------------------------ result methods: each state

    @Test
    void successCarriesTheValue() throws Exception {
        connect();
        CompletableFuture<NexusResult<byte[]>> call = runtime.tryInvoke(1, TestCodec.args(SMALL_ARGS),
            TestCodec.BYTES, null);
        CompletableFuture<Thread> thread = call.thenApply(v -> Thread.currentThread());
        assertEquals(1, idOf(peer.expect(MessageTypes.INVOCATION)));
        CompletableFuture<NexusResult<Void>> task = runtime.tryInvokeTask(2, ArgumentWriter.NONE, null);
        assertEquals(2, idOf(peer.expect(MessageTypes.INVOCATION)));
        peer.send(MessageTypes.INVOCATION_RESULT, array(1, 1, new byte[] {0x2A}));
        peer.send(MessageTypes.INVOCATION_RESULT, array(2, 1));

        // Waited for first: get() on 'call' could run the dependent on this thread.
        Thread completedOn = await(thread);
        assertSame(callbackThread.get(), completedOn, "completed on the callback executor");
        NexusResult<byte[]> result = awaitTry(call);
        assertEquals(NexusResultState.SUCCESS, result.state());
        assertTrue(result.isSuccess());
        assertArrayEquals(new byte[] {0x2A}, result.value());
        assertArrayEquals(new byte[] {0x2A}, result.getValueOrThrow());
        assertNull(result.error());
        assertEquals(DisconnectReason.NONE, result.disconnectReason());
        result.throwIfFailed();

        NexusResult<Void> done = awaitTry(task);
        assertEquals(NexusResultState.SUCCESS, done.state());
        assertNull(done.value());
        assertNull(done.getValueOrThrow());
        assertEquals(0, runtime.pendingCalls());
    }

    @Test
    void anExceptionResultIsARemoteErrorWithTheDetailAsBothSurfacesReportIt() throws Exception {
        connect();
        CompletableFuture<byte[]> throwing = runtime.invoke(1, TestCodec.args(SMALL_ARGS), TestCodec.BYTES, null);
        CompletableFuture<NexusResult<byte[]>> detailed = runtime.tryInvoke(1, TestCodec.args(SMALL_ARGS),
            TestCodec.BYTES, null);
        CompletableFuture<NexusResult<byte[]>> plain = runtime.tryInvoke(1, TestCodec.args(SMALL_ARGS),
            TestCodec.BYTES, null);
        for (int i = 1; i <= 3; i++) {
            assertEquals(i, idOf(peer.expect(MessageTypes.INVOCATION)));
        }
        byte[] detail = array(7, "System.InvalidOperationException", "boom");
        peer.send(MessageTypes.INVOCATION_RESULT, array(1, 2, detail));
        peer.send(MessageTypes.INVOCATION_RESULT, array(2, 2, detail));
        peer.send(MessageTypes.INVOCATION_RESULT, array(3, 2));

        NexusResult<byte[]> result = awaitTry(detailed);
        assertEquals(NexusResultState.REMOTE_ERROR, result.state());
        assertNull(result.value());
        NexusCallError error = result.error();
        assertNotNull(error);
        assertEquals(7, error.code());
        assertEquals("System.InvalidOperationException", error.remoteType());
        assertEquals("boom", error.remoteMessage());
        assertEquals(-1, error.size());
        assertEquals(-1, error.limit());
        assertNull(error.cause());
        assertEquals(7, result.remoteErrorCode());
        assertEquals("System.InvalidOperationException", result.remoteExceptionType());
        assertEquals("boom", result.remoteMessage());
        Throwable thrown = thrownBy(result);
        assertSameFailure(failure(throwing), thrown);
        NexusRemoteInvocationException remote = assertInstanceOf(NexusRemoteInvocationException.class, thrown);
        assertEquals(7, remote.remoteErrorCode());
        assertEquals("System.InvalidOperationException", remote.remoteExceptionType());
        assertEquals("boom", remote.remoteMessage());
        // A new exception per call.
        assertTrue(thrown != thrownBy(result));

        NexusResult<byte[]> without = awaitTry(plain);
        assertEquals(NexusResultState.REMOTE_ERROR, without.state());
        assertNull(without.remoteErrorCode());
        assertNull(without.remoteExceptionType());
        assertNull(without.remoteMessage());
    }

    @Test
    void anUnauthorizedResultIsUnauthorized() throws Exception {
        connect();
        CompletableFuture<Void> throwing = runtime.invokeTask(2, ArgumentWriter.NONE, null);
        CompletableFuture<NexusResult<Void>> call = runtime.tryInvokeTask(2, ArgumentWriter.NONE, null);
        peer.expect(MessageTypes.INVOCATION);
        peer.expect(MessageTypes.INVOCATION);
        peer.send(MessageTypes.INVOCATION_RESULT, array(1, 3));
        peer.send(MessageTypes.INVOCATION_RESULT, array(2, 3));

        NexusResult<Void> result = awaitTry(call);
        assertEquals(NexusResultState.UNAUTHORIZED, result.state());
        assertNotNull(result.error());
        assertNull(result.remoteErrorCode());
        Throwable thrown = thrownBy(result);
        assertInstanceOf(NexusUnauthorizedException.class, thrown);
        assertSameFailure(failure(throwing), thrown);
    }

    @Test
    void aCanceledResultFromTheServerIsCanceled() throws Exception {
        connect();
        CompletableFuture<Void> throwing = runtime.invokeTask(2, ArgumentWriter.NONE, null);
        CompletableFuture<NexusResult<Void>> call = runtime.tryInvokeTask(2, ArgumentWriter.NONE, null);
        peer.expect(MessageTypes.INVOCATION);
        peer.expect(MessageTypes.INVOCATION);
        peer.send(MessageTypes.INVOCATION_RESULT, array(1, 4));
        peer.send(MessageTypes.INVOCATION_RESULT, array(2, 4));

        NexusResult<Void> result = awaitTry(call);
        assertEquals(NexusResultState.CANCELED, result.state());
        Throwable thrown = thrownBy(result);
        assertEquals("The server canceled the invocation.", thrown.getMessage());
        assertSameFailure(failure(throwing), thrown);
        assertTrue(throwing.isCancelled());
        assertTrue(session.isConnected());
    }

    @Test
    void aTokenCanceledBeforeTheCallIsCanceledAndSendsNothing() throws Exception {
        connect();
        CancellationTokenSource source = new CancellationTokenSource();
        source.cancel();
        CompletableFuture<byte[]> throwing = runtime.invoke(1, TestCodec.args(SMALL_ARGS), TestCodec.BYTES,
            source.token());
        CompletableFuture<NexusResult<byte[]>> call = runtime.tryInvoke(1, TestCodec.args(SMALL_ARGS),
            TestCodec.BYTES, source.token());

        NexusResult<byte[]> result = awaitTry(call);
        assertEquals(NexusResultState.CANCELED, result.state());
        Throwable thrown = thrownBy(result);
        assertEquals("The invocation was canceled before it was sent.", thrown.getMessage());
        assertSameFailure(failure(throwing), thrown);

        // Nothing was sent and no id was taken.
        CompletableFuture<NexusResult<Void>> next = runtime.tryInvokeTask(2, ArgumentWriter.NONE, null);
        assertEquals(1, idOf(peer.expect(MessageTypes.INVOCATION)));
        peer.send(MessageTypes.INVOCATION_RESULT, array(1, 1));
        assertTrue(awaitTry(next).isSuccess());
    }

    @Test
    void aTokenCanceledAfterSendIsCanceledAndCancelsRemotely() throws Exception {
        connect();
        CancellationTokenSource source = new CancellationTokenSource();
        CompletableFuture<NexusResult<byte[]>> call = runtime.tryInvoke(1, TestCodec.args(SMALL_ARGS),
            TestCodec.BYTES, source.token());
        assertEquals(1, idOf(peer.expect(MessageTypes.INVOCATION)));
        source.cancel();
        NexusResult<byte[]> result = awaitTry(call);
        assertEquals(NexusResultState.CANCELED, result.state());
        Throwable thrown = thrownBy(result);
        assertInstanceOf(CancellationException.class, thrown);
        assertNull(thrown.getMessage(), "a cancel after the call started has no message, as CompletableFuture.cancel");
        assertArrayEquals(array(1), peer.expect(MessageTypes.INVOCATION_CANCELLATION).body);
        // The late result is consumed and the id is released.
        peer.send(MessageTypes.INVOCATION_RESULT, array(1, 4));
        CompletableFuture<NexusResult<Void>> next = runtime.tryInvokeTask(2, ArgumentWriter.NONE, null);
        assertEquals(2, idOf(peer.expect(MessageTypes.INVOCATION)));
        peer.send(MessageTypes.INVOCATION_RESULT, array(2, 1));
        assertTrue(awaitTry(next).isSuccess());
        assertEquals(0, runtime.reservedIdCount());
    }

    @Test
    void aCancelAfterTheResultReleasedTheIdSendsNoCancellation() throws Exception {
        connect();
        CompletableFuture<byte[]> throwing = runtime.invoke(1, TestCodec.args(SMALL_ARGS), TestCodec.BYTES, null);
        assertEquals(1, idOf(peer.expect(MessageTypes.INVOCATION)));
        CompletableFuture<NexusResult<byte[]>> tryCall = runtime.tryInvoke(1, TestCodec.args(SMALL_ARGS),
            TestCodec.BYTES, null);
        assertEquals(2, idOf(peer.expect(MessageTypes.INVOCATION)));
        // Hold the callback executor so the results are read (ids released) but not delivered.
        CountDownLatch hold = new CountDownLatch(1);
        callbacks.execute(() -> {
            try {
                hold.await();
            } catch (InterruptedException e) {
                Thread.currentThread().interrupt();
            }
        });
        peer.send(MessageTypes.INVOCATION_RESULT, array(1, 1));
        peer.send(MessageTypes.INVOCATION_RESULT, array(2, 1));
        waitFor(() -> runtime.reservedIdCount() == 0);
        // The cancels win (the results are not delivered yet), but the ids are no longer the calls'.
        assertTrue(throwing.cancel(true));
        assertTrue(tryCall.cancel(true));
        hold.countDown();
        assertInstanceOf(CancellationException.class, failure(throwing));
        assertEquals(NexusResultState.CANCELED, awaitTry(tryCall).state());
        // A cancellation requested before the next invocation was queued is written no later than that batch, so
        // the second invocation proves none was sent.
        for (int i = 0; i < 2; i++) {
            CompletableFuture<Void> next = runtime.invokeTask(2, ArgumentWriter.NONE, null);
            Peer.Msg msg = peer.expect(MessageTypes.INVOCATION);
            peer.send(MessageTypes.INVOCATION_RESULT, array(idOf(msg), 1));
            await(next);
        }
    }

    @Test
    void cancelBetweenRecordingAndDeliveringAnOutcomeAnswersAsCompletableFutureCancel() throws Exception {
        connect();
        // The session's end (DISCONNECTED, a CancellationException): cancel returns true, as master's
        // CompletableFuture.cancel after completeExceptionally(CancellationException), and the future is done.
        HeldCall<Void> closed = new HeldCall<>(runtime);
        Thread closer = new Thread(() -> closed.disconnected(DisconnectReason.GRACEFUL));
        closer.start();
        assertTrue(closed.entered.await(5, TimeUnit.SECONDS));
        assertTrue(closed.cancel(true));
        assertTrue(closed.isCancelled());
        Throwable thrown = failure(closed);
        assertEquals("The session closed.", thrown.getMessage());
        assertInstanceOf(SessionClosedException.class, thrown.getCause());
        closed.release.countDown();
        closer.join(5_000);

        // A result: cancel returns false and the future has the value.
        HeldCall<String> succeeded = new HeldCall<>(runtime);
        Thread completer = new Thread(() -> succeeded.succeed("v"));
        completer.start();
        assertTrue(succeeded.entered.await(5, TimeUnit.SECONDS));
        assertFalse(succeeded.cancel(true));
        assertFalse(succeeded.isCancelled());
        assertEquals("v", succeeded.getNow(null));
        succeeded.release.countDown();
        completer.join(5_000);
    }

    /** A throwing call whose first delivery waits on {@code release}, after the outcome was recorded. */
    static final class HeldCall<R> extends OutboundCall.Throwing<R> {
        final CountDownLatch entered = new CountDownLatch(1);
        final CountDownLatch release = new CountDownLatch(1);
        private final Thread owner = Thread.currentThread();

        HeldCall(InvocationRuntime runtime) {
            super(runtime, 1, null);
        }

        @Override
        void deliver(int state) {
            if (Thread.currentThread() != owner && entered.getCount() > 0) {
                entered.countDown();
                try {
                    release.await();
                } catch (InterruptedException e) {
                    Thread.currentThread().interrupt();
                }
            }
            super.deliver(state);
        }
    }

    @Test
    void theSessionEndingIsDisconnectedWithTheReason() throws Exception {
        connect(1);
        // Awaits its result.
        CompletableFuture<NexusResult<byte[]>> sent = runtime.tryInvoke(1, TestCodec.args(SMALL_ARGS),
            TestCodec.BYTES, null);
        peer.expect(MessageTypes.INVOCATION);
        // Wait for credit.
        CompletableFuture<NexusResult<Void>> waiting = runtime.tryInvokeTask(2, ArgumentWriter.NONE, null);
        CompletableFuture<byte[]> throwing = runtime.invoke(1, TestCodec.args(SMALL_ARGS), TestCodec.BYTES, null);
        waitFor(() -> runtime.creditWaits() == 2);
        peer.server().endStream();
        DisconnectReason reason = session.closedInternal().get(5, TimeUnit.SECONDS);
        Throwable expected = failure(throwing);

        for (CompletableFuture<? extends NexusResult<?>> future : List.of(sent, waiting)) {
            NexusResult<?> result = awaitTry(future);
            assertEquals(NexusResultState.DISCONNECTED, result.state());
            assertEquals(reason, result.disconnectReason());
            assertNotNull(result.error());
            Throwable thrown = thrownBy(result);
            assertEquals("The session closed.", thrown.getMessage());
            assertEquals(reason, assertInstanceOf(SessionClosedException.class, thrown.getCause()).reason());
            assertSameFailure(expected, thrown);
        }
        // After the session ended, calls are Disconnected at once.
        NexusResult<Void> after = awaitTry(runtime.tryInvokeTask(2, ArgumentWriter.NONE, null));
        assertEquals(NexusResultState.DISCONNECTED, after.state());
        assertEquals(0, runtime.pendingCalls());
    }

    @Test
    void withoutARuntimeCallsAreNotConnected() throws Exception {
        ClientProxyInvoker invoker = new ClientProxyInvoker(callbacks);
        Throwable throwing = failure(invoker.invoke(1, TestCodec.args(SMALL_ARGS), TestCodec.BYTES, null));

        NexusResult<byte[]> result = awaitTry(invoker.tryInvoke(1, TestCodec.args(SMALL_ARGS), TestCodec.BYTES,
            null));
        assertEquals(NexusResultState.NOT_CONNECTED, result.state());
        Throwable thrown = thrownBy(result);
        assertEquals("The client is not connected.", thrown.getMessage());
        assertSameFailure(throwing, thrown);
        assertEquals(NexusResultState.NOT_CONNECTED,
            awaitTry(invoker.tryInvokeTask(2, ArgumentWriter.NONE, null)).state());

        NexusSendResult send = awaitTry(invoker.tryInvokeVoid(3, TestCodec.args(SMALL_ARGS)));
        assertEquals(NexusSendState.NOT_CONNECTED, send.state());
        Throwable sendThrown = assertThrows(RuntimeException.class, send::throwIfFailed);
        IllegalStateException voidThrows = assertThrows(IllegalStateException.class,
            () -> invoker.invokeVoid(3, TestCodec.args(SMALL_ARGS)));
        assertSameFailure(voidThrows, sendThrown);
    }

    @Test
    void argumentsLargerThanTheServerAcceptsAreTooLarge() throws Exception {
        connect();
        byte[] args = largeArguments(4 * 1024 * 1024);
        Throwable throwing = failure(runtime.invoke(1, TestCodec.args(args), TestCodec.BYTES, null));
        NexusResult<byte[]> result = awaitTry(runtime.tryInvoke(1, TestCodec.args(args), TestCodec.BYTES, null));
        assertEquals(NexusResultState.TOO_LARGE, result.state());
        NexusCallError error = result.error();
        assertNotNull(error);
        assertEquals(args.length, error.size());
        assertEquals(session.sendMaxMessageSize(), error.limit());
        NexusMessageTooLargeException thrown = assertInstanceOf(NexusMessageTooLargeException.class,
            thrownBy(result));
        assertEquals(args.length, thrown.size());
        assertSameFailure(throwing, thrown);
    }

    @Test
    void aFailingArgumentWriterIsALocalFailureCarryingItsException() throws Exception {
        connect();
        IllegalStateException writerFailure = new IllegalStateException("cannot write");
        ArgumentWriter failing = writer -> {
            throw writerFailure;
        };
        assertSame(writerFailure, failure(runtime.invoke(1, failing, TestCodec.BYTES, null)));
        NexusResult<byte[]> result = awaitTry(runtime.tryInvoke(1, failing, TestCodec.BYTES, null));
        assertEquals(NexusResultState.LOCAL_FAILURE, result.state());
        assertSame(writerFailure, result.error().cause());
        assertSame(writerFailure, thrownBy(result), "rethrown as is");
    }

    @Test
    void anUnreadableResultAndAnInvalidStateAreLocalFailures() throws Exception {
        connect();
        CompletableFuture<byte[]> throwingUnreadable = runtime.invoke(1, TestCodec.args(SMALL_ARGS), UNREADABLE,
            null);
        CompletableFuture<NexusResult<byte[]>> unreadable = runtime.tryInvoke(1, TestCodec.args(SMALL_ARGS),
            UNREADABLE, null);
        CompletableFuture<Void> throwingInvalid = runtime.invokeTask(2, ArgumentWriter.NONE, null);
        CompletableFuture<NexusResult<Void>> invalid = runtime.tryInvokeTask(2, ArgumentWriter.NONE, null);
        for (int i = 1; i <= 4; i++) {
            assertEquals(i, idOf(peer.expect(MessageTypes.INVOCATION)));
        }
        peer.send(MessageTypes.INVOCATION_RESULT, array(1, 1, new byte[] {0x01}));
        peer.send(MessageTypes.INVOCATION_RESULT, array(2, 1, new byte[] {0x01}));
        peer.send(MessageTypes.INVOCATION_RESULT, array(3, 9));
        peer.send(MessageTypes.INVOCATION_RESULT, array(4, 9));

        NexusResult<byte[]> read = awaitTry(unreadable);
        assertEquals(NexusResultState.LOCAL_FAILURE, read.state());
        NexusException readError = assertInstanceOf(NexusException.class, read.error().cause());
        assertEquals("The result could not be read: unreadable", readError.getMessage());
        assertInstanceOf(IllegalArgumentException.class, readError.getCause());
        assertSame(readError, thrownBy(read));
        assertSameFailure(failure(throwingUnreadable), readError);

        NexusResult<Void> state = awaitTry(invalid);
        assertEquals(NexusResultState.LOCAL_FAILURE, state.state());
        Throwable stateError = state.error().cause();
        assertEquals("The server returned the invalid result state 9.", stateError.getMessage());
        assertSameFailure(failure(throwingInvalid), stateError);
    }

    /** Reads the rest of a refused or canceled stream, up to its MessageAbort, and returns the abort. */
    private byte[] drainToAbort() {
        while (true) {
            Peer.Msg msg = peer.next();
            if (msg.type == MessageTypes.MESSAGE_ABORT) {
                return msg.body;
            }
            assertEquals(MessageTypes.MESSAGE_CHUNK, msg.type);
        }
    }

    /** Starts a streamed call over the gated transport and refuses it with {@code reason}. */
    private void refuse(GatedTransport transport, int reason) throws Exception {
        int id = idOf(peer.expect(MessageTypes.MESSAGE_START));
        peer.send(MessageTypes.MESSAGE_ABORT, array(id, 0, reason));
    }

    /** Lets the refused stream finish with its Ack, then gates the transport again. */
    private void afterRefusal(GatedTransport transport, int id) throws Exception {
        transport.open();
        assertArrayEquals(array(id, 0, 3), drainToAbort());
        waitFor(() -> runtime.largeMessagesOutbound() == 0);
        transport.limit(12 + 6 + 65_535);
    }

    @Test
    void aStreamedArgumentRefusedAsBusyIsALocalFailureAndAsTooLargeIsTooLarge() throws Exception {
        GatedTransport transport = gatedConnect();
        byte[] args = largeArguments(300_000);
        CompletableFuture<NexusResult<byte[]>> busy = runtime.tryInvoke(1, TestCodec.args(args), TestCodec.BYTES,
            null);
        refuse(transport, 0);
        NexusResult<byte[]> refused = awaitTry(busy);
        assertEquals(NexusResultState.LOCAL_FAILURE, refused.state());
        NexusBusyException busyError = assertInstanceOf(NexusBusyException.class, refused.error().cause());
        assertEquals("The server has no room for the argument right now.", busyError.getMessage());
        afterRefusal(transport, 1);

        CompletableFuture<byte[]> throwing = runtime.invoke(1, TestCodec.args(args), TestCodec.BYTES, null);
        refuse(transport, 1);
        Throwable expected = failure(throwing);
        afterRefusal(transport, 2);

        CompletableFuture<NexusResult<byte[]>> large = runtime.tryInvoke(1, TestCodec.args(args), TestCodec.BYTES,
            null);
        refuse(transport, 1);
        NexusResult<byte[]> tooLarge = awaitTry(large);
        assertEquals(NexusResultState.TOO_LARGE, tooLarge.state());
        assertEquals(0, tooLarge.error().size());
        assertEquals(session.sendMaxMessageSize(), tooLarge.error().limit());
        assertSameFailure(expected, thrownBy(tooLarge));
        afterRefusal(transport, 3);
        waitFor(() -> runtime.pendingCalls() == 0);
    }

    @Test
    void exhaustedInvocationIdsFailBothSurfacesAndReturnTheCredit() throws Exception {
        connect(1);
        Set<Integer> ids = reservedIds();
        synchronized (lockOf()) {
            for (int i = 0; i <= 0xFFFF; i++) {
                ids.add(i);
            }
        }
        Throwable throwing = failure(runtime.invoke(1, TestCodec.args(SMALL_ARGS), TestCodec.BYTES, null));
        assertInstanceOf(IllegalStateException.class, throwing);
        assertEquals("All invocation ids are in use.", throwing.getMessage());

        NexusResult<byte[]> result = awaitTry(runtime.tryInvoke(1, TestCodec.args(SMALL_ARGS), TestCodec.BYTES,
            null));
        assertEquals(NexusResultState.LOCAL_FAILURE, result.state());
        assertInstanceOf(IllegalStateException.class, result.error().cause());
        assertSameFailure(throwing, thrownBy(result));

        // The single credit was returned each time: a call after the ids free up is sent.
        synchronized (lockOf()) {
            ids.clear();
        }
        CompletableFuture<NexusResult<Void>> next = runtime.tryInvokeTask(2, ArgumentWriter.NONE, null);
        int id = idOf(peer.expect(MessageTypes.INVOCATION));
        peer.send(MessageTypes.INVOCATION_RESULT, array(id, 1));
        assertTrue(awaitTry(next).isSuccess());
    }

    @SuppressWarnings("unchecked")
    private Set<Integer> reservedIds() throws ReflectiveOperationException {
        Field field = InvocationRuntime.class.getDeclaredField("reservedIds");
        field.setAccessible(true);
        return (Set<Integer>) field.get(runtime);
    }

    private Object lockOf() throws ReflectiveOperationException {
        Field field = InvocationRuntime.class.getDeclaredField("lock");
        field.setAccessible(true);
        return field.get(runtime);
    }

    @Test
    void aNullFormatterIsApiMisuse() throws Exception {
        connect();
        assertThrows(NullPointerException.class, () -> runtime.tryInvoke(1, ArgumentWriter.NONE, null, null));
    }

    // ------------------------------------------------------------------ cancel() on the Try future

    @Test
    void cancelAfterSendCompletesNormallyWithCanceledAndSendsTheCancellation() throws Exception {
        connect();
        CompletableFuture<NexusResult<byte[]>> call = runtime.tryInvoke(1, TestCodec.args(SMALL_ARGS),
            TestCodec.BYTES, null);
        assertEquals(1, idOf(peer.expect(MessageTypes.INVOCATION)));
        assertTrue(call.cancel(true));
        assertTrue(call.isDone());
        assertFalse(call.isCancelled());
        assertFalse(call.isCompletedExceptionally());
        assertEquals(NexusResultState.CANCELED, call.join().state());
        assertFalse(call.cancel(true), "already done");
        assertArrayEquals(array(1), peer.expect(MessageTypes.INVOCATION_CANCELLATION).body);
        // The id stays reserved until the late result, which is consumed.
        assertEquals(1, runtime.reservedIdCount());
        peer.send(MessageTypes.INVOCATION_RESULT, array(1, 1, new byte[] {0x01}));
        CompletableFuture<NexusResult<Void>> next = runtime.tryInvokeTask(2, ArgumentWriter.NONE, null);
        assertEquals(2, idOf(peer.expect(MessageTypes.INVOCATION)));
        peer.send(MessageTypes.INVOCATION_RESULT, array(2, 1));
        assertTrue(awaitTry(next).isSuccess());
        assertEquals(NexusResultState.CANCELED, call.join().state(), "the late result changes nothing");
        assertTrue(session.isConnected());
        assertEquals(0, runtime.reservedIdCount());
        assertEquals(0, runtime.pendingCalls());
    }

    @Test
    void cancelWhileWaitingForCreditSendsNothing() throws Exception {
        connect(1);
        CompletableFuture<NexusResult<Void>> first = runtime.tryInvokeTask(2, ArgumentWriter.NONE, null);
        assertEquals(1, idOf(peer.expect(MessageTypes.INVOCATION)));
        CompletableFuture<NexusResult<Void>> waiting = runtime.tryInvokeTask(2, ArgumentWriter.NONE, null);
        waitFor(() -> runtime.creditWaits() == 1);
        assertTrue(waiting.cancel(false));
        assertFalse(waiting.isCancelled());
        assertEquals(NexusResultState.CANCELED, waiting.join().state());
        assertEquals(0, runtime.creditWaits());

        peer.send(MessageTypes.INVOCATION_RESULT, array(1, 1));
        peer.send(MessageTypes.INVOCATION_CREDIT, array(1));
        assertTrue(awaitTry(first).isSuccess());
        // The credit was not used by the canceled call: the next call is sent with id 2.
        CompletableFuture<NexusResult<Void>> next = runtime.tryInvokeTask(2, ArgumentWriter.NONE, null);
        assertEquals(2, idOf(peer.expect(MessageTypes.INVOCATION)));
        peer.send(MessageTypes.INVOCATION_RESULT, array(2, 1));
        assertTrue(awaitTry(next).isSuccess());
    }

    @Test
    void cancelAfterCompletionReturnsFalseAndKeepsTheResult() throws Exception {
        connect();
        CompletableFuture<NexusResult<byte[]>> call = runtime.tryInvoke(1, TestCodec.args(SMALL_ARGS),
            TestCodec.BYTES, null);
        peer.expect(MessageTypes.INVOCATION);
        peer.send(MessageTypes.INVOCATION_RESULT, array(1, 1, new byte[] {0x01}));
        NexusResult<byte[]> result = awaitTry(call);
        assertFalse(call.cancel(true));
        assertSame(result, call.join());
    }

    @Test
    void cancelingWhileALargeArgumentStreamsStopsTheStream() throws Exception {
        GatedTransport transport = gatedConnect();
        byte[] args = largeArguments(300_000);
        CompletableFuture<NexusResult<byte[]>> call = runtime.tryInvoke(1, TestCodec.args(args), TestCodec.BYTES,
            null);
        assertEquals(1, idOf(peer.expect(MessageTypes.MESSAGE_START)));
        peer.expect(MessageTypes.MESSAGE_CHUNK);
        assertTrue(call.cancel(true));
        assertEquals(NexusResultState.CANCELED, call.join().state());
        transport.open();
        assertArrayEquals(array(1, 0, 2), drainToAbort());
        waitFor(() -> runtime.pendingCalls() == 0);
    }

    @Test
    void notConnectedTryCallsCanBeCanceledBeforeTheyComplete() throws Exception {
        CompletableFuture<Void> gate = new CompletableFuture<>();
        ClientProxyInvoker invoker = new ClientProxyInvoker(task -> gate.thenRun(task));
        CompletableFuture<NexusResult<Void>> call = invoker.tryInvokeTask(2, ArgumentWriter.NONE, null);
        assertTrue(call.cancel(true));
        assertFalse(call.isCompletedExceptionally());
        assertEquals(NexusResultState.CANCELED, call.join().state());
        CompletableFuture<NexusSendResult> send = invoker.tryInvokeVoid(3, ArgumentWriter.NONE);
        assertFalse(send.cancel(true), "a fire-and-forget Try future cannot be canceled");
        assertFalse(send.isDone());
        gate.complete(null);
        assertEquals(NexusSendState.NOT_CONNECTED, send.get(5, TimeUnit.SECONDS).state());
        assertEquals(NexusResultState.CANCELED, call.join().state(), "the first outcome wins");
    }

    // ------------------------------------------------------------------ fire-and-forget

    @Test
    void aFireAndForgetTryCallIsSentOnceWritten() throws Exception {
        connect();
        CompletableFuture<NexusSendResult> send = runtime.tryInvokeVoid(3, TestCodec.args(SMALL_ARGS));
        assertArrayEquals(array(0, 3, 1, SMALL_ARGS), peer.expect(MessageTypes.INVOCATION).body);
        NexusSendResult result = awaitTry(send);
        assertEquals(NexusSendState.SENT, result.state());
        assertTrue(result.isSent());
        assertNull(result.error());
        assertEquals(DisconnectReason.NONE, result.disconnectReason());
        result.throwIfFailed();
        assertFalse(send.cancel(true));
    }

    @Test
    void fireAndForgetFailuresMapAsTheThrowingSurfaceReportsThem() throws Exception {
        connect();
        IllegalStateException writerFailure = new IllegalStateException("cannot write");
        ArgumentWriter failing = writer -> {
            throw writerFailure;
        };
        assertSame(writerFailure, assertThrows(IllegalStateException.class, () -> runtime.invokeVoid(3, failing)));
        NexusSendResult local = awaitTry(runtime.tryInvokeVoid(3, failing));
        assertEquals(NexusSendState.LOCAL_FAILURE, local.state());
        assertSame(writerFailure, local.error().cause());
        assertSame(writerFailure, assertThrows(IllegalStateException.class, local::throwIfFailed));

        byte[] args = largeArguments(4 * 1024 * 1024);
        NexusMessageTooLargeException voidThrows = assertThrows(NexusMessageTooLargeException.class,
            () -> runtime.invokeVoid(3, TestCodec.args(args)));
        NexusSendResult tooLarge = awaitTry(runtime.tryInvokeVoid(3, TestCodec.args(args)));
        assertEquals(NexusSendState.TOO_LARGE, tooLarge.state());
        assertEquals(args.length, tooLarge.error().size());
        assertEquals(session.sendMaxMessageSize(), tooLarge.error().limit());
        assertSameFailure(voidThrows, assertThrows(NexusMessageTooLargeException.class, tooLarge::throwIfFailed));
    }

    @Test
    void aFireAndForgetTryCallWaitingForCreditWhenTheSessionEndsIsDisconnected() throws Exception {
        connect(1);
        CompletableFuture<NexusResult<Void>> first = runtime.tryInvokeTask(2, ArgumentWriter.NONE, null);
        peer.expect(MessageTypes.INVOCATION);
        CompletableFuture<NexusSendResult> send = runtime.tryInvokeVoid(3, TestCodec.args(SMALL_ARGS));
        CompletableFuture<Void> ignoreReturn = runtime.invokeIgnoreReturn(3, 1, SMALL_ARGS);
        waitFor(() -> runtime.creditWaits() == 2);
        peer.server().endStream();
        DisconnectReason reason = session.closedInternal().get(5, TimeUnit.SECONDS);

        NexusSendResult result = awaitTry(send);
        assertEquals(NexusSendState.DISCONNECTED, result.state());
        assertEquals(reason, result.disconnectReason());
        Throwable thrown = assertThrows(CancellationException.class, result::throwIfFailed);
        assertSameFailure(failure(ignoreReturn), thrown);
        assertEquals(reason, assertInstanceOf(SessionClosedException.class, thrown.getCause()).reason());
        assertEquals(NexusResultState.DISCONNECTED, awaitTry(first).state());
    }

    @Test
    void aRefusedStreamedFireAndForgetArgumentPassesTheAbortReasonOn() throws Exception {
        GatedTransport transport = gatedConnect();
        byte[] args = largeArguments(300_000);
        CompletableFuture<NexusSendResult> tooLarge = runtime.tryInvokeVoid(3, TestCodec.args(args));
        refuse(transport, 1);
        NexusSendResult refused = awaitTry(tooLarge);
        assertEquals(NexusSendState.TOO_LARGE, refused.state());
        assertEquals(0, refused.error().size());
        assertEquals(session.sendMaxMessageSize(), refused.error().limit());
        afterRefusal(transport, 1);

        // The throwing surface reports a refusal as busy, whatever the reason, and throwIfFailed throws the same.
        CompletableFuture<Void> ignoreReturn = runtime.invokeIgnoreReturn(3, 1, args);
        refuse(transport, 1);
        Throwable busy = failure(ignoreReturn);
        assertInstanceOf(NexusBusyException.class, busy);
        assertEquals("The server has no room for the argument right now.", busy.getMessage());
        assertSameFailure(busy, assertThrows(NexusBusyException.class, refused::throwIfFailed));
        afterRefusal(transport, 2);

        CompletableFuture<NexusSendResult> busySend = runtime.tryInvokeVoid(3, TestCodec.args(args));
        refuse(transport, 0);
        NexusSendResult busyResult = awaitTry(busySend);
        assertEquals(NexusSendState.LOCAL_FAILURE, busyResult.state());
        assertSameFailure(busy, assertInstanceOf(NexusBusyException.class, busyResult.error().cause()));
        assertSameFailure(busy, assertThrows(NexusBusyException.class, busyResult::throwIfFailed));
        afterRefusal(transport, 3);
    }

    // ------------------------------------------------------------------ result types

    @Test
    void stateCodesAreTheContractCodes() {
        int[] codes = {0, 1, 2, 3, 4, 5, 6, 7};
        NexusResultState[] states = NexusResultState.values();
        assertEquals(codes.length, states.length);
        for (int i = 0; i < codes.length; i++) {
            assertEquals(codes[i], states[i].code());
            assertSame(states[i], NexusResultState.fromCode(codes[i]));
        }
        assertEquals(List.of(0, 4, 5, 6, 7), List.of(NexusSendState.SENT.code(), NexusSendState.DISCONNECTED.code(),
            NexusSendState.NOT_CONNECTED.code(), NexusSendState.TOO_LARGE.code(),
            NexusSendState.LOCAL_FAILURE.code()));
        for (NexusSendState state : NexusSendState.values()) {
            assertSame(state, NexusSendState.fromCode(state.code()));
        }
        assertThrows(IllegalArgumentException.class, () -> NexusResultState.fromCode(8));
        assertThrows(IllegalArgumentException.class, () -> NexusSendState.fromCode(1));
    }
}
