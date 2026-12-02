# Java runtime contract (generated code ↔ runtime)

Consumers: the Java emitters in `src/NexNet.Generator/Targets/Java/` and the runtime in
`clients/java/nexnet-client`. This is a stable contract: a change must update every consumer in one PR.

The Java client is `com.dtronix:nexnet-client`, package `com.dtronix.nexnet`, built in `clients/java`. This page
describes the API that generated code compiles against and the rules both sides follow. The JavaScript counterpart is
`docs/internals/js-runtime-contract.md`.

## 1. Build

| Item | Value |
|---|---|
| Build | Gradle wrapper (`clients/java/gradlew`, Gradle 9.8.2), Kotlin DSL, versions in `gradle/libs.versions.toml` |
| Gate | `clients/java/gradlew -p clients/java check` (JDK 21; no Android SDK) |
| Bytecode | `--release 11`, compiled with a JDK 21 toolchain, `-Xlint:all -Werror` |
| Android floor | API 24: `check` runs `animalSnifferMain` against `net.sf.androidscents.signature:android-api-level-24:7.0_r2` |
| Javadoc | Built in `check` with doclint (`all,-missing`) and `-Werror` |
| Tests | JUnit 5 (5.14.x, which still runs on Java 11). Test JVM: `-Pnexnet.testJava=11` or `21` (default 21); Gradle provisions a missing JDK through the Foojay resolver |
| Version | Read from `<Version>` in `src/NexNet/NexNet.csproj` (lockstep with NuGet and npm); exposed as `NexusRuntime.VERSION` |
| Jar | `Automatic-Module-Name: com.dtronix.nexnet`; sources and javadoc jars |
| Dependencies | None at run time. JSpecify (`org.jspecify:jspecify`) is a `compileOnlyApi` dependency: it reaches consumers' compile classpath, so generated code and user code that see its `@Nullable` compile without declaring it, but it is not needed at run time |

The convention plugin `nexnet.java-library` (`clients/java/build-logic`) applies all of the above to every library.
Animal Sniffer is called through the `org.codehaus.mojo:animal-sniffer` library by the `AnimalSnifferCheck` task
rather than a third-party Gradle plugin, which used APIs Gradle 10 removes.

APIs absent on API 24 fail `check`: `java.net.http`, `java.util.concurrent.Flow` (API 30), `java.util.Base64`
(API 26), `java.time` (API 26), `SSLParameters.setApplicationProtocols` (API 29), and also
`Long.toUnsignedString`/`parseUnsignedLong`/`divideUnsigned` (API 26; use `UnsignedLongs`). Tests are not checked.

## 2. Packages

| Package | Contents |
|---|---|
| `com.dtronix.nexnet` | `CancellationToken`, `CancellationTokenSource`, `Registration`, `DisconnectReason`, `TransportError`, exceptions, the call results `NexusResult<T>`, `NexusSendResult`, `NexusCallError`, `NexusResultState`, `NexusSendState` (section 3.7), value types (`NexusDateTime`, `NexusDateTimeKind`, `NexusDateTimeOffset`, `NexusTimeSpan`, `NexusDateOnly`, `NexusTimeOnly`, `NexusDecimal`, `NexusVersion`, `Tuple1`..`Tuple7`, `UnsignedLongs`), `NexusRuntime` |
| `com.dtronix.nexnet.serialization` | `Formatter<T>`, `MsgPackWriter`, `MsgPackReader`, `MsgPackType`, `MsgPackException`, `FormatterRegistry` |
| `com.dtronix.nexnet.spi` | Generated-code SPI: `ProxyBase`, `ProxyInvoker`, `ArgumentWriter`, `PipeArgumentWriter`, `ClientNexusBase`, `InvocationContext`, `HandshakeDescriptor`, `ClientNexusHooks` |
| `com.dtronix.nexnet.client` | `NexusClient`, `ClientConfig`, `TlsOptions`, `TransportKind`, `ConnectionState`, `ConnectionResult`, `StateListener`, `ClientSessionContext` |
| `com.dtronix.nexnet.logging` | `NexusLogger`, `NexusLogLevel` (section 6.2) |
| `com.dtronix.nexnet.session` | Session core: `NexusSession`, `SessionOptions`, `MessageHandler`, `Frame`, `InboundFrame`, `ControlSender`, `ControlSource`, `SessionTimers`, `NexusExecutors`, `SerialExecutor`, `SessionCounters`, `SessionClosedException`, `ProgressProbe`, `SessionObserver`, `SessionObservers`, `SessionMetricsSink`. Runtime-internal (sections 6.5, 6.9 and 6.10) |
| `com.dtronix.nexnet.transport` | `Transport`, `Transport.Connector`, `NexusConnector`, `TlsTrust` (sections 6.3, 6.4, 6.8) |
| `com.dtronix.nexnet.invocation` | `InvocationRuntime`, `ClientProxyInvoker`, `InvocationOptions`, `NexusRemoteError`, `RemoteExceptionDetail`, `InvocationCounters`, `SessionBudget`, `PayloadCodec` (section 6.7) |
| `com.dtronix.nexnet.pipes` | `NexusDuplexPipe`, `NexusDuplexChannel<T>`, `NexusChannelReader<T>`, `NexusChannelWriter<T>` |
| `com.dtronix.nexnet.collections` | `NexusList<T>`, `NexusListChange<T>`, `NexusCollectionState`, `NexusCollectionMode`, `NexusListClient<T>` (the runtime implementation) |
| `com.dtronix.nexnet.reconnect` | `ReconnectionPolicy`, `DefaultReconnectionPolicy` (0/2/10/30 s) |
| `com.dtronix.nexnet.pool` | `NexusClientPool`, `NexusClientPoolConfig`, `RentedNexusClient` |
| `com.dtronix.nexnet.diagnostics` | `Diagnostics` (leak-audit counters, `snapshot(client)`), `NexusSessionSnapshot`, `NexusInvocationSnapshot`, `NexusBudgetSnapshot`, `NexusPipeSnapshot`, `NexusLargeMessageSnapshot` and the other snapshot types (section 6.10) |
| `com.dtronix.nexnet.metrics` | `NexusMetrics`, `NexusMetricsListener`, `MeasurementObserver`, `NexusInstruments`, `NexusInstrument`, `InstrumentKind`, `MetricTags` (section 6.10) |

The value types and tuples live in the root package because the generator's type mapper (`JavaTarget`) emits
`com.dtronix.nexnet.NexusDateTime`, `com.dtronix.nexnet.Tuple2` and so on. C# `decimal` maps to
`java.math.BigDecimal`; `NexusDecimal` is the codec's four-integer form. `BigDecimal` loses the sign of a negative
zero (section 5).

Skeleton bodies throw `UnsupportedOperationException("not implemented")`. Pure data types (exceptions, enums,
tuples, value-type storage and equality, `HandshakeDescriptor`, `ClientConfig`, `TlsOptions`), cancellation and
`DefaultReconnectionPolicy` are implemented and tested.

## 3. What generated code uses

Generated code may use only the members listed here. Implementations may add public members (additive), but must
not change or remove these without a contract change that updates every consumer.

### 3.1 Formatters

```java
public interface Formatter<T> {
    void write(MsgPackWriter writer, @Nullable T value);
    @Nullable T read(MsgPackReader reader);
}
```

- The runtime provides the built-ins (`com.dtronix.nexnet.serialization.Formatters`). Formatters are stateless and
  thread-safe. The generated formatters are described in section 3.1.1.
- `MsgPackWriter`: `writeNil`, `writeBoolean`, `writeInt(long)`, `writeUInt64(long bits)`, `writeFloat`,
  `writeDouble`, `writeString`, `writeBinary`, `writeArrayHeader`, `writeMapHeader`, `writeExtHeader(type, length)`,
  `writeRaw`, `size`, `toByteArray`.
- `MsgPackReader(byte[], offset, length)`: `peekType`, `tryReadNil`, `readBoolean`, `readLong`, `readInt`,
  `readUInt64`, `readFloat`, `readDouble`, `readString`, `readBinary`, `readArrayHeader`, `readMapHeader`,
  `readExtHeader`, `lastExtType`, `readRaw`, `skip`, `remaining`. Malformed input throws `MsgPackException`.
- Adding methods to this API is not a contract change; changing or removing them is.

### 3.1.1 Generated types and formatters

The Java emitter writes one file per declared .NET type, and the formatters in a sub-package:

| File | Contents |
|---|---|
| `<package>/<Type>.java` | One flat package (`NexNetJavaPackage`). Nested .NET types are flattened to `Outer_Inner` |
| `<package>/formatters/Formatters.java` | A `public static final Formatter<X>` constant per non-generic type, named as the type (`Formatters.InteropItem`), and a factory per generic type (`Formatters.InteropBox(Formatter<T>)`). Abstract objects have none |
| `<package>/formatters/UserFormatters.java` | Only when a `[NexusTargetFormatter<T>(NexusTargets.Java, "fqcn")]` mapping exists (a type with a C# `[NexusFormatter]` needs a hand-written native formatter; without the mapping the generator reports NEXNET040): one `Formatter<Object>` field per hand-written formatter class, instantiated with its public no-argument constructor. A missing class fails the Java compilation |

`Formatters`, `UserFormatters` and `formatters` are reserved type names (NEXNET041).

Type shapes:

- **Objects** (`[NexusObject]` classes, structs and records) are mutable classes: private fields, a no-argument
  constructor, an all-members constructor in key order, and `getX`/`setX` accessors. Every object has value
  `equals`, `hashCode` and `toString`, so it works in a `Set`, as a `Map` key and with a list's `remove`.
  Structs are `final`. A non-generic `[NexusObject]` base class is extended; a generic one has its members copied.
- **Members** that may be null are annotated JSpecify `@Nullable`. A field starts at its C# initializer when the IR
  records a literal one, otherwise at C# `default(T)`.
- **Wire form.** An object is a MessagePack array with nil in the key gaps. Reading accepts fewer elements (an older
  peer: the missing members are `default(T)`) and more (a newer peer: skipped). Struct types refuse null both ways.
- **Enums** are open value classes, not Java `enum`s: a constant per member, `value()`, and `of(v)` for any value
  of the underlying type. `[Flags]` enums add `or`, `and` and `has`.
- **Unions** over an abstract class are an abstract class, and unions over an interface are an interface. Case
  classes extend or implement them. A union is written as `[tag, value]`.
- **User-formatter types.** Members whose .NET type has a custom `[NexusFormatter]` are typed `Object`. They are
  read and written through `UserFormatters`.

### 3.2 Handshake

The emitter writes one constant per export from the IR (`handshake`, `clientAcceptedIds`):

```java
public static final HandshakeDescriptor DESCRIPTOR = new HandshakeDescriptor(
    "X.Y.Z",             // NexusRuntime.VERSION the code was generated for; major.minor must match the runtime
    "v2",                // handshake.version, or null when the server API is unversioned (max 16 chars)
    123456789,           // handshake.serverNexusHash (opaque; never recomputed)
    -987654321,          // handshake.clientNexusHash
    new int[] {0, 1, 4}  // clientAcceptedIds[].id; the hash is always clientNexusHash
);
```

### 3.3 Proxy

```java
public final class ChatServerProxy extends ProxyBase {
    public ChatServerProxy(ProxyInvoker invoker) { super(invoker); }

    // C# void Notify(string text): fire and forget
    public void notify(String text) {
        invokeVoid(0, w -> { w.writeArrayHeader(1); Formatters.STRING.write(w, text); });
    }

    // C# ValueTask Ping()
    public CompletableFuture<Void> ping() { return invokeTask(1, ArgumentWriter.NONE, null); }

    // C# ValueTask<int> Add(int a, int b, CancellationToken ct): two overloads
    public CompletableFuture<Integer> add(int a, int b) { return add(a, b, CancellationToken.NONE); }
    public CompletableFuture<Integer> add(int a, int b, CancellationToken cancellationToken) {
        return invoke(2, w -> { w.writeArrayHeader(2); Formatters.INT.write(w, a); Formatters.INT.write(w, b); },
            Formatters.INT, cancellationToken);
    }

    // C# ValueTask Upload(INexusDuplexPipe pipe, string name): the pipe is written as its initial id
    public CompletableFuture<Void> upload(NexusDuplexPipe pipe, String name) {
        return invokePipe(3, pipe, (w, pipeId) -> {
            w.writeArrayHeader(2); w.writeInt(pipeId); Formatters.STRING.write(w, name); });
    }

    // C# ValueTask Stream(INexusDuplexChannel<Message> channel)
    public CompletableFuture<Void> stream(NexusDuplexChannel<Message> channel) {
        return invokeChannel(4, channel, (w, pipeId) -> { w.writeArrayHeader(1); w.writeInt(pipeId); });
    }

    // C# [NexusCollection(NexusCollectionMode.BiDirectional)] INexusList<string> Names { get; }
    public NexusList<String> names() { return list(5, NexusCollectionMode.BI_DIRECTIONAL, Formatters.STRING); }
}
```

| C# return | Java return | `ProxyBase` method |
|---|---|---|
| `void` | `void` | `invokeVoid(id, args)` |
| `ValueTask` | `CompletableFuture<Void>` | `invokeTask(id, args, token)` |
| `ValueTask<T>` | `CompletableFuture<T>` (boxed) | `invoke(id, args, formatter, token)` |
| pipe parameter | `CompletableFuture<Void>` (sent) | `invokePipe(id, pipe, args)` |
| channel parameter | `CompletableFuture<Void>` (sent) | `invokeChannel(id, channel, args)` |
| `INexusList<T>` property | `NexusList<T>` | `list(id, mode, itemFormatter)` |

Every proxy also has `tryCall()`, the non-throwing view of its `void`, `ValueTask` and `ValueTask<T>` methods
(section 3.7).

- `ArgumentWriter` writes the array header (`serializedCount`) and the arguments in `wireIndex` order;
  `ArgumentWriter.NONE` sends an empty argument payload (no serialized arguments).
- `PipeArgumentWriter` receives the runtime-assigned initial pipe id (1–255) and writes it at the pipe or channel's
  wire position. Pipe and channel methods are sent with `IgnoreReturn | DuplexPipe`.
- The token argument is null or `CancellationToken.NONE` when the method takes no token.
- Returned futures complete on the callback executor. `future.cancel(true)` sends `InvocationCancellation`.
- **Collections ([#188](https://github.com/Dtronix/NexNet/pull/188), [#189](https://github.com/Dtronix/NexNet/pull/189)).** `list(collectionId, mode, itemFormatter)` takes the collection's mode from the IR
  (`CollectionIr`, from the server nexus's `[NexusCollection(mode)]`): `UNSET`, `SERVER_TO_CLIENT`, `BI_DIRECTIONAL`
  or `RELAY`. The mode is not sent on the wire (specification section 12.2). The runtime returns the same instance
  for a collection id on every call, for the life of the client. See section 3.6.

### 3.4 Client nexus

```java
public abstract class ChatClientNexusBase extends ClientNexusBase<ChatServerProxy> {
    protected abstract CompletableFuture<Integer> square(int value, CancellationToken cancellationToken);
    protected abstract void message(String text);
    // C# ValueTask Receive(INexusDuplexPipe pipe) and ValueTask Feed(INexusDuplexChannel<Message> channel)
    protected abstract CompletableFuture<Void> receive(NexusDuplexPipe pipe);
    protected abstract CompletableFuture<Void> feed(NexusDuplexChannel<Message> channel);

    @Override
    protected CompletableFuture<Void> dispatch(int methodId, MsgPackReader args, InvocationContext ctx) {
        switch (methodId) {
            case 0: { args.readArrayHeader(); int v = Formatters.INT.read(args);
                      return ctx.result(square(v, ctx.cancellationToken()), Formatters.INT); }
            case 1: { args.readArrayHeader(); message(Formatters.STRING.read(args)); return ctx.noResult(); }
            // Pipe and channel methods return ctx.result(future): the runtime closes the pipe when it completes.
            case 2: { args.readArrayHeader(); return ctx.result(receive(ctx.pipe(args.readInt()))); }
            case 3: { args.readArrayHeader();
                      return ctx.result(feed(ctx.channel(args.readInt(), Message.FORMATTER))); }
            default: throw new IllegalArgumentException("Unknown method id " + methodId);
        }
    }
}
```

- Lifecycle hooks (override in user code): `onConnected(boolean isReconnected)`, `onDisconnected()`,
  `onReconnecting()`, each returning `CompletableFuture<Void>`. `context()` returns the `ClientSessionContext`.
- `InvocationContext.result(future, formatter)` for `ValueTask<T>`, `result(future)` for `ValueTask`,
  `noResult()` for `void` methods only. Pipe and channel arguments: `ctx.pipe(id)`, `ctx.channel(id, formatter)`.
- **Pipe and channel methods return `ctx.result(future)`** with the user method's future ([#168](https://github.com/Dtronix/NexNet/pull/168)). They
  are invoked with `IgnoreReturn | DuplexPipe`, so no result is sent, but the runtime closes the method's pipes
  (specification section 7.6) and finishes the invocation only when that future completes. `noResult()` completes
  at once, so it would close the pipe before the method has used it. A pipe method's execution slot is freed as soon
  as its pipe opens (specification section 8), so long-running pipe methods don't block other invocations.
- The runtime validates the id against `HandshakeDescriptor.acceptsMethod` before dispatch.
- Methods with `separatePool` in the IR: the generated base overrides `protected boolean separatePool(int methodId)`
  to return true for their ids; the runtime runs them in the separate invocation pool.
- The runtime calls the protected members through `ClientNexusHooks` (runtime-only; generated code never does).

### 3.5 Factory

```java
public final class ChatClient {
    public static NexusClient<ChatServerProxy> create(ClientConfig config, ChatClientNexusBase nexus) {
        return NexusClient.create(config, ChatHandshake.DESCRIPTOR, nexus, ChatServerProxy::new);
    }

    // A custom transport, or the default one with extra upgrade headers (NexusConnector.builder()).
    public static NexusClient<ChatServerProxy> create(ClientConfig config, ChatClientNexusBase nexus,
                                                      Transport.Connector connector) {
        return NexusClient.create(config, ChatHandshake.DESCRIPTOR, nexus, ChatServerProxy::new, connector);
    }
}
```

- **Class names.** Each export's classes share a stem: the export name without a trailing `ServerNexus`, or
  else without a trailing `Nexus` (`ChatServerNexus` and `ChatNexus` both give `Chat`; a name that is only the
  suffix is kept whole). The files are `<Stem>Handshake`, `<Stem>ServerProxy`, `<Stem>ClientNexusBase` and
  `<Stem>Client`. Two exports with the same stem in one package are NEXNET047.
- **Base-member clashes.** A method or collection accessor whose Java name equals a member of the generated
  class's base gets a trailing `_`: on the proxy, `ProxyBase`'s `invoke`, `invokeTask`, `invokeVoid`,
  `invokePipe`, `invokeChannel`, `list`, `tryInvoke`, `tryInvokeTask` and `tryInvokeVoid`; on the client nexus base, `ClientNexusBase`'s `context`,
  `onConnected`, `onDisconnected`, `onReconnecting`, `dispatch`, `separatePool`, `onInvocationException`
  and `bind`. So a C# `Invoke` method is `invoke_()` in Java.
- **`tryCall` collision.** A method or collection accessor whose Java name is `tryCall` collides with the generated
  Try accessor (section 3.7). It is not renamed: the generator reports NEXNET041 and does not emit the export. The
  `TryProxy` inner class takes the proxy's method names unchanged, so the escaping above applies to it as well.

### 3.6 Collections

`NexusList<T>` (`com.dtronix.nexnet.collections`), implemented by `NexusListClient<T>`, is the client replica of a
server `INexusList<T>` (protocol specification section 12):

- `enable()` returns `CompletableFuture<Boolean>`. It opens a collection pipe on the current session, and completes
  true after the initial reset, false if the pipe closes first. It fails with `NexusBusyException` when the server
  refuses (limit or authorization) and with `IllegalStateException` when not connected. `disable()`, `ready()`
  (a new future per enable, failed if that enable ends before its reset), `disabled()` and `state()`
  (`NexusCollectionState`).
- `disable()` completes once the collection's pipe is freed: the server confirmed the close and the pipe's slot,
  window and id are released (`PipeManager.whenFreed`, C# `WaitFreedAsync`), so an `enable()` right after it is
  not refused by a pipe limit of 1. It waits at most the session's progress timeout for the server's confirmation.
  `disabled()` completes when the list is disabled, before the pipe is freed.
- The `java.util.List` view is read-only. It reads an immutable snapshot (iterators keep theirs), and its mutators
  throw `UnsupportedOperationException`.
- Mutations return `CompletableFuture<Boolean>`: `addAsync`, `insertAsync`, `removeAsync(item)` (first item
  `equals` to it; false and nothing sent when none), `removeAtAsync`, `replaceAsync`, `moveAsync`, `clearAsync`.
  - Each completes true on the server's Ack, and false on Noop, on an Ack change that fails validation, or when the
    pipe closes.
  - One request is in flight at a time. A request is built from the snapshot current when its turn comes, and
    waits for the reset.
  - The future fails locally with `IllegalStateException` in a read-only mode or when not enabled, and with
    `IndexOutOfBoundsException` for a negative index.
- `addChangeListener(Consumer<NexusListChange<T>>)` returns a `Registration`. Changes are delivered in order on
  the callback executor:
  - ADD for Insert, REMOVE for Remove, REPLACE for Replace, MOVE for Move, and RESET for Clear;
  - RESET then READY after a reset;
  - RESET when the pipe closes.
- After a reconnect, collections are not resumed: the application calls `enable()` again and receives a full reset.
- `NexusListClient.setProcessTestHook(Supplier<? extends @Nullable CompletionStage<?>>)` is a test hook, not for
  applications (C# `NexusBroadcastClient.ProcessTestHook`; the JVM interop host's `list.throttle` uses it). The hook is
  called on the list's processing lane before each received list message is processed, and must not block. While the
  stage it returns is incomplete, the list neither processes nor reads anything more from its pipe (the lane is free
  for other work), so it grants the server no pipe credit: a slow or stalled consumer. Null, or a completed stage, goes
  on at once. A hook that throws, or a stage that fails, is logged at `DEBUG` and ignored. `null` removes the hook; a
  message already waiting for a removed hook still waits for its stage.
- Generated item formatters run with the session's payload codec. `ResetValues` arrays (array, `bin`, ext 78) are
  split by the runtime, which hands each element to the item formatter as one value.

### 3.7 Non-throwing results (Try surface)

**Amendment: Try surface ([#425](https://github.com/Dtronix/NexNet/pull/425)).** Every generated proxy gets a second surface next to its methods, the Java counterpart of
the C# `Proxy.Try` (`NexusResult<T>`, `NexusResult`, `NexusSendResult` in `NexNet.Invocation`). A Try call returns
its outcome as a value: its future never completes exceptionally for a network, remote, send or cancellation
outcome. The methods of sections 3.3 and 4 keep their exact behavior (exception types, messages, causes, executor).
The state codes are shared with C# and JavaScript (JS runtime contract section 3.11) and travel in the interop
control protocol's `tryInvoke` (interop-control-protocol.md section 6.5.1).

**Generated shape.**

```java
public final class ChatServerProxy extends ProxyBase {
    private final TryProxy tryProxy = new TryProxy();

    /** The non-throwing view of this proxy; the same instance on every call. */
    public TryProxy tryCall() { return tryProxy; }

    public final class TryProxy {   // inner class: calls the protected tryInvoke* of the enclosing proxy
        // C# void Notify(string text)
        public CompletableFuture<NexusSendResult> notify(String text) {
            return tryInvokeVoid(0, w -> { w.writeArrayHeader(1); Formatters.STRING.write(w, text); });
        }
        // C# ValueTask Ping()
        public CompletableFuture<NexusResult<Void>> ping() { return tryInvokeTask(1, ArgumentWriter.NONE, null); }
        // C# ValueTask<int> Add(int a, int b, CancellationToken ct): the same two overloads as the proxy
        public CompletableFuture<NexusResult<Integer>> add(int a, int b) { return add(a, b, CancellationToken.NONE); }
        public CompletableFuture<NexusResult<Integer>> add(int a, int b, CancellationToken cancellationToken) {
            return tryInvoke(2, w -> { w.writeArrayHeader(2); Formatters.INT.write(w, a); Formatters.INT.write(w, b); },
                Formatters.INT, cancellationToken);
        }
    }
}
```

| C# return | `TryProxy` method returns | `ProxyBase` method |
|---|---|---|
| `void` | `CompletableFuture<NexusSendResult>` | `tryInvokeVoid(id, args)` |
| `ValueTask` | `CompletableFuture<NexusResult<Void>>` (value null) | `tryInvokeTask(id, args, token)` |
| `ValueTask<T>` | `CompletableFuture<NexusResult<T>>` (boxed `T`) | `tryInvoke(id, args, formatter, token)` |
| pipe or channel parameter | none: the method is not on `TryProxy` | |
| `INexusList<T>` property | none | |

- The Try surface is always generated; there is no attribute or target option for it.
- `ProxyBase` gains the protected final `tryInvoke`, `tryInvokeTask` and `tryInvokeVoid`, and `ProxyInvoker` the
  methods of the same names and signatures, implemented by `ClientProxyInvoker` and `InvocationRuntime`. They share
  the code of `invoke`, `invokeTask` and `invokeVoid` (argument writing, size check, credit wait, id, send, result
  read) and differ only in how the call's future is completed.
- A method or collection named `tryCall` is NEXNET041 (section 3.5).

**Result types** (`com.dtronix.nexnet`, final classes and enums; Java 11, no records or sealed types):

| Type | Members |
|---|---|
| `NexusResultState` (enum) | `SUCCESS(0)`, `REMOTE_ERROR(1)`, `UNAUTHORIZED(2)`, `CANCELED(3)`, `DISCONNECTED(4)`, `NOT_CONNECTED(5)`, `TOO_LARGE(6)`, `LOCAL_FAILURE(7)`; `code()`, `static fromCode(int)` (`IllegalArgumentException` for another code) |
| `NexusSendState` (enum) | `SENT(0)`, `DISCONNECTED(4)`, `NOT_CONNECTED(5)`, `TOO_LARGE(6)`, `LOCAL_FAILURE(7)`; `code()`, `static fromCode(int)` |
| `NexusResult<T>` | `state()`, `isSuccess()`, `@Nullable T value()` (null unless `SUCCESS`, and null for `ValueTask`), `@Nullable NexusCallError error()` (null on `SUCCESS`, non-null otherwise), `disconnectReason()` (`DisconnectReason.NONE` unless `DISCONNECTED`), the convenience getters `remoteErrorCode()`, `remoteExceptionType()`, `remoteMessage()` (the error's fields, null unless `REMOTE_ERROR`), `getValueOrThrow()`, `throwIfFailed()`, `toString()` |
| `NexusSendResult` | `state()`, `isSent()`, `@Nullable NexusCallError error()` (null on `SENT`), `disconnectReason()`, `throwIfFailed()`, `toString()` |
| `NexusCallError` | `@Nullable Integer code()`, `@Nullable String remoteType()`, `@Nullable String remoteMessage()` (`REMOTE_ERROR`: the remote error code, exception type and message, each null when the server sent none), `long size()`, `long limit()` (`TOO_LARGE`: the sizes the throwing surface reports; -1 otherwise), `@Nullable Throwable cause()` (`LOCAL_FAILURE` only, below) |

The numeric codes are part of the contract and equal the C# `NexusResultState`/`NexusSendState` values. Results have
no public constructors; only the runtime creates them.

**No exceptions on the Try path.** The error is a value. For `REMOTE_ERROR`, `UNAUTHORIZED`, `CANCELED`,
`DISCONNECTED`, `NOT_CONNECTED` and `TOO_LARGE` the runtime creates no exception (and so captures no stack trace) for
a Try call; `getValueOrThrow()` and `throwIfFailed()` create the exception when they are called, a new one per call.
`LOCAL_FAILURE` carries in `cause()` the exception that already exists for that failure (the argument writer's or
result formatter's exception and the wrappers listed below); it is rethrown as is.

**Mapping of today's outcomes.** Each row is a way a call ends today, with the exception the throwing future
completes with (what `ExecutionException.getCause()` returns, or the `CancellationException` itself) and the state
the Try call reports for it.

Methods with a result (`invoke`, `invokeTask`):

| Situation | Throwing surface today | Try state and error |
|---|---|---|
| Result `CompletedResult`, read by the formatter | the value (`null` for `invokeTask`) | `SUCCESS`, value |
| No runtime attached (`ClientProxyInvoker`) | `IllegalStateException("The client is not connected.")` | `NOT_CONNECTED` |
| Token canceled before the call | `CancellationException("The invocation was canceled before it was sent.")` | `CANCELED` |
| Token canceled, or `future.cancel(...)`, while waiting for credit, sending or awaiting the result | `CancellationException` of `CompletableFuture.cancel` (no message); `InvocationCancellation` sent when the call was sent | `CANCELED`; the same cancellation is sent |
| Result `Canceled` from the server | `CancellationException("The server canceled the invocation.")` | `CANCELED` |
| The argument writer throws | that `RuntimeException` | `LOCAL_FAILURE`, `cause` = it |
| Arguments, or the framed body, larger than `session.sendMaxMessageSize()` | `NexusMessageTooLargeException(size, limit)` | `TOO_LARGE`, `size`, `limit` |
| Streamed argument refused by `MessageAbort` `TooLarge` | `NexusMessageTooLargeException(0, sendMaxMessageSize)` | `TOO_LARGE`, `size` 0, `limit` |
| Streamed argument refused by `MessageAbort` `Busy` | `NexusBusyException("The server has no room for the argument right now.")` | `LOCAL_FAILURE`, `cause` = that exception |
| Session closed while the call waited for credit, before it took an id, when its frame failed to send, or while it awaited the result (`onClosed`, gate closed, `sendCall` after close, `onSendFailed`) | `CancellationException("The session closed.")` with cause `SessionClosedException(reason)` | `DISCONNECTED`, `disconnectReason()` = the reason (`closeReason`, else `session.disconnectReason()`) |
| Result `Exception` | `NexusRemoteInvocationException(code, type, message)` (detail fields null when the detail is absent or malformed) | `REMOTE_ERROR`, `code`, `remoteType`, `remoteMessage` |
| Result `Unauthorized` | `NexusUnauthorizedException()` | `UNAUTHORIZED` |
| The result formatter throws | `NexusException("The result could not be read: " + message, e)` | `LOCAL_FAILURE`, `cause` = that `NexusException` |
| Unknown result state `n` | `NexusException("The server returned the invalid result state n.")` | `LOCAL_FAILURE`, `cause` = that `NexusException` |
| No free invocation id | `IllegalStateException("All invocation ids are in use.")` thrown on the send lane | `LOCAL_FAILURE`, `cause` = that exception |

Fire-and-forget methods (`invokeVoid` → `tryInvokeVoid`). `invokeVoid` throws synchronously or only logs; the
Try future completes once the outcome is known:

| Situation | `invokeVoid` today | Try send state |
|---|---|---|
| No runtime attached | throws `IllegalStateException("The client is not connected.")` | `NOT_CONNECTED` |
| The argument writer throws | throws that exception | `LOCAL_FAILURE`, `cause` = it |
| Arguments larger than `sendMaxMessageSize()` | throws `NexusMessageTooLargeException(size, limit)` | `TOO_LARGE` |
| Framed body larger than `sendMaxMessageSize()` (streamed path) | logged at `DEBUG` | `TOO_LARGE` |
| The frame is written and flushed, or the streamed argument fully queued | returns at once | `SENT` (written to the session; it does not mean the method ran) |
| Session closed while waiting for credit or while sending | logged at `DEBUG` (the `invokeIgnoreReturn` future fails with the `CancellationException`/`SessionClosedException` of the result table) | `DISCONNECTED`, reason |
| Streamed argument refused by `MessageAbort` | logged at `DEBUG` (the `invokeIgnoreReturn` future fails with `NexusBusyException("The server has no room for the argument right now.")` for either reason) | `TOO_LARGE` (`size` 0, `limit` = `sendMaxMessageSize()`) for reason `TooLarge`, `LOCAL_FAILURE` with `cause` that `NexusBusyException` for `Busy`; the send lane passes the abort reason on. `throwIfFailed()` throws the `NexusBusyException` for both |

Pipe and channel methods, `invokeIgnoreReturn` and collections are unchanged.

**`getValueOrThrow()` and `throwIfFailed()`** throw exactly what the throwing surface completes with in the same
situation: same class, message and cause.

| State | Thrown |
|---|---|
| `SUCCESS` / `SENT` | nothing; `getValueOrThrow()` returns the value |
| `REMOTE_ERROR` | `new NexusRemoteInvocationException(code, remoteType, remoteMessage)` |
| `UNAUTHORIZED` | `new NexusUnauthorizedException()` |
| `CANCELED` | `new CancellationException(message)`, the message of the row it came from: "The invocation was canceled before it was sent.", "The server canceled the invocation.", or none for a cancel after the call started. The result keeps which one (package-private) |
| `DISCONNECTED` | `new CancellationException("The session closed.")` whose cause is `new SessionClosedException(disconnectReason)` |
| `NOT_CONNECTED` | `new IllegalStateException("The client is not connected.")` |
| `TOO_LARGE` | `new NexusMessageTooLargeException(size, limit)`; for a `NexusSendResult` of a streamed argument refused by `MessageAbort` `TooLarge`, `new NexusBusyException("The server has no room for the argument right now.")` |
| `LOCAL_FAILURE` | `cause()`, rethrown as is (every cause the runtime records is unchecked) |

`NexusSendResult.throwIfFailed()` uses the same table: `NOT_CONNECTED`, `TOO_LARGE` and an argument writer failure
throw what `invokeVoid` throws today, and `DISCONNECTED` and a refused streamed argument throw what the
`invokeIgnoreReturn` future fails with. A refused argument's `TOO_LARGE` result keeps that it was refused
(package-private), so `throwIfFailed()` throws a new `NexusBusyException` (through
`NexusResultHooks.refusedArgument()`, which the throwing future also uses) rather than `NexusMessageTooLargeException`;
for `Busy` the `LOCAL_FAILURE` cause is already that exception.

**One mapping in the completion code.** The runtime computes a call's outcome once, where it completes the call
today (`completeCall`, `onClosed`, the credit-gate close callback, `sendCall`, `onSendFailed`, `onAbort`, the
callback-executor hand-off `InvocationRuntime.later`, `ClientProxyInvoker.failed`, the fire-and-forget send
completion), with one package-private mapping function, `OutboundCall.finish` (`OutboundSend.finish` for
fire-and-forget), that records the state, the value and the error fields on the call. It is reached through
`succeed`, `remoteError`, `unauthorized`, `canceled(kind)`, `disconnected`, `notConnected`, `tooLarge` and
`localFailure` (`OutboundSend`: `sent`, `disconnected`, `notConnected`, `tooLarge`, `localFailure`, `refused`); a
caller's `cancel` goes through `OutboundCall.cancelCall`. A throwing call then completes with the value, or
exceptionally with the exception the table above builds (through the same function `getValueOrThrow()` uses,
`NexusResultHooks.exception`; cancellations included). A Try call completes normally with a
`NexusResult`/`NexusSendResult` built from the same fields. The throwing path is not built on the Try path: no
dependent future, no extra stage per call, no `NexusResult` allocated for a throwing call. Both complete on the
callback executor, as today. When two outcomes race (a cancel and the session closing), the first to be recorded
wins, as today. A recorded outcome counts as the completion: a throwing future's `cancel` that finds an outcome
recorded but not yet delivered delivers it itself and returns `isCancelled()`, as `CompletableFuture.cancel` after
that completion would (true when the exception is a `CancellationException`: `CANCELED`, `DISCONNECTED`).

**Cancelling a Try future.** The Try future of a result method is an `OutboundCall`-like subclass of
`CompletableFuture` whose `cancel(boolean)` does what cancel does today (removes the credit waiter, or sends
`InvocationCancellation` for a sent call and keeps its id reserved until the late result is consumed; no
`InvocationCancellation` once the result has released the id, on either surface, since the id may then be another
call's) but completes the future **normally** with a `CANCELED` result. It returns true when it completed the future,
false when the future was already done. `isCancelled()` stays false and `isCompletedExceptionally()` false. A token registration cancels
through the same method. The Try future of a fire-and-forget method cannot be canceled: its `cancel` returns false
and does nothing (a fire-and-forget invocation has no cancellation today). A caller that completes a returned future
itself (`complete`, `completeExceptionally`, `obtrude*`) is outside this contract.

**API misuse** still throws: a null formatter (`NullPointerException`, as `invoke`), and `NexusResultState.fromCode`
with an unknown code.

## 4. User-facing API

- `NexusClient<TProxy>`: `connect()`/`connect(token)`, `tryConnect()`/`tryConnect(token)` (a
  `ConnectionResult`), `disconnect()`, `state()`, `addStateListener`, `disconnected()`, `proxy()`, `isSecure()`,
  `config()`, `session()` (the current `NexusSession`, or null), `createPipe()`, `createChannel(formatter)`,
  `close()`. `connect()`/`tryConnect()` on a connected client succeed and do nothing (C# parity); during an attempt
  they fail with `IllegalStateException` (`tryConnect()`: an `EXCEPTION` result).
- **State while reconnecting.** With a `reconnectionPolicy`, a lost session sets `RECONNECTING`, and `state()` stays
  `RECONNECTING` until an attempt connects (`CONNECTED`) or the loop ends: the policy gave up, or `disconnect()` or
  `close()` stopped it (`DISCONNECTED`, raised once). A failed attempt does not report `DISCONNECTED` (C# parity,
  Q17). Before the loop starts, the lost session reports its own states: `CONNECTED` → `DISCONNECTING` →
  `DISCONNECTED` → `RECONNECTING` (C# and JS parity, K54); `DISCONNECTING` is set when the client learns the session
  closed, before `onDisconnected` runs, and `DISCONNECTED` after it. Without a policy, or when the policy declines
  the reason (for example a graceful server disconnect), the sequence ends at `DISCONNECTED` and `RECONNECTING` is
  never reported (C# parity, K55): the client sets `RECONNECTING` through
  `ReconnectController.onSessionLost(reason, beforeStart)`, whose callback runs only once a loop is decided and
  before its first step.
- **A session lost while the loop ends (K56, C# parity, S49).** An attempt's session can be lost after the attempt
  connected and before the loop has ended (its `onReconnected` listeners run first). `onSessionLost` then finds the
  loop running: it remembers the loss and returns true, and when that loop ends after connecting, with the client no
  longer `CONNECTED`, the controller starts a new loop for it (its `beforeStart` runs then, on the controller's
  executor) before the old loop's `idle()` completes. A loop that ends otherwise (the policy gave up, `cancel()`,
  `close()`) forgets the loss. The client keeps the lost session's `disconnected()` pending until no loop runs.
- **`disconnect()` stops reconnection wherever it is (K61).** It cancels the loop first, then cancels the attempt in
  flight, if any; the client starts a reconnection attempt only while its loop runs (checked under the client's lock,
  so an attempt the loop asked for as `disconnect()` ran is either canceled or refused). A `disconnect()` made while
  the client handles a lost session (for example from `onDisconnected`) marks that session, and a loop started for
  it is canceled from `beforeStart` (the controller then runs none of its steps, not even `onReconnecting`) or by
  the `disconnect()` itself. The client ends `DISCONNECTED` and opens no session.
- **Clock and session options ([#279](https://github.com/Dtronix/NexNet/pull/279)).** `NexusClient.create(config, handshake, nexus, proxyFactory, connector,
  timers, sessionOptions)` is public. `timers` is the session clock and timer scheduler (`SessionTimers.system()`
  by default; a test passes a manual clock, as the JVM interop host does for `ClientSpec.fakeTime`), and
  `sessionOptions` sets `maxMessageSize`, `invocationCredits` and the other limits of section 6.5 that
  `ClientConfig` does not carry. `connector` is `NexusConnector.defaults()` for the built-in transports. A null
  argument throws `NullPointerException`. The other two overloads pass `SessionTimers.system()` and
  `SessionOptions.defaults()`; generated factories (section 3.5) keep using them.
- **A channel over an existing pipe ([#279](https://github.com/Dtronix/NexNet/pull/279)).** `NexusDuplexChannel.over(pipe, itemFormatter)` (static) is a typed
  channel over a pipe of `createPipe()` or one received as a method argument, like the C#
  `INexusDuplexPipe.GetChannel<T>()`. Several channels over one pipe share its bytes and credit, and closing any of
  them closes the pipe. A pipe the runtime did not create throws `IllegalArgumentException`.
- **Completing a pipe's input only (K45).** `NexusDuplexPipe.completeInput()` completes the reading side alone, like
  the C# `Input.CompleteAsync()`: it sends the client-reader-complete bit (before the pipe is ready, once it is),
  drops buffered input, later reads see the end of input, and data the peer still sends is discarded and not granted
  back. The server's writer then sees the pipe complete. This side can still write; the pipe completes when its output
  is complete too. A second call does nothing. The interface method is a `default` that throws
  `UnsupportedOperationException`, so other implementations keep compiling; the runtime's pipes implement it.
- **Canceling a pipe forward or bridge (K52).** `forwardTo(destination, CancellationToken)` and
  `NexusDuplexPipe.bridge(a, b, CancellationToken)` are the cancellable forms of `forwardTo(destination)` and
  `bridge(a, b)` (which pass `CancellationToken.NONE`), like the C# `ForwardToAsync`/`BridgeAsync` token and the JS
  `{ signal }`. A canceled forward stops and completes neither pipe; its future fails with a `CancellationException`.
  Between pipes of the runtime the forward writes only what the destination's credit allows and consumes only what it
  sent, so the bytes already forwarded stay delivered and the rest stay in the source for its next read. A canceled
  bridge stops both directions and completes neither pipe. Canceling the returned future stops the forward or bridge
  too.
- **Bridge completion (K53).** `NexusDuplexPipe.bridge` returns once both directions half-closed their destination.
  It also watches `a.completed()` and `b.completed()`, like the C# `BridgeAsync` and the JS `bridgePipes`: a pipe
  that completes while the direction writing to it has not half-closed it (a reset, its session ending, its peer
  completing it) ends the bridge, which completes both pipes in both directions (`completeOutput()` and
  `completeInput()`), stops both directions and completes normally. A direction that fails does the same and the
  future fails with its error. Only the caller's cancellation completes neither pipe.
- `ClientConfig`: `webSocket(URI)` (ws/wss), `httpSocket(URI)` (http/https), `tcp(host, port)`,
  `tcpTls(host, port)`. UDS and QUIC are not available on Java (no portable UDS client API down to Android API 24). Builder options:
  - `tls(TlsOptions)`;
  - `authenticate(Supplier<byte[]>)` or `authenticateAsync(Supplier<CompletableFuture<byte[]>>)` (mutually
    exclusive; `build()` throws `IllegalStateException` when both are set);
  - WebSocket and HttpSocket only (a TCP transport throws `IllegalStateException`): `header(name, value)` adds an
    upgrade request header (setting a name again, ignoring case, replaces it; Host, Connection, Upgrade,
    `Sec-WebSocket-*`, Content-Length and Transfer-Encoding are reserved; CR, LF and other control characters are
    rejected), `authorization(value)` sets `Authorization` (the C# `AuthenticationHeader`), and
    `queryToken(name, value)` appends `name=value`, URL-encoded, to the request target. Read back with
    `upgradeHeaders()` (unmodifiable, in insertion order), `queryTokenName()` and `queryTokenValue()`;
  - `callbackExecutor`, `invocationExecutor` (section 6.1), `reconnectionPolicy`, `logger(NexusLogger)`
    (section 6.2);
  - the timeouts, as in C#: `connectionTimeoutMillis` 50 s, `handshakeTimeoutMillis` 15 s, `timeoutMillis` (receive)
    30 s, all positive; `pingIntervalMillis(@Nullable Integer)`, null by default (section 6.6);
    `progressTimeoutMillis`, 30000 by default (`DEFAULT_PROGRESS_TIMEOUT_MILLIS`, C# `ProgressTimeout`), 50 to
    600000 (the builder method throws `IllegalArgumentException` outside that range): it bounds large messages, pipes whose
    close is not confirmed, channel items given extra credit and outbound transport writes; the session's keepalive
    tick checks them and disconnects with `Stalled` (37) (section 6.9);
  - `invocationOptions(InvocationOptions)`, `InvocationOptions.defaults()` unless set (section 6.7), read back with
    `invocationOptions()`; `pipeOptions(PipeOptions)`: `maxPipes` 32 and `pipeWindow` 256 KiB by default (C#
    `MaxPipes`/`PipeWindow`).
- Channels: `NexusChannelReader<T>`: `read()` (`Optional<T>`, empty at the end; **only for item types that are
  never null**: a null item fails it with `NullPointerException`), `readItem()` (`ChannelReadResult<T>` with
  `isCompleted()` and `value()`, which tells a null item apart from the end), `readBatch(max)`,
  `readUntilComplete()`. `read`, `readItem` and `readBatch` have overloads with a trailing `CancellationToken`
  (K45; `default` methods that throw `UnsupportedOperationException` for a token that can be canceled, so other
  implementations keep compiling). A read canceled by its token, or by cancelling the future it returns, before it
  takes an item fails with `CancellationException` and consumes nothing: the next read gets the items that arrive
  later (C# `ReadAsync(cancellationToken)` parity). A token canceled already fails the read at once; a read that has
  taken its items is not canceled. Cancelling `readUntilComplete()`'s future does not stop it.
  `NexusChannelWriter<T>`: `write`, `writeAll`, `complete`, `writeAndComplete`. When an
  item is larger than the server accepts (`NexusMessageTooLargeException`) or can't be serialized, the items before
  it in the same call are sent, as in C#; it and the items after it are not, the future fails, and
  `writeAndComplete` does not complete the channel. The channel stays usable.
- `TlsOptions`: `sslContext` (takes precedence over the managers), `trustManager`, `trustCaCertificates(byte[],
  includeSystemTrust)` (PEM or DER), `trustCaCertificatesPem(String, includeSystemTrust)`, `keyManager` and
  `clientCertificatePkcs12(byte[], char[])` (client certificate), `pinCertificateSha256(byte[32])`,
  `hostnameVerification` (on by default), `serverName` (SNI and host name verification). A pin is the SHA-256 of a
  chain certificate's DER encoding **or** of its DER SubjectPublicKeyInfo (section 6.4).
- Exceptions: `NexusException` (base, unchecked), `NexusTransportException` (with `TransportError`),
  `NexusRemoteInvocationException` (`remoteErrorCode`, `remoteExceptionType`, `remoteMessage`),
  `NexusUnauthorizedException` (a remote invocation exception), `NexusBusyException`,
  `NexusMessageTooLargeException` (`size`, `limit`). Cancellation uses `java.util.concurrent.CancellationException`.

## 5. Behavior both sides rely on

- **Threads.** One reader and one writer thread per connection (`nexnet-<id>-reader`, `nexnet-<id>-writer`; section 6.1). No IO on
  the caller thread. **Never complete a user-visible future on the reader thread**: complete it through the callback
  executor.
- **Security ([#114](https://github.com/Dtronix/NexNet/pull/114)).** Plaintext transports are allowed, but visible: `isSecure()` is true only for `tcpTls`, `wss://` and `https://`. A plaintext client logs
  once per instance, on the first connect: `NexNet: unencrypted transport (<transport>); credentials and data are
  visible on the network.`
- **Authentication.** The supplier runs before the transport connects, on every connect and reconnect, bounded by the
  handshake timeout. If it throws or times out, the connect fails with `DisconnectReason.AUTHENTICATION` and no
  connection is opened.
- **Cancellation.** A token canceled before send fails the call with `CancellationException` and sends nothing.
  A cancel after send completes the future canceled at once and the late result is consumed.
- **Version check.** `NexusClient.create` refuses a `HandshakeDescriptor.runtimeVersion()` whose major.minor differs
  from `NexusRuntime.VERSION`.
- **Flow control.** Pipe and channel credit is granted only when the consumer reads.
- **Decimal negative zero (known parity loss, [#268](https://github.com/Dtronix/NexNet/pull/268)).** C# `decimal` maps to `java.math.BigDecimal`, which has no sign
  of zero. A `-0m` from a .NET peer (flags `0x80000000`, magnitude 0) reads as `BigDecimal` zero and is written
  back as `0m`. The two compare equal in .NET (`-0m == 0m`), so only the sign bit is lost; every other decimal,
  scale included, round-trips exactly. Code that needs the exact four-integer form uses `NexusDecimal` and
  `Formatters.NEXUS_DECIMAL`, which keep the sign. The golden vector `decimal.m0` passes through
  `NEXUS_DECIMAL` in the runtime's golden tests, and the generated test-scaffolding runner (which uses the generated
  `BigDecimal` mapping) skips it for this reason.

## 6. Runtime internals and extension points

Sections 3 to 5 are what generated code and applications use. This section covers the rest of the public surface:
the runtime's own layers, custom transports, and the options that tune them. Everything in
`com.dtronix.nexnet.session` and most of `com.dtronix.nexnet.invocation` is runtime-internal. It is public only
because the layers live in different packages. Generated code never uses it.

### 6.1 Threading model

| Thread or executor | Name | Runs |
|---|---|---|
| Reader, one per connection (daemon) | `nexnet-<client id>-reader` | Blocking reads of `Transport.input()`. Parses frames and dispatches them synchronously to the `MessageHandler`, in wire order. It never waits on a send: its control messages go through the `ControlSender`, and `send` does not block it when the queue is full |
| Writer, one per connection (daemon) | `nexnet-<client id>-writer` | Drains the bounded frame queue (`SessionOptions.writeQueueCapacity`, 1024 frames), then the `ControlSender`, and writes and flushes `Transport.output()`. Other senders block while the queue is full |
| Shared pool, `NexusExecutors.shared()` | `nexnet-pool-<n>` | A cached pool of daemon threads; idle threads retire after 60 s. Runs every connection attempt (token supplier, `Transport.Connector.connect`, handshake wait), so no IO happens on the thread that calls `connect()`. Also runs each session's outbound send lane (a `SerialExecutor`, which keeps calls from one thread in order). It is the default callback and invocation executor |
| Timer, `SessionTimers.system()` | `nexnet-timer` | Handshake timeout, receive (idle) timeout and the ping tick. Tasks are short and never block. Tests pass a manual `SessionTimers` |
| Callback executor, `ClientConfig.callbackExecutor` | default: shared pool | Completes every user-visible future: `connect`/`tryConnect`, call results and failures (including "not connected"), `disconnected()` and `NexusSession.closed()`. Also runs `StateListener`s, through a `SerialExecutor`, so they see changes in order even on a multi-threaded executor. On Android, pass the main-thread executor |
| Invocation executor, `ClientConfig.invocationExecutor` | default: shared pool | Runs the client nexus: `dispatch` (server-to-client invocations) and the lifecycle hooks `onConnected`, `onDisconnected` and `onReconnecting`. Also cancels running invocations when the session ends. `InvocationOptions` bounds how many invocations run at once (section 6.7), not the executor |

Rules:

- **Never complete a user-visible future on the reader, writer or timer thread.** `NexusSession.start()`,
  `send(Frame)` and `closedInternal()` are runtime-internal futures that complete on those threads. A layer must
  hop to an executor before it hands anything to user code.
- **Rejected tasks.** `NexusExecutors.execute(executor, task)` runs the task on the shared pool when the executor
  rejects it (one that was shut down, say), so no completion is lost.
- **Connect order.** `onConnected` runs on the invocation executor, and the attempt waits for its future. The proxy
  works from `onConnected` on. The server's invocations are dispatched only after `onConnected` completes.
- **`close()`** is the only `NexusClient` method that blocks: it waits up to
  `SessionOptions.threadJoinTimeoutMillis` (5 s) for the reader and writer threads (`NexusSession.awaitThreads()`).

### 6.2 Logging

`ClientConfig.Builder.logger(NexusLogger)` sets the logger. Without one the runtime logs nothing, and that includes
the plaintext warning. It mirrors the C# `INexusLogger`:

```java
@FunctionalInterface
public interface NexusLogger {
    void log(NexusLogLevel level, @Nullable String category, @Nullable Throwable exception, String message);
    default boolean isEnabled(NexusLogLevel level) { return level != NexusLogLevel.NONE; }
    default NexusLogger createLogger(@Nullable String pathSegment) { return this; }
}
```

- **Levels.** `NexusLogLevel` is `TRACE`, `DEBUG`, `INFORMATION`, `WARNING`, `ERROR`, `CRITICAL` and `NONE`,
  as in C#. `NONE` is not a message level: a logger at that level writes nothing.
- **Per-client logger.** Each client logs through `logger.createLogger("CL<id>")`, where `<id>` is a process-wide
  counter. The client, its sessions and its invocation and pipe runtimes all use that logger.
- **Categories.** The `category` argument names the layer: `Client`, `Session`, `Invocation` and so on.
- **What the runtime expects from a logger.** It checks `isEnabled` before it builds a message, and it ignores a
  `RuntimeException` thrown by `log`. Implementations must be thread-safe and must not block: the runtime logs from
  the reader, writer and timer threads.
- **Notable messages:**
  - the plaintext warning (`WARNING`, once per client, on the first connect; section 5);
  - the ping-interval warning (`WARNING`, section 6.6);
  - `Disconnected: <reason>.` (`INFORMATION`);
  - a failed client nexus method: `ERROR` with the exception, or `WARNING` for `NexusBusyException` and
    `NexusMessageTooLargeException`;
  - a failed token supplier or `onConnected`/`onDisconnected` hook (`ERROR`).

### 6.3 Custom transports

```java
NexusClient<P> client = NexusClient.create(config, Handshake.DESCRIPTOR, nexus, ServerProxy::new, connector);
```

The generated factory (section 3.5) calls the four-argument overload, which uses `NexusConnector.defaults()`. The
five-argument overload takes any `Transport.Connector`, for a test transport, a proxy tunnel, or OkHttp (the optional `okhttp` module).

- **`Transport.Connector.connect(ClientConfig config, int timeoutMillis)`** is called once per connection attempt,
  reconnects included. It runs on a runtime thread, never on the caller of `connect()`, after the token supplier has
  run. `timeoutMillis` is what is left of `connectionTimeoutMillis`. It returns a `Transport` that is ready for
  the NexNet preamble. To fail, it throws an `IOException`, mapped as in section 6.8, or a
  `NexusTransportException` carrying its `TransportError`.
- **`Transport` members:**
  - `input()`: blocking reads, end of stream when the connection closes. Only the reader thread reads it.
  - `output()`: blocking writes; `flush()` pushes buffered bytes to the network. Only the writer thread writes it.
    The streams therefore need not be thread-safe.
  - `name()`: used in logs, for example `tcp` or `wss://`.
  - Defaults: `isSecure()` false, `remoteCertificate()` null, `remoteAddress()` null, `remotePort()` -1.
  - `close(DisconnectReason)`: idempotent, never throws, callable from any thread, and must unblock a read or write
    in progress. When a disconnect byte is due, the session has already written it.
- **Byte stream, not messages.** NexNet frames may span any number of reads and writes. Bytes that arrived with an
  upgrade response (HTTP `101`) belong to the session: `input()` returns them first.
- **What a transport does not control.** The plaintext warning, `NexusClient.isSecure()` and
  `ClientSessionContext.isSecure()` come from `ClientConfig.isSecureTransport()` (the configured scheme or kind),
  not from `Transport.isSecure()`. `ClientSessionContext.remoteCertificate()`, `remoteAddress()` and
  `remotePort()` report the transport's values.

### 6.4 Default connector, TLS trust and pins

**`NexusConnector`** (`com.dtronix.nexnet.transport`) implements the built-in transports (WebSocket and HttpSocket, plain and TLS, TCP and TLS over TCP; no UDS):

| Transport | Behavior |
|---|---|
| TCP and TCP with TLS | Plain socket, or TLS on it |
| HttpSocket (`http://`, `https://`) | Sends an HTTP/1.1 upgrade with `Connection: Upgrade` and `Upgrade: nexnet-httpsockets`, expects `101`, then carries the raw stream |
| WebSocket (`ws://`, `wss://`) | RFC 6455, version 13. Binary messages, no subprotocol and no extension requested. The response must carry `Upgrade: websocket`, `Connection: Upgrade` and the right `Sec-WebSocket-Accept`, and must select no subprotocol or extension |

Every connection:

- sets `TCP_NODELAY`;
- for TLS, sends SNI for host names, negotiates no ALPN, and verifies the host name unless
  `TlsOptions.hostnameVerification(false)` turns that off;
- fits the socket connect, the TLS handshake and the upgrade into the connection timeout;
- for the upgrade transports, accepts a response head of at most 16 KiB.

`NexusConnector.defaults()` is the shared connector without extra headers. `NexusConnector.builder()` adds
upgrade-request data on top of the `ClientConfig` options:

```java
Transport.Connector connector = NexusConnector.builder()
    .header("X-Tenant", "a")              // reserved names and control characters are rejected, as in ClientConfig
    .authorization("Bearer " + jwt)       // header("Authorization", ...)
    .queryToken("access_token", token)    // appended URL-encoded; prefer a header, query strings are often logged
    .build();
```

The upgrade request carries the `ClientConfig` headers, then the connector's headers. If both set the same header
(ignoring case), the connector's value wins. If both set a query-string token, the connector's replaces the
configuration's.

**`TlsTrust`** builds what `TlsOptions` takes:

| Method | Result |
|---|---|
| `systemTrustManager()` | The platform trust manager |
| `fromCaCertificates(InputStream, includeSystemTrust)` | Trusts the CA certificates in the stream: PEM (one or more `BEGIN CERTIFICATE` blocks) or DER. It fails when the stream holds none |
| `fromKeyStore(KeyStore, includeSystemTrust)` | Trusts the certificate entries of a key store |
| `keyManagerFromPkcs12(InputStream, char[])` | A client certificate and its key from a `.pfx`/`.p12` |
| `keyManagerFromKeyStore(KeyStore, char[])` | Client certificates from the key entries of a key store |
| `certificateSha256(X509Certificate)` | SHA-256 of the certificate's DER encoding (a certificate pin) |
| `spkiSha256(X509Certificate)` | SHA-256 of its DER SubjectPublicKeyInfo (an SPKI pin; its base64 is the HPKP `pin-sha256` form, and it survives renewal with the same key) |

- **`includeSystemTrust`.** When true, a chain is accepted if either the custom CAs or the platform accepts it.
- **`TlsOptions` shortcuts.** `trustCaCertificates`, `trustCaCertificatesPem` and `clientCertificatePkcs12` call
  these methods for you.
- **Pins.** Each pin is 32 bytes (`pinCertificateSha256`). It matches a chain certificate (the leaf or any
  certificate the server sent) when it equals either form above, and both forms are accepted for every pin. With pins
  set, the connection is accepted only when some pin matches some chain certificate. Pins apply **in addition to**
  the trust manager's verification. With no pins, there is no pinning.

### 6.5 Session attachment points (`com.dtronix.nexnet.session`)

`NexusClient` creates one `NexusSession` per connection attempt and attaches the layers **before** `start()`,
so frames that arrive in the same read as the `ServerGreeting` find their handler:

```java
NexusSession s = NexusSession.builder(transport, handshake)
    .name(clientId).authenticationToken(token).reconnecting(isReconnect)
    .options(sessionOptions).handshakeTimeoutMillis(..).timeoutMillis(..).pingIntervalMillis(..)
    .progressTimeoutMillis(config.progressTimeoutMillis())                        // section 6.9
    .callbackExecutor(callbacks).timers(timers).logger(logger)
    .owner(client)                                                                 // section 6.10
    .build();
InvocationRuntime runtime = InvocationRuntime.builder(s, handshake, nexus)
    .options(config.invocationOptions())
    .callbackExecutor(callbacks).invocationExecutor(invocations).logger(logger).build();
s.setMessageHandler(runtime);
PipeManager.attach(runtime, callbacks, timers, config.pipeOptions(), logger);   // next handler; progress probe
s.start();   // handshake; then runtime.connected(), invoker.attach(runtime), onConnected, runtime.startDispatching()
```

| Member | Contract |
|---|---|
| `setMessageHandler(MessageHandler)` | Receives every message after the handshake except `Ping`, disconnects and `ServerGreeting`. Delivery is on the reader thread, in wire order. `onMessage(InboundFrame)` must not block. To end the session for a protocol violation it throws `SessionProtocolException(reason)`. `onClosed(reason)` is called once, on the thread that closed the session. The default handler, `MessageHandler.UNHANDLED`, ends the session with `PROTOCOL_ERROR`. Handlers chain: `InvocationRuntime.setNextHandler` passes on the types it does not handle (pipes, then collections), together with `onClosed` |
| `send(Frame)` | Queues a frame (`Frame.of(type, body)`, `Frame.of(type, postHeader, body, offset, length)`, `Frame.headerOnly(type)`; `Frame.MAX_BODY_LENGTH` is 0xFFFF). The runtime-internal future completes on the writer thread once the frame is written and flushed. It fails with `SessionClosedException` (carrying the `DisconnectReason`) when the session has closed, or with `IllegalStateException` before the handshake completes. While the queue is full, callers block, except the reader thread |
| `controlSender()` | The coalescing `ControlSender` (C# `SessionControlSender`). `requestPing()` keeps at most one ping pending. `returnInvocationCredit(n)` batches credit until half the advertised credits are pending. `requestInvocationCancellation(id)`, `requestAbort(id, kind, reason)` (kind 0 argument or 1 result; reason 0 Busy, 1 TooLarge, 2 Cancelled, 3 Ack) and `requestControl(ControlSource)` (pipe control) complete the set. Requests only record what is owed and wake the writer, which appends the pending frames after the queued frames of each batch |
| `disconnect(reason)` / `abort(reason)` | Close with a disconnect byte, or at once without one (an abandoned attempt). Closing with a byte waits for the writer to send it, but at most the progress timeout plus `disconnectDelayMillis`; then the transport is closed anyway (section 6.9) |
| `addProgressProbe(ProgressProbe)` | Adds a stall check, asked on every keepalive tick (section 6.9). `nanoTime()` is the session clock the probes are given; `progressTimeoutMillis()` the configured timeout |
| `addMetricsSink(SessionMetricsSink)` / `recordMetric(instrument, value, tags)` | The session's metrics hook (section 6.10) |
| `closed()` / `closedInternal()` | Complete with the `DisconnectReason`, on the callback executor or on the closing thread |
| Read-only state | `id()`, `name()`, `transport()`, `isConnected()`, `isClosing()`, `disconnectReason()`, `isSecure()`, `remoteCertificate()`, `options()`, `peerMaxMessageSize()`, `sendMaxMessageSize()` (the smaller of both sides' limits), `peerInvocationCredits()`, `advertisedIdleTimeoutMillis()` (-1 when none), `pingIntervalMillis()`. The peer values are -1 before the handshake completes. Also `isEstablished()` (true once the server's greeting was accepted; it stays true while closing), `owner()` (the `Builder.owner` value, the `NexusClient` for client sessions), `messageHandler()` and the diagnostic readings of section 6.10 |

`InboundFrame` exposes `type()`, `body()` and the post-header fields `postHeader()`, `pipeId()`,
`chunkInvocationId()` and `chunkKind()`. `SessionTimers` has `nanoTime()` and
`schedule(task, delayMillis)`, which returns a `Registration` that cancels the task.

**`SessionOptions`** holds the limits this client advertises in its greeting and the session timings. They are not
on `ClientConfig`: `NexusClient` uses `SessionOptions.defaults()`, the C# untrusted defaults (protocol
specification section 9). The public `NexusClient.create` overload with a `SessionTimers` and a
`SessionOptions` (section 4) takes others. The options are
immutable; each `withX(value)` returns a copy:

| Option | Default | Range | Meaning |
|---|---|---|---|
| `maxMessageSize` | 4 MiB | at least 65 526 (`MIN_MAX_MESSAGE_SIZE`, one frame) | Largest argument, result or channel item this client accepts. Advertised |
| `invocationCredits` | 32 | 1–65535 | How many invocations the server may have queued at this client. Advertised |
| `disconnectDelayMillis` | 200 | 0–10000 | Wait after writing a disconnect byte before closing the transport |
| `writeQueueCapacity` | 1024 | at least 1 | Frames that may wait for the writer before senders block |
| `threadJoinTimeoutMillis` | 5000 | at least 0 | How long closing waits for the reader and writer threads |

The server's advertised limits are checked at the handshake: a `maxMessageSize` below 65 526 or
`invocationCredits` below 1 ends the session with `PROTOCOL_ERROR`. Other fixed limits:

- `NexusSession.MAX_PRE_AUTH_BODY_LENGTH` (16 KiB): the largest body accepted before the connection completes;
- `MAX_AUTHENTICATION_TOKEN_LENGTH` (8192): the largest token the server accepts.

`SessionCounters` (`openSessions`, `liveThreads`, `activeTimers`, `pendingWrites`) and `InvocationCounters`
(`pendingCalls`, `inboundInvocations`, `largeMessages`) are process-wide. Every counter returns to 0 once every
client has closed, which is what the leak audit of the interop harness checks.

### 6.6 Ping interval

`ClientConfig.pingIntervalMillis()` is an `@Nullable Integer`. It is null by default; set values must be
positive. The effective interval (`NexusSession.pingIntervalMillis()`, C# `ClientConfig.GetEffectivePingInterval`)
is:

1. a configured interval, used as is. If it is not below the server's advertised idle timeout, the client logs a
   `WARNING` on connect, because the server may time the session out between pings;
2. otherwise, a third of the `idleTimeoutMs` the server advertises in `ServerGreeting`, at least
   `NexusSession.MIN_DERIVED_PING_INTERVAL_MILLIS` (1000 ms);
3. otherwise, when the server advertises no idle timeout, `ClientConfig.DEFAULT_PING_INTERVAL_MILLIS` (10 s).

Only the client pings. The receive timeout (`timeoutMillis`, 30 s) is checked on each ping tick, before the ping.

### 6.7 Invocation runtime (`com.dtronix.nexnet.invocation`)

`InvocationRuntime` is the per-session `ProxyInvoker` and `MessageHandler`. It handles both directions,
invocation credit, cancellation, and large (streamed) arguments and results (protocol specification sections 4.3 to
4.10, 6 and 8). The proxy's `ClientProxyInvoker` lasts as long as the client:

- `attach(runtime)` routes calls to a session once it is connected; `detach(runtime)` stops when that session
  closes;
- without a runtime, calls fail with `IllegalStateException("The client is not connected.")`. Futures fail on the
  callback executor; `invokeVoid` throws. Try calls (section 3.7) complete normally with `NOT_CONNECTED` on the
  callback executor.

Public types:

| Type | Use |
|---|---|
| `NexusRemoteError(@Nullable Integer code, @Nullable String message)` | An application error returned from `ClientNexusBase.onInvocationException`; C# `NexusRemoteError`. `code()` is `@Nullable Integer` like C#'s `int? Code` ([#289](https://github.com/Dtronix/NexNet/pull/289)): a null code goes on the wire as nil, so an error with only a message round-trips. Source-compatible with the former `int` signature (`new NexusRemoteError(42, "m")` autoboxes); a caller that unboxes `code()` must handle null |
| `RemoteExceptionDetail` | `NONE` (default): the server sees a failure without detail. `TYPE_AND_MESSAGE`: the class name and message, truncated to 256 and 2048 chars. Use `TYPE_AND_MESSAGE` only with a trusted peer |
| `InvocationOptions` | Immutable `withX` copies of `defaults()`, the C# untrusted defaults: `maxConcurrentInvocations` 2 (1–1000), `maxSeparatePoolInvocations` 4 (1–1000), `sessionBudget` 16 MiB (at least 64 KiB), `remoteExceptionDetail` `NONE`, `invocationQueueWarningThresholdMillis` 5000 (0–600000, 0 disables; C# `InvocationQueueWarningThreshold`: a server invocation that waits longer than this for an execution slot logs a `WARNING`, `Invocation of method <id> waited <n> ms for an execution slot (maxConcurrentInvocations <n>, threshold <n> ms).`, naming `maxSeparatePoolInvocations` for the separate pool, at most once every 30 s per session with ` (<n> more since the last warning)` when slower invocations were suppressed). Set through `ClientConfig.Builder.invocationOptions`, which `NexusClient` passes to `InvocationRuntime.Builder.options` |
| `SessionBudget` | The session's receive memory (`tryReserve`, `release`, `reserved`, `limit`; thread-safe). The invocation queue (`invocationCredits` x 64 KiB) is reserved up front. A large argument or result that does not fit the rest is refused with `Busy`. The pipe runtime reserves its windows from it. `InvocationRuntime.budget()` |
| `PayloadCodec` | Turns argument writers and result formatters into bytes and back. `PayloadCodec.MSGPACK` is the default; tests substitute their own through `InvocationRuntime.Builder.codec`. The runtime writes the message envelopes itself |
| `InvocationCounters` | Diagnostic counters (section 6.5) |
| `InvocationRuntime` | Builder `builder(session, handshake, nexus)` with `options`, `codec`, `callbackExecutor`, `invocationExecutor` and `logger`. Lifecycle `connected()` (opens the credit gate with the server's credits) and `startDispatching()`. Attachment points for the pipe and collection runtimes: `attachPipes`/`pipes()`, `setNextHandler`, `invokeIgnoreReturn(methodId, flags, arguments)` (flags must include `IgnoreReturn`), `budget()`, `session()` and `codec()`. Per-session counts `pendingCalls()` and `inboundInvocations()`. Diagnostics (section 6.10): `snapshot(nowNanos)`, `budgetSnapshot()`, `largeMessageSnapshots(nowNanos)`, `queued(separate)`, `executing(separate)`, `creditWaits()`, `largeMessagesInbound()` and `largeMessagesOutbound()`. A progress probe (section 6.9) watches the large arguments and results being received |
| `ClientProxyInvoker` | The proxy's invoker, described above. Constructors `ClientProxyInvoker(Executor callbackExecutor)` and `ClientProxyInvoker(Executor callbackExecutor, @Nullable NexusLogger logger)`. `NexusClient` passes its logger, and the `NexusList` instances the invoker creates for `list(...)` log through it; without one they do not log |

**Failed client nexus methods.** When a method that returns a result fails, the runtime calls
`ClientNexusBase.onInvocationException(Throwable exception, int methodId)`, through
`ClientNexusHooks.invocationException`, on a runtime thread:

- a non-null `NexusRemoteError` is sent as the remote error code and message, whatever `remoteExceptionDetail`
  says;
- null (the default) sends what `remoteExceptionDetail` selects;
- a hook that throws is logged and treated as null.

The hook is not called for canceled invocations (the result is `Canceled`) or for fire-and-forget methods. A
result larger than the server's `maxMessageSize` is sent as a failure with `NexusMessageTooLargeException`
passed to the hook.

**Session end ([#158](https://github.com/Dtronix/NexNet/pull/158), [#160](https://github.com/Dtronix/NexNet/pull/160)).** When the session closes, for any reason:

- every outbound call still pending completes **canceled**, on the callback executor. This covers calls waiting for
  credit, calls being sent and calls awaiting their result. `future.get()` then throws a
  `java.util.concurrent.CancellationException` ("The session closed."). Its `getCause()` is a
  `SessionClosedException` whose `reason()` is the session's `DisconnectReason`, so an application can
  tell a call the session ended (`STALLED`, `TIMEOUT`, `SOCKET_ERROR` and so on) from one it canceled itself,
  which has no such cause.
- `invokeIgnoreReturn` futures still waiting for credit fail with the same exception.
- Try calls (section 3.7) still pending complete normally with `DISCONNECTED` and the session's `DisconnectReason`;
  fire-and-forget Try calls not yet sent complete with `NexusSendState.DISCONNECTED`.
- outgoing large messages are aborted. Server invocations still queued are dropped, and their budget is released.
- the `CancellationToken` of every running client nexus method is canceled, on the invocation executor.
- the next handler (pipes) receives `onClosed(reason)`.

### 6.8 Transport error mapping

A failed connect completes `connect()` exceptionally, with a `NexusTransportException` whose `error()` is the
`TransportError`. `tryConnect()` returns a `ConnectionResult` with `DISCONNECTED` status and the exception
instead. The `DisconnectReason` is `AUTHENTICATION` for `AUTHENTICATION_ERROR` and `SOCKET_ERROR` for
everything else, as in the C# client.

| Failure | `TransportError` |
|---|---|
| Upgrade answered `401` or `403` (HttpSocket, WebSocket) | `AUTHENTICATION_ERROR` |
| Upgrade answered `500` | `INTERNAL_ERROR` |
| Upgrade answered any other status except `101` | `PROTOCOL_ERROR` |
| Server closed the connection in the middle of the upgrade response head | `CONNECTION_ABORTED` |
| Malformed or oversized (above 16 KiB) response head; wrong WebSocket `Upgrade`/`Connection`/`Sec-WebSocket-Accept`; a subprotocol or extension selected | `PROTOCOL_ERROR` |
| TLS: no X.509 server certificate, host name mismatch, no pin matches, or any `SSLException` (untrusted chain, handshake failure) | `AUTHENTICATION_ERROR` |
| TLS context cannot be built from the options | `INTERNAL_ERROR` |
| `ConnectException` | `CONNECTION_REFUSED` |
| `SocketTimeoutException` (connect, TLS or upgrade past the connection timeout) | `CONNECTION_TIMEOUT` |
| `NoRouteToHostException` | `UNREACHABLE` |
| `UnknownHostException`; a configuration without a host or URI | `INVALID_ADDRESS` |
| Any other `IOException` | `INTERNAL_ERROR` |

Two failures sit outside this table:

- A server that refuses the handshake (a disconnect byte such as `CLIENT_MISMATCH`) fails `connect()` with a
  `NexusException` naming the `DisconnectReason`. `tryConnect()` reports it in the result.
- A connection that does not complete its handshake within `connectionTimeoutMillis` fails with
  `CONNECTION_TIMEOUT` and `DisconnectReason.TIMEOUT`.
- A token supplier that throws, or an async supplier that times out (`AUTHENTICATION_ERROR`), fails the attempt with
  `DisconnectReason.AUTHENTICATION` before any connection is opened.

After the handshake, transport failures end the session with a `DisconnectReason` and are not reported as
`TransportError`. A WebSocket transport closes with code 1002 for `PROTOCOL_ERROR` and 1000 otherwise.

### 6.9 Progress timeout and stall detection

`ClientConfig.progressTimeoutMillis` (section 4) is the C# `ProgressTimeout` (protocol specification section 9).
The session checks progress on each keepalive (ping) tick while it is connected, after the receive timeout and
before the ping, so a stall is noticed within one ping interval of the timeout. The first stall found is logged
as a `WARNING` ("The session made no progress within <n> ms: <description>.") and closes the session with
`DisconnectReason.STALLED` (37). The checks, in order:

1. **Outbound transport write.** The writer thread records when each transport write (and its flush) starts.
   A write that runs longer than the progress timeout is a stall. The session then closes **without** the disconnect
   byte, because the writer that would send it is the one that is stuck. Closing the transport unblocks the write,
   and the frames it was writing fail with `SessionClosedException(STALLED)`.
2. **Progress probes**, in the order they were added. Each one that reports a stall closes the session with the
   disconnect byte.

```java
@FunctionalInterface
public interface ProgressProbe {                       // com.dtronix.nexnet.session
    @Nullable String findStalled(long nowNanos, long timeoutNanos);  // a log description, or null
}
```

- `NexusSession.addProgressProbe(probe)` adds one; there is no removal, since a probe lives as long as its session.
  `nowNanos` is `NexusSession.nanoTime()` (the `SessionTimers` clock) and `timeoutNanos` the progress timeout.
- Probes run on the timer thread. They must be quick, must not block and must be thread-safe. A probe that throws a
  `RuntimeException` is logged as an `ERROR` and skipped.
- The runtime's own probes are:
  - the invocation runtime's: a large argument or result being received with no chunk for longer than the
    timeout;
  - the pipe runtime's (`PipeManager`): a pipe whose close the server never confirms, or a channel item given extra
    credit whose data stopped arriving.

**Close fallback.** A close that sends the disconnect byte leaves the writer to send it, then waits
`SessionOptions.disconnectDelayMillis` before closing the transport. If the writer is stuck, closing waits at most
the progress timeout plus `disconnectDelayMillis`. It then logs a `WARNING` ("The disconnect byte was not written
within the progress timeout; closing.") and closes the transport, so a stalled writer cannot keep a session in
`CLOSING` forever.

The disconnect delay and the close fallback run on real time (`SessionTimers.system()`), never on the injected
`SessionTimers` clock, as C#'s `Task.Delay` does ([#282](https://github.com/Dtronix/NexNet/pull/282)): the delay gives the network wall-clock time to carry the byte,
and a test clock that is no longer advanced must not hold a session in `CLOSING`.

### 6.10 Snapshots and metrics hooks

The diagnostics (`com.dtronix.nexnet.diagnostics`) and metrics (`com.dtronix.nexnet.metrics`) layers read the
session, invocation and pipe layers through these hooks. They are public for those layers. Applications use
`Diagnostics` and `NexusMetrics`.

**Session readings (`NexusSession`):**

| Member | Value |
|---|---|
| `isEstablished()` | True once the server's greeting was accepted (the handshake completed); it stays true after that |
| `owner()` | The `Builder.owner(Object)` value: the `NexusClient` for client sessions, null otherwise |
| `connectedNanos()` | `nanoTime()` when the session started, right after its transport connected; 0 before `start()` |
| `lastReceivedNanos()` | When a complete frame was last received (the start time until one is) |
| `hasSent()`, `lastSentNanos()` | Whether a transport write has started, and when the last one did |
| `isFlushing()`, `flushStartedNanos()` | Whether a transport write (and its flush) is in progress, and when it started |
| `framesSent()`, `bytesSent()`, `framesReceived()`, `bytesReceived()` | Transport totals, below |

Counting rules, as in C#:

- **Bytes** count everything on the wire: frame headers, post-headers and bodies, the preamble and the disconnect
  byte.
- **Frames.** The preamble is not a frame, in either direction. A disconnect byte is one frame, sent or received.
  Received pings and the control frames the writer appends (credit, cancellation, ping, pipe control) are frames.
- Sent values are counted when the bytes are handed to the transport, before the flush. They are written by the
  writer thread only, and received values by the reader thread only. Readers see them through `volatile` reads.

**Session start observer.** `SessionObservers.add(SessionObserver)` registers a process-wide observer and returns
a `Registration` that removes it. `SessionObserver.started(session)` is called synchronously from
`NexusSession.start()`, on the thread that starts the session, after the transport connected and before the
reader and writer threads start. A session that ends during the handshake is therefore still seen. It must be cheap,
and a `RuntimeException` it throws is ignored.

**Session metrics sink.** `NexusSession.addMetricsSink(SessionMetricsSink)` returns a `Registration` that detaches
it. `hasMetricsSinks()` lets a layer skip the work of a measurement. The layers report event instruments with
`recordMetric(NexusInstrument, double value, Map<String, String> tags)`, which does nothing without a sink:

- `value` is a counter increment or a histogram value (seconds for durations);
- `tags` are the tags beyond the session's role and transport, and are empty when there are none;
- `SessionMetricsSink.record` is called synchronously where the event happens, which may be the reader thread. It
  must be cheap and must not block. A `RuntimeException` it throws is ignored.

Reported this way:

- `InvocationRuntime`: invocation queue waits and large-message aborts;
- `PipeManager`: pipe refusals (`local` or `remote`), pipe resets (too large or invalid item) and pipe credit
  waits. A reset also logs a `WARNING` (category `Pipes`), `Reset pipe P<id, 5 digits>: a channel item breaks the
  framing.` or `... exceeds MaxMessageSize.`, at most once per 10 s (session clock), with ` (<n> pipe resets since
  the last warning)` when more than one reset happened (C# `NexusSession.ReportPipeReset`).

**Layer snapshots.** Each takes `nowNanos` from `NexusSession.nanoTime()` where it measures ages:

| Member | Returns |
|---|---|
| `InvocationRuntime.snapshot(nowNanos)` | `NexusInvocationSnapshot` (C# `NexusInvocationSnapshot`): queued and executing invocations and the oldest queue wait, per pool (normal and separate), the pool sizes, the inbound credits, the outbound credits available, the calls waiting for credit and the calls awaiting a result (`awaitingResults`: sent result calls not yet completed; a call canceled after send is completed, so it is not counted). `creditDrops` is always 0 on a client |
| `InvocationRuntime.reservedIdCount()` | The invocation ids the session holds: result calls awaiting their result, calls canceled after send whose late result has not arrived yet, and streamed IgnoreReturn arguments still being sent |
| `InvocationRuntime.budgetSnapshot()` | `NexusBudgetSnapshot`: the session budget's limit and reserved bytes |
| `InvocationRuntime.largeMessageSnapshots(nowNanos)` | One `NexusLargeMessageSnapshot` per large argument or result in transfer, received ones first: direction, kind, invocation id, total and transferred bytes, time since the last progress, and whether it is being aborted |
| `PipeManager.snapshots(nowNanos)` | One `NexusPipeSnapshot` per pipe holding a receive window, by id |

`Diagnostics.snapshot(client)` combines these with the session readings into a `NexusSessionSnapshot` whose fields
match the C# record (checked against `tests/golden/snapshot-fields.json`). It returns null when the client has no
session. The values are read one at a time, so they are not an atomic picture.

**Awaiting results and reserved ids.** `awaitingResults` means the same as in C# and JS: a call canceled after send
completes at once and leaves the count, although its id stays reserved until the peer's late reply arrives and is
consumed. `Diagnostics.reservedInvocationIds(client)` (`InvocationRuntime.reservedIdCount()`; 0 when the client has
no session) counts the reserved ids, the canceled ones included. The interop host reports it as `client.outstanding`,
so a runtime that never releases a canceled call's id fails the release checks.

**`NexusMetrics` behavior.**

- **Tracking.** `track(client)` starts reporting a client, and tracking one twice is a no-op. The metrics layer
  registers one `SessionObserver` while it tracks any client, and matches a started session to a tracked client
  through `NexusSession.owner()`.
- **Session lifetime.** Sessions are counted from the transport connection (the session start) until they end, the
  handshake included. `nexnet.session.handshaking` counts the sessions not yet established. A session that already
  exists when its client is tracked is counted from then on, but its duration still runs from its transport
  connection.
- **Event order.** When a session ends, `nexnet.session.duration` is recorded first, tagged with the disconnect
  reason and measured from the transport connection. Then `nexnet.session.disconnects` is added, also tagged
  `nexnet.session.phase`: `handshake` when the session was never established, otherwise `established`. This is
  the C# order.
- **Event instruments.** The session's sink forwards to every `NexusMetricsListener`: counters to `add`, and
  histograms to `record`.
- **Observable instruments.** `collect(MeasurementObserver)` reads them from the live sessions, so the send and
  receive paths pay nothing for metrics. `nexnet.io.frames` and `nexnet.io.bytes` stay monotonic: the totals of
  ended sessions and of untracked clients are kept.
- **Server-only instruments.** `nexnet.connection.rejections` and `nexnet.invocation.busy` are server-only, and a
  client never records `nexnet.invocation.credit_drops`.
- **Listeners** are called synchronously where the event happens, which may be the reader thread. A listener that
  throws is ignored.

## 7. Test scaffolding and the JVM interop host

With the target option `EmitTestScaffolding=true` (`<NexNetTarget Include="java" … EmitTestScaffolding="true" />`), the
generator also writes the `<package>.scaffolding` sub-package: the code the JVM language host of the cross-language
harness uses to drive clients by name with typed-JSON values (`tests/golden/README.md`, "Typed JSON"). It is test
infrastructure, not part of the client API; `src/NexNet.TestNexus` enables it, and its output goes to
`artifacts/interop/java/generated` (package `com.dtronix.nexnet.testnexus`).

Typed-JSON values are plain Java objects: `null`, `Boolean`, `Number` (`Long`; integers beyond ±(2^53 − 1) as decimal
strings), `String` and `List` (JSON arrays). Floats are bit-pattern strings (`"f32:0x3F800000"`).

| Type | Role |
|---|---|
| `Scaffolding` | `SCHEMA_HASH`: the SHA-256 of the `nexnet-ir.json` the code was generated from (the host's hello `schemaHash`). `EXPORTS`, and `find(clientNexus, serverNexus)`: the export of a nexus pair by the full metadata names of its C# interfaces (`client.create`'s `nexus`), or null. |
| `ScaffoldingExport<TProxy>` | One exported nexus pair: `clientNexus()`, `serverNexus()`, `handshake()`, `proxyFactory()`, `createNexus(ScriptHost)` (a scriptable client nexus), `createClient(config, host[, connector])`; `slots()` (the client nexus methods, then `OnConnected`, `OnDisconnected`); `methods()` / `method(name)` (`Method`: name, wire id, `ReturnKind` `VOID`/`TASK`/`TASK_OF`, `PipeKind` `NONE`/`PIPE`/`CHANNEL`, cancellable, parameter, result and channel item codecs); `collections()` / `collection(name)` (`Collection`: name, wire id, mode, item codec); `invokeByName` / `invokeUnchecked(proxy, method, args, pipe, token)` (a future of the typed-JSON result; a fire-and-forget method's future completes once it is sent, a pipe or channel method's once the invocation is sent; `IllegalArgumentException` for an unknown method or bad arguments); `tryInvokeByName` / `tryInvokeUnchecked(proxy, method, args, token)` (Try surface, section 3.7: a future that never completes exceptionally, of a `TryOutcome` holding the `NexusResult` or `NexusSendResult` and the typed-JSON value of a `SUCCESS`; `IllegalArgumentException` for an unknown method, bad arguments or a pipe or channel method); `list` / `listUnchecked(proxy, name)` (the `NexusList`). |
| `ScriptHost` | Implemented by the host: `call(ScriptCall)` runs the script of one call of a slot and returns a future of the typed-JSON result (null is the .NET default result; a failed future fails the call). The scriptable nexus calls it on the invocation executor and must not be blocked. `onConnected`/`onDisconnected` run their slots without waiting. |
| `ScriptCall` | `slot()`, `arguments()` (typed JSON, wire order), `cancellationToken()` (`CancellationToken.NONE` for a method without one), `pipe()` (the `NexusDuplexPipe` or `NexusDuplexChannel` argument) and `channelItem()` (its item codec). |
| `TypedCodec<T>` | `toJson(value)`, `fromJson(json)` (null is the .NET default), `formatter()`, `type()` (a `TypedJson.Type`) and `expression()` (the golden type expression, as the control protocol's `channel.writer`/`channel.reader` `type`). |
| `TestCodecs` | The codecs of every type the exports use; `forType(expression)` finds one by golden type expression (declared types by full metadata name), or null. |
| `TypedJson` | The typed-JSON ↔ MessagePack conversion (the Java port of the C# `TypedJson`); `defaultValue`, `base64`, `integer`. |

The scriptable nexus's `onInvocationException` asks `ScriptHost.onInvocationException(exception, methodId)` (a
default method returning null), which a host overrides to honor `ClientSpec.onInvocationException`. The Java
`NexusRemoteError` code is nullable, so the JVM host honors a hook error without a code; a code outside Int32 is a
`BadRequest`.

**The JVM interop host** (`clients/java/interop-host`) implements the control protocol
(`docs/internals/interop-control-protocol.md`) on top of this API. `clients/java/gradlew -p clients/java
:interop-host:installInteropHost` installs it and writes `artifacts/interop/java/host.json` (the runner launches the JVM
of `-Pnexnet.testRuntime=11|21` directly with the installed class path). The host uses only public runtime API and
has no classes in the runtime's packages: fake time, `maxMessageSize` and `invocationCredits` go through the
public `NexusClient.create` overload with `SessionTimers` and `SessionOptions`, and a pipe of `pipe.create` that is
later used as a channel (`channel.writer`/`channel.reader`) goes through `NexusDuplexChannel.over` (section 4). A
`list.throttle` slow consumer goes through `NexusListClient.setProcessTestHook` (section 3.6).

## 8. Optional modules

Four optional modules sit on top of the core runtime. Each is a separate Gradle project in `clients/java` with its own
package and third-party dependencies, and the generator emits it beside the emitted core runtime when a consumer
lists it in `EmitRuntimeModules` (`docs/internals/generator-emitted-runtime.md` §3.3).

| Module (emitted name) | Package | Third-party dependencies | Uses from the core runtime |
|---|---|---|---|
| `nexnet-client-android` (`android`) | `com.dtronix.nexnet.android` | `androidx.lifecycle:lifecycle-process`, `androidx.annotation:annotation`; Android `compileSdk` 36, `minSdk` 24 | `ClientConfig` builder, `NexusClient` and `ConnectionState`, `ReconnectController`, `NexusLogger`, the value types |
| `nexnet-client-kotlin` (`kotlin`) | `com.dtronix.nexnet.kotlin` | `kotlinx-coroutines-core` (Kotlin sources, `explicitApi()`) | `NexusClient`, `CancellationToken`/`CancellationTokenSource`, `NexusChannelReader`/`Writer`, `NexusList` |
| `nexnet-client-okhttp` (`okhttp`) | `com.dtronix.nexnet.okhttp` | `com.squareup.okhttp3:okhttp` | `Transport` and `Transport.Connector` (section 6.3), `ClientConfig`, `TransportError`, `NexusTransportException` |
| `nexnet-client-micrometer` (`micrometer`) | `com.dtronix.nexnet.micrometer` | `io.micrometer:micrometer-core` | `NexusClient`, `NexusMetrics`, `NexusMetricsListener` (section 6.10) |

Rules:

- Versions are in `gradle/libs.versions.toml`; the Java guide lists them as the consumer's dependencies.
- A module uses only the public runtime API listed in its row: no classes in the runtime's packages and nothing
  runtime-internal, so the emitted core runtime compiles it unchanged.
- The modules are not part of the contract between generated code and the runtime. Generated code never references
  them, and a module can change without a contract amendment as long as the runtime API it uses stays.
- Only a module's sources are emitted (`src/main/java`, or `src/main/kotlin`). Its manifest and resources are not:
  the Android module's permissions (`INTERNET`, `ACCESS_NETWORK_STATE`) are a consumer step in the Java guide.
- `Nullness=none` strips JSpecify annotations from the modules' Java sources as from the core runtime; the Kotlin
  sources carry none.
