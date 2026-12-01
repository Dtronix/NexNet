# NexNet Usage Reference

High-performance .NET 10 async networking. Bidirectional server-client communication. Source-generated, Native AOT compatible. Built-in MessagePack serializer (no external serializer dependency).

## Packages
```xml
<PackageReference Include="NexNet" Version="*" />
<PackageReference Include="NexNet.Generator" Version="*">
  <PrivateAssets>all</PrivateAssets>
  <IncludeAssets>runtime; build; native; contentfiles; analyzers; buildtransitive</IncludeAssets>
</PackageReference>
<!-- Optional: NexNet.Quic, NexNet.Asp -->
```

## Core Pattern

```csharp
// Shared interfaces
public interface IClientNexus { ValueTask ReceiveMessage(string msg); }
public interface IServerNexus { ValueTask SendMessage(string msg); }

// Client implements IClientNexus, calls IServerNexus via Proxy
[Nexus<IClientNexus, IServerNexus>(NexusType = NexusType.Client)]
public partial class ClientNexus {
    public ValueTask ReceiveMessage(string msg) => ValueTask.CompletedTask;
}

// Server implements IServerNexus, calls IClientNexus via Proxy
[Nexus<IServerNexus, IClientNexus>(NexusType = NexusType.Server)]
public partial class ServerNexus {
    public ValueTask SendMessage(string msg) => ValueTask.CompletedTask;
}

// Usage
var server = ServerNexus.CreateServer(serverConfig, () => new ServerNexus());
await server.StartAsync();
var client = ClientNexus.CreateClient(clientConfig, new ClientNexus());
await client.ConnectAsync();
await client.Proxy.SendMessage("Hello");
```

Nexus classes must be `partial`, not abstract/nested/generic. One instance per connection. No constructor work (pooled via `ContextProvider`).

## Method Signatures

| Return | Behavior | Allowed Params |
|--------|----------|----------------|
| `void` | Fire-and-forget | args only |
| `ValueTask` | Await completion | args + CT, OR args + pipes/channels |
| `ValueTask<T>` | Await + return | args + CT only |

`[NexusMethod(SeparatePool = true)]` on a slow plain method: runs in a separate per-session pool (`MaxSeparatePoolInvocations`) instead of taking a `MaxConcurrentConnectionInvocations` slot. Not `LongRunning` (thread pool, no dedicated thread): must be truly async. Not in the method hash. No effect on pipe/channel methods (NEXNET039 warning).

Method names must be unique across the nexus interface and its inherited interfaces: no overloads, and no name that an
inherited interface also declares. A duplicate is the error NEXNET042 (`Nexus interface '{0}' declares more than one method
named '{1}'; method names must be unique across the interface and its inherited interfaces`), reported at the duplicate
method; that nexus is not generated.

CancellationToken must be last. Args and results up to `MaxMessageSize` (4 MiB default; larger than one 64 KiB frame are streamed automatically); over the limit throws `NexusMessageTooLargeException`, session stays up. Use pipes or channels for larger data.

## Try Surface (non-throwing calls)

Every generated proxy (client `Proxy`, server `Context.Clients.*`) has a `Try` accessor with one method per interface
method, same parameters. It returns the outcome as a value and never throws for network, remote, send or cancellation
outcomes. The normal methods are unchanged. Always generated; pipe/channel methods and collections have no Try member.

| Method returns | `Try` member returns | Language |
|---|---|---|
| `ValueTask<T>` | `ValueTask<NexusResult<T>>` / `CompletableFuture<NexusResult<T>>` / `Promise<NexusResult<T>>` | C# / Java / JS |
| `ValueTask` | `ValueTask<NexusResult>` / `CompletableFuture<NexusResult<Void>>` / `Promise<NexusResult<void>>` | |
| `void` | `ValueTask<NexusSendResult>` / `CompletableFuture<NexusSendResult>` / `Promise<NexusSendResult>` | |

```csharp
// using NexNet.Invocation;   interface: ValueTask<int> Add(int a, int b, CancellationToken ct); ValueTask Save(Item i); void Notify(string s);
NexusResult<int> r = await client.Proxy.Try.Add(1, 2, ct);
if (r.IsSuccess) Use(r.Value);                       // or r.TryGetValue(out var v)
else if (r.State == NexusResultState.RemoteError) Log(r.RemoteErrorCode, r.RemoteExceptionType, r.RemoteMessage);
else if (r.State == NexusResultState.Disconnected) Log(r.DisconnectReason);   // r.Error: the exception, when one exists
NexusResult s = await client.Proxy.Try.Save(item);   // s.ThrowIfFailed()
NexusSendResult n = await client.Proxy.Try.Notify("hi");   // Sent = written to the session, not "the method ran"
int x = r.GetValueOrThrow();                         // throws exactly what client.Proxy.Add would have thrown
// Mocks: NexusResult<int>.Success(3), NexusResult<int>.RemoteError(new ProxyRemoteInvocationException(...)),
// NexusResult.Disconnected(DisconnectReason.SocketError), NexusSendResult.Sent(), NexusSendResult.NotConnected(), ...
```

```java
NexusResult<Integer> r = client.proxy().tryCall().add(1, 2).join();   // also add(1, 2, token)
if (r.isSuccess()) use(r.value());
else if (r.state() == NexusResultState.REMOTE_ERROR) log(r.remoteErrorCode(), r.remoteMessage());
NexusSendResult n = client.proxy().tryCall().notify_("hi").join();     // r.getValueOrThrow(), n.throwIfFailed()
```

```js
import { NexusResultState, getValueOrThrow, throwIfFailed } from '@dtronix/nexnet';
const r = await client.proxy.results.add(1, 2, { signal });   // never rejects
if (r.ok) use(r.value);
else if (r.state === NexusResultState.RemoteError) log(r.error.code, r.error.remoteMessage);
const n = await client.proxy.results.notify('hi');            // getValueOrThrow(r), throwIfFailed(n)
```

| Code | `NexusResultState` (send: `NexusSendState`) | When | Throwing method throws (C#) |
|---|---|---|---|
| 0 | `Success` (send: `Sent`) | Completed; value carried (send: written to the session) | — |
| 1 | `RemoteError` | Remote method threw; `RemoteErrorCode`/`RemoteExceptionType`/`RemoteMessage` | `ProxyRemoteInvocationException` |
| 2 | `Unauthorized` | Server's `OnAuthorize` refused | `ProxyUnauthorizedException` |
| 3 | `Canceled` | Caller's token canceled (before or after send), or peer answered Canceled. Not a send state | `TaskCanceledException` |
| 4 | `Disconnected` | Session ended while waiting for credit, sending or awaiting the result; `DisconnectReason` set | `TaskCanceledException` (or the send's exception) |
| 5 | `NotConnected` | Not connected when called; nothing sent | `InvalidOperationException` |
| 6 | `TooLarge` | Arguments over the peer's `MaxMessageSize`, or a streamed argument refused as too large | `NexusMessageTooLargeException` |
| 7 | `LocalFailure` | Anything else on this side (send failure, unreadable result, refused `Busy` argument, client not found, `ValueTask<T>` on a multi-client proxy); `Error` = the exception | that exception |

- Codes are identical in C#, Java (`SUCCESS`..`LOCAL_FAILURE`, `code()`) and JS (numbers; `ok === (state === 0)`).
- C# results are `readonly struct`s (`default` = Success/Sent); the `ValueTask` may be consumed once, like any proxy call.
- A C# `void` proxy method reports nothing to the caller; `Try.<Method>` is the way to see its send outcome.
- Java/JS result types have no public constructors / are plain objects; Java Try futures complete normally with
  `CANCELED` on `cancel(...)`; JS keeps `signal.reason` as `error.cause`.
- NEXNET050 (Error): a nexus interface method or collection named `Try` or `TryMethods` collides with the proxy's `Try`
  accessor and `TryMethods` struct; the nexus is not generated. Java `tryCall` / JS `results` member names: NEXNET041.

## Serialization

NexNet ships its own MessagePack serializer (namespace `NexNet.Serialization`); there is no external serializer package.
The generator emits a formatter for every `[NexusObject]` type reachable from a nexus (method parameters, return values,
channel and collection item types) into one `NexNet.Formatters.g.cs` per assembly, registered by a module initializer.
No reflection; Native AOT and trimming safe.

### Attributes

| Attribute | Target | Meaning |
|---|---|---|
| `[NexusObject]` | class, struct, record, abstract class, interface | Generate a formatter for this type |
| `[NexusKey(n)]` | property, field | Array position `n` (>= 0) on the wire |
| `[NexusIgnore]` | property, field | Not serialized |
| `[NexusConstructor]` | constructor | Constructor used to deserialize (parameters matched to members by name, case-insensitive) |
| `[NexusUnion<T>(tag)]` | abstract class, interface | Union case `T` with a `ushort` tag; one attribute per case |

```csharp
using NexNet.Serialization;

[NexusObject]
public class Order
{
    [NexusKey(0)] public int Id { get; set; }
    [NexusKey(1)] public string? Customer { get; set; }
    [NexusKey(2)] public List<OrderLine> Lines { get; set; } = new();
    [NexusIgnore] public decimal CachedTotal { get; set; }
}

[NexusObject]
public readonly record struct OrderLine([property: NexusKey(0)] string Sku, [property: NexusKey(1)] int Quantity);

// Polymorphism: abstract base or interface with tagged cases
[NexusObject]
[NexusUnion<Circle>(0)]
[NexusUnion<Square>(1)]
public abstract class Shape { }
[NexusObject] public class Circle : Shape { [NexusKey(0)] public double Radius { get; set; } }
[NexusObject] public class Square : Shape { [NexusKey(0)] public double Side { get; set; } }
```

Rules:
- Every public instance field/property of a `[NexusObject]` type needs `[NexusKey]` or `[NexusIgnore]`.
- Non-public members may carry `[NexusKey]` (set through generated accessors), except on generic types.
- Construction: `[NexusConstructor]` if present; else an accessible parameterless constructor; else the single
  accessible constructor. `init` and `required` members are supported.
- Wire shape: array of length `maxKey + 1`; element `n` is the member with key `n`; unused keys are nil. Keep keys dense.

### Evolving types

- Add a member with a **new** key. Old readers skip the extra element; new readers leave it at its default when an old
  peer omits it.
- Never reuse or renumber a key, and never change a keyed member's type. Retire a member by removing it and leaving its
  key unused.
- The keys, member types, class vs struct, union tags and enum values of `[NexusObject]` types reachable from method
  parameters, `ValueTask<T>` results and `[NexusCollection]` items are part of the nexus hash (and `HashLock`). Names of
  types, members and enum members are not, so renaming keeps the hash. Peers compare these hashes when connecting, so a
  structural change still requires both sides to be rebuilt; for released versions add new types and methods in a new
  version interface (see Versioning).

### Types used only at runtime / third-party types

```csharp
// A type that never appears in a nexus signature, e.g. used only with CreateChannel<T>() / GetChannel<T>()
[assembly: NexusSerializable<List<Order>>]

// A type you cannot annotate: register a formatter (public parameterless constructor required)
[assembly: NexusFormatter<PointFormatter, ThirdParty.Point>]

public sealed class PointFormatter : NexusFormatter<ThirdParty.Point>
{
    public override void Serialize(ref MsgPackWriter writer, ThirdParty.Point? value)
    {
        if (value is null) { writer.WriteNil(); return; }
        writer.WriteArrayHeader(2);
        writer.Write(value.X);
        writer.Write(value.Y);
    }

    public override void Deserialize(ref MsgPackReader reader, ref ThirdParty.Point? value)
    {
        if (reader.TryReadNil()) { value = null; return; }
        reader.ReadArrayHeader(2);   // requires exactly 2 elements
        value = new ThirdParty.Point(reader.ReadInt32(), reader.ReadInt32());
    }
}
```

A formatter writes and reads exactly one MessagePack value. Standalone use: `NexusSerializer.Serialize<T>(value)` and
`NexusSerializer.Deserialize<T>(bytes, options)`.

### Built-in types

| .NET type | Encoding |
|---|---|
| `bool`, integers, `char`, `float`, `double`, `Half` | MessagePack bool/int/float (smallest form) |
| `string`, `Uri`, `Version` | str (nil for null) |
| `byte[]`, `Memory<byte>`, `ReadOnlyMemory<byte>`, `ReadOnlySequence<byte>`, `ArraySegment<byte>` | bin |
| Arrays, `List<T>`, `Memory<T>`, `ReadOnlyMemory<T>` of `sbyte, short, ushort, int, uint, long, ulong, float, double, char, Half` | ext 78 (bulk little-endian) |
| Other `T[]`, `List<T>`, `IList<T>`, `IReadOnlyList<T>`, `ICollection<T>`, `IReadOnlyCollection<T>`, `IEnumerable<T>`, `HashSet<T>`, `Queue<T>`, `Stack<T>` | array |
| `Dictionary<K,V>`, `IDictionary<K,V>`, `IReadOnlyDictionary<K,V>` | map |
| `Nullable<T>` | nil or `T` |
| enums | underlying integer |
| `DateTime` (keeps `Kind`), `DateTimeOffset`, `TimeSpan`, `DateOnly`, `TimeOnly` | int, or `[utcTicks, offsetMinutes]` for `DateTimeOffset` |
| `Guid`, `decimal`, `BigInteger` | bin |
| `ValueTuple<...>` and `Tuple<...>` (1 to 7 elements), `KeyValuePair<K,V>` | array |

Anything else needs `[NexusObject]` or `[assembly: NexusFormatter<TFormatter, T>]` (NEXNET028).

### Options and limits

`ConfigBase.SerializerOptions` (every client and server config) controls how data from the peer is deserialized:

| Value | Behavior |
|---|---|
| `NexusSerializerOptions.Untrusted` (default) | Max nesting depth 64, invalid UTF-8 rejected, randomized hashing for dictionaries/sets with non-string keys, a channel item may buffer at most 16 MiB |
| `NexusSerializerOptions.Trusted` | No depth limit, invalid UTF-8 replaced, default comparers |

Customize with `with`: `config.SerializerOptions = NexusSerializerOptions.Untrusted with { MaxDepth = 128 };`
(properties: `Security`, `MaxDepth`, `StrictUtf8`). Value sizes are limited by `ConfigBase.MaxMessageSize`. Length checks before allocation and exact
message shapes are always enforced.

### Diagnostics

| ID | Severity | Meaning |
|---|---|---|
| NEXNET028 | Error | A type used by a nexus has no formatter (not `[NexusObject]`, no `NexusFormatter` registration, not built in) |
| NEXNET029 | Error | Duplicate or negative `[NexusKey]` |
| NEXNET030 | Error | Public member of a `[NexusObject]` type has neither `[NexusKey]` nor `[NexusIgnore]` |
| NEXNET031 | Error | Keyed member cannot be assigned during deserialization (no setter, init accessor, matching constructor parameter or backing field; or a non-public member on a generic type) |
| NEXNET032 | Error | No usable constructor (need an accessible parameterless one, a single accessible one, or one marked `[NexusConstructor]`) |
| NEXNET033 | Error | Union has a duplicate tag or a case type that does not derive from it |
| NEXNET034 | Error | Abstract or interface `[NexusObject]` type without `[NexusUnion<T>(tag)]` cases |
| NEXNET036 | Error | `[NexusObject]` type is not accessible to generated code (make it public, or internal with InternalsVisibleTo across assemblies) |
| NEXNET037 | Warning | More than 16 unused key positions, each written as nil |
| NEXNET038 | Error | `CreateChannel<T>`/`GetChannel<T>`/`GetChannelReader<T>`/`GetChannelWriter<T>` with a `T` that has no formatter; add `[NexusObject]` or `[assembly: NexusSerializable<T>]` |

## Lifecycle

```csharp
// Both
protected override ValueTask OnConnected(bool isReconnected) => default;
protected override ValueTask OnDisconnected(DisconnectReason reason) => default;
// Client only
protected override ValueTask OnReconnecting() => default;
// Server only (null = reject auth)
protected override ValueTask<IIdentity?> OnAuthenticate(ReadOnlyMemory<byte>? authenticationToken) => ...;
// Server only (after auth, before OnConnected)
protected override ValueTask OnNexusInitialize() => default;
```

## Transports

| Scenario | Server Config | Client Config |
|----------|---------------|---------------|
| Unix IPC | `UdsServerConfig` | `UdsClientConfig` |
| TCP | `TcpServerConfig` | `TcpClientConfig` |
| TLS/TCP | `TcpTlsServerConfig` | `TcpTlsClientConfig` |
| QUIC | `QuicServerConfig` | `QuicClientConfig` |
| WebSocket | ASP.NET server | `WebSocketClientConfig` |
| HttpSocket | ASP.NET server | `HttpSocketClientConfig` |

### Namespaces

The TCP and TLS configs are in `NexNet.Transports`; the others differ:

- `QuicServerConfig`, `QuicClientConfig`: `NexNet.Quic`
- `WebSocketClientConfig`: `NexNet.Transports.WebSocket`
- `HttpSocketClientConfig`: `NexNet.Transports.HttpSocket`
- `UdsClientConfig`: `NexNet.Transports` (not `.Uds`)
- `UdsServerConfig`: `NexNet.Transports.Uds`
- `IIdentity`, `DefaultIdentity`: `NexNet`
- `WebSocketServerConfig`: `NexNet.Asp.WebSocket`
- `HttpSocketServerConfig`: `NexNet.Asp.HttpSocket`

```csharp
// TCP
new TcpServerConfig { EndPoint = new IPEndPoint(IPAddress.Any, 1234) };
new TcpClientConfig { EndPoint = new IPEndPoint(IPAddress.Loopback, 1234) };

// UDS
new UdsServerConfig { EndPoint = new UnixDomainSocketEndPoint("/tmp/app.sock") };
// SocketFileMode: Unix only (throws PlatformNotSupportedException on Windows). RemoveStaleSocketFile deletes only a refused, confirmed socket file.
new UdsServerConfig { EndPoint = new UnixDomainSocketEndPoint("/tmp/app.sock"),
    SocketFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite, RemoveStaleSocketFile = true };

// TLS - set SslServerAuthenticationOptions / SslClientAuthenticationOptions
new TcpTlsServerConfig {
    EndPoint = new IPEndPoint(IPAddress.Any, 1234),
    SslServerAuthenticationOptions = new() {
        ServerCertificate = X509CertificateLoader.LoadPkcs12FromFile("server.pfx", "pass"),
        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
    }
};

// QUIC (requires NexNet.Quic; libmsquic on Linux)
new QuicServerConfig {
    EndPoint = new IPEndPoint(IPAddress.Any, 1234),
    SslServerAuthenticationOptions = new() { ... }
};

// WebSocket/HttpSocket clients
new WebSocketClientConfig { Url = new Uri("ws://localhost:5000/nexus") };
new HttpSocketClientConfig { Url = new Uri("http://localhost:5000/nexus") };
// Both support: AuthenticationHeader = new AuthenticationHeaderValue("Bearer", "token")
// and UpgradeHeaders = { ["X-Tenant"] = "acme" } (custom upgrade-request headers; names ignore case, a name set again
// replaces it; ArgumentException on set for non-token names, CR/LF/control/non-Latin-1 values, Host, Connection,
// Upgrade, Sec-WebSocket-*, Content-Length, Transfer-Encoding and other content headers). AuthenticationHeader, when
// set, replaces an "Authorization" entry. Java: ClientConfig.Builder.header; Node: webSocket/httpSocket.headers.
// https:// / wss://: SslClientAuthenticationOptions (client certificate, server certificate validation/pinning);
// copied per connection, never modified. Null = no client certificate, system chain validation.
new HttpSocketClientConfig {
    Url = new Uri("https://host:5001/nexus"),
    SslClientAuthenticationOptions = new() {
        ClientCertificates = new X509CertificateCollection { clientCert },
        RemoteCertificateValidationCallback = (_, cert, _, _) =>
            cert is X509Certificate2 c && c.GetCertHashString(HashAlgorithmName.SHA256) == pin
    }
};
// TLS handshake failure (rejected server cert / refused client cert) and HTTP 401/403 ->
// TransportException with TransportError.AuthenticationError (all TLS transports).
// HttpSocket upgrades with "Upgrade: nexnet-httpsockets"; a reverse proxy must forward it.
```

Peer certificate: `Context.RemoteCertificate` (X509Certificate2?) — server nexus: client certificate; client nexus:
server certificate. Set for TcpTls, QUIC, WebSocket/HttpSocket over HTTPS; null otherwise. Available in
`OnAuthenticate`. ASP servers: `HttpContext.Connection.ClientCertificate` at accept (Kestrel
`ClientCertificateMode.AllowCertificate`/`RequireCertificate`; `DelayCertificate` is not seen; null when a proxy
terminates TLS). Valid while connected; copy to keep.

ASP principal: `Context.User` (ClaimsPrincipal?) — server nexus over WebSocket/HttpSocket: `HttpContext.User` captured
at accept (with `AspEnableAuthentication`, the `AspAuthenticationScheme` principal; otherwise what the pipeline set).
Null for TCP/TLS/UDS/QUIC and in client nexuses. Available in `OnAuthenticate`; never re-validated; `OnAuthenticate`
still decides (null refuses). Not mapped to `Context.Identity` automatically.

## Configuration

### Base (all transports)

| Property | Default | Description |
|----------|---------|-------------|
| `Logger` | null | `INexusLogger` instance |
| `MaxConcurrentConnectionInvocations` | 2 (32 trusted) | 1-1000, invocations from one session running at once on the receiving side |
| `MaxSeparatePoolInvocations` | 4 (16 trusted) | 1-1000, `[NexusMethod(SeparatePool = true)]` invocations from one session running at once, in their own pool and queue (credits shared) |
| `InvocationQueueWarningThreshold` | 5000ms | 0-600000ms, 0 disables; warns when an invocation waits longer for an execution slot |
| `DisconnectDelay` | 200ms | 0-10000ms |
| `Timeout` | 30000ms | 50-300000ms, idle timeout |
| `HandshakeTimeout` | 15000ms | 50-60000ms |
| `ReceiveSessionPipeOptions` | pause 256KB, resume 128KB | Pause 0 or at least 131,080 bytes (two frames) |
| `SessionBudget` | 16MB (64MB trusted) | Receive memory per session; pipe windows are reserved from it |
| `MaxPipes` | 32 | Pipes open per session; more are refused (`NexusBusyException`) |
| `PipeWindow` | 256KB (1MB trusted) | Per-pipe receive window (credit granted to the writer) |
| `MaxMessageSize` | 4MB (16MB trusted) | Largest argument, result or channel item |
| `InvocationCredits` | 32 (128 trusted) | Invocations the peer may queue on this side |
| `ProgressTimeout` | 30000ms | Disconnect (`Stalled`) when a transport flush, a pipe close, an inbound large value or an oversized channel item makes no progress; waiting for credit never counts |
| `MeterFactory` | null | `IMeterFactory` for the `NexNet` meter; null = one meter for the process. NexNet.Asp sets the app's factory |
| `RemoteExceptionDetail` | `None` | What this side sends when a method it executes (returning a result) throws: `None` or `TypeAndMessage` (exception type and message; can leak internals to the peer) |

Remote errors: a failed call throws `ProxyRemoteInvocationException` with `RemoteErrorCode`, `RemoteExceptionType`
and `RemoteMessage` (null unless the executing side sent them). Override
`protected override NexusRemoteError? OnInvocationException(Exception exception, int methodId)` in a nexus to send
`new NexusRemoteError(code, message)` instead, whatever the setting; return null to fall back to it.
Fire-and-forget (`void`) methods send nothing.

"Trusted" means `SerializerOptions = NexusSerializerOptions.Trusted`. Building a client or server throws if
`MaxPipes × PipeWindow + MaxMessageSize + InvocationCredits × 64KB` exceeds `SessionBudget`.

### Client-specific

| Property | Default | Description |
|----------|---------|-------------|
| `ConnectionTimeout` | 50000ms | Connect timeout |
| `PingInterval` | null | `int?` keepalive interval (ms). Null: a third of the server's advertised idle timeout (`ServerGreeting.idleTimeoutMs` = endpoint `Timeout`), min 1000ms; 10000ms if the server advertises none. Explicit value is used as is; one not below the server's timeout logs a Warning. Effective value: `client.GetSnapshot().PingInterval` |
| `ReconnectionPolicy` | null | `IReconnectionPolicy`; null = disabled |
| `Authenticate` | null | `Func<Memory<byte>>` auth token provider; called on every connect/reconnect |
| `AuthenticateAsync` | null | `Func<CancellationToken, ValueTask<Memory<byte>>>` async token provider; called before the transport connects, bounded by `HandshakeTimeout`. Mutually exclusive with `Authenticate` (`InvalidOperationException`) |

### Server-specific

| Property | Default | Description |
|----------|---------|-------------|
| `AcceptorBacklog` | 20 | Listen backlog |
| `Authenticate` | false | Require client auth |
| `MaxPendingHandshakes` | 256 | Server-wide cap on unauthenticated connections; new transports are closed when full |
| `RateLimiting` | null | `ConnectionRateLimitConfig`; null = disabled |
| `AuthorizationCacheDuration` | null | Default auth cache TTL; null = disabled |

### TCP options (TcpServerConfig/TcpClientConfig)

`DualMode`, `KeepAlive`, `TcpKeepAliveTime` (-1=OS), `TcpKeepAliveInterval`, `TcpKeepAliveRetryCount`, `TcpNoDelay` (default: true). Server-only: `ReuseAddress`, `ExclusiveAddressUse`.

## Client API

```csharp
var client = ClientNexus.CreateClient(config, new ClientNexus());
await client.ConnectAsync();                   // throws on failure
var result = await client.TryConnectAsync();   // ConnectionResult: .Success (bool), .State (ConnectionResult.StateValue; StateValue.Success on success), .DisconnectReason, .Exception
client.StateChanged += (s, state) => { };      // ConnectionState enum
await client.DisconnectedTask;                 // wait for disconnect
bool secure = client.IsSecure;                 // false for TCP, ws://, http:// (see Authentication)
await client.DisconnectAsync();
// Create pipes/channels
var pipe = client.CreatePipe();                // IRentedNexusDuplexPipe
var ch = client.CreateChannel<T>();            // INexusDuplexChannel<T>
```

`ConnectionState`: Unset, Connecting, Connected, Reconnecting, Disconnecting, Disconnected.

### Reconnection

```csharp
// DefaultReconnectionPolicy: retries at 0s, 2s, 10s, 30s then repeats last
config.ReconnectionPolicy = new DefaultReconnectionPolicy();
// Custom intervals
config.ReconnectionPolicy = new DefaultReconnectionPolicy(
    [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5)], continuousRetry: true);
// Reasons reconnected for (default: SocketError, Timeout, ServerRestarting); add ServerShutdown for restarting daemons
config.ReconnectionPolicy = new DefaultReconnectionPolicy {
    ReconnectReasons = new HashSet<DisconnectReason> {
        DisconnectReason.SocketError, DisconnectReason.Timeout,
        DisconnectReason.ServerRestarting, DisconnectReason.ServerShutdown }
};
```

Null `ReconnectionPolicy` (the default) disables reconnection. A custom `IReconnectionPolicy` may override `bool ShouldReconnect(DisconnectReason reason)`.

### Connection Pooling

```csharp
var poolConfig = new NexusClientPoolConfig(clientConfig) {
    MaxConnections = 10, MaxIdleTime = TimeSpan.FromMinutes(2), MinIdleConnections = 1
};
var pool = new NexusClientPool<ClientNexus, ClientNexus.ServerProxy>(poolConfig);
using var rental = await pool.RentClientAsync();
await rental.Proxy.DoSomething();
await rental.EnsureConnectedAsync();   // reconnect if needed
// Also: pool.GetCollectionConnector(p => p.Items) for relay collections
```

## Server API

```csharp
var server = ServerNexus.CreateServer(config, () => new ServerNexus());
await server.StartAsync();
// server.State: Stopped, Starting, Running, Stopping, Disposed
await server.StopAsync();
```

### Multiple endpoints

```csharp
// The constructor's config is the primary endpoint (named after its transport: "tcp", "tls", "uds", "websocket", ...).
var server = ServerNexus.CreateServer(tlsConfig, () => new ServerNexus());
server.AddListener(udsConfig, "uds");                       // listener configs only (TCP/TLS/UDS/QUIC)
IAcceptsExternalTransport ext = server.AddExternalEndpoint(cfg, "custom"); // fed by the app / NexNet.Asp
// Both only after configuration and while Stopped. Duplicate names, TCP ports, UDS paths, ASP paths are rejected.
IReadOnlyList<NexusEndpointInfo> eps = server.Endpoints;   // record (Name, Transport, IsSecure, Path); primary first
EndPoint? bound = eps[0].BoundEndPoint;  // TCP/TLS/UDS/QUIC: end point actually bound (port 0 -> picked port) while running
await server.StartAsync();  // binds all; one bind failure closes the others and leaves Stopped
```

- Per endpoint (that endpoint's config): Timeout, HandshakeTimeout, MaxMessageSize, flow control, Authenticate, AuthorizationCacheDuration, TLS/socket options, ASP path/auth/proxy headers.
- Server-wide (primary config only): Logger, Time, MeterFactory, RateLimiting (spans all endpoints), MaxPendingHandshakes, collections. Added configs must keep the primary's `Time` and leave `RateLimiting` null.
- Primary `Authenticate = true` ⇒ `StartAsync` throws unless every endpoint sets it.
- Metric tag `nexnet.endpoint` = endpoint name; added endpoints log under `SV{id}/{name}`; `GetSnapshot().Endpoints` gives state, address, session count.

### Server Context (inside nexus methods)

```csharp
// Broadcasting
await Context.Clients.Caller.Method();               // calling client
await Context.Clients.All.Method();                   // all clients
await Context.Clients.Others.Method();                // all except caller
await Context.Clients.Client(id).Method();            // by session ID
await Context.Clients.Clients([id1, id2]).Method();   // multiple IDs
await Context.Clients.Group("room").Method();         // group members
await Context.Clients.Groups(["a", "b"]).Method();
await Context.Clients.GroupExceptCaller("room").Method();
await Context.Clients.GroupsExceptCaller(["a", "b"]).Method();
var ids = Context.Clients.GetIds();                   // all session IDs

// Groups
await Context.Groups.AddAsync("room");
await Context.Groups.AddAsync(["room1", "room2"]);
await Context.Groups.RemoveAsync("room");
var names = await Context.Groups.GetNamesAsync();

// Session info
long id = Context.Id;
X509Certificate2? peerCert = Context.RemoteCertificate;  // TLS peer certificate, if any
ClaimsPrincipal? aspUser = Context.User;                // ASP.NET HttpContext.User (WebSocket/HttpSocket server only)
NexusEndpointInfo? ep = Context.Endpoint;               // endpoint that accepted the session (from OnAuthenticate on); null on clients
bool secure = ep!.IsSecure;                             // TLS/QUIC; ASP: HttpRequest.IsHttps
string? user = Context.Identity?.DisplayName;

// Per-session key-value store (lifetime = connection)
Context.Store["key"] = value;
Context.Store.TryGet("key", out var val);

// Disconnect
await Context.DisconnectAsync();
```

### ContextProvider (external invocation)

```csharp
// Invoke clients from outside nexus methods (background services, timers)
using var owner = server.ContextProvider.Rent();
await owner.Context.Clients.All.Notify();
await owner.Context.Clients.Client(sessionId).Notify();
await owner.Context.Clients.Group("room").Notify();
```

## Rate Limiting

```csharp
var serverConfig = new TcpServerConfig {
    EndPoint = endpoint,
    RateLimiting = new ConnectionRateLimitConfig {
        MaxConcurrentConnections = 1000,   // total (default: 1000)
        GlobalConnectionsPerSecond = 100,  // new conn/sec (default: 100)
        MaxConnectionsPerIp = 0,           // per-IP concurrent (0=unlimited)
        ConnectionsPerIpPerWindow = 0,     // per-IP per window (0=unlimited)
        PerIpWindowSeconds = 60,           // window size (default: 60)
        BanDurationSeconds = 300,          // ban duration (default: 300)
        BanThreshold = 5,                  // violations before ban (default: 5)
        WhitelistedIps = ["127.0.0.1"]     // skip rate limiting
    }
};
```

## Authentication

Disabled by default. Enable with `ServerConfig.Authenticate = true`.

```csharp
// Server config
var serverConfig = new TcpServerConfig { EndPoint = ep, Authenticate = true };
// Server nexus: override OnAuthenticate (return null = reject)
protected override ValueTask<IIdentity?> OnAuthenticate(ReadOnlyMemory<byte>? authenticationToken) {
    var str = Encoding.UTF8.GetString(authenticationToken!.Value.Span);
    return str == "valid" ? new(new DefaultIdentity { DisplayName = "User" }) : new((IIdentity?)null);
}
// Client config
var clientConfig = new TcpClientConfig { EndPoint = ep, Authenticate = () => Encoding.UTF8.GetBytes("valid") };
// Or async (not both): throws/timeout -> connect fails with DisconnectReason.Authentication, no transport opened
clientConfig.AuthenticateAsync = async ct => Encoding.UTF8.GetBytes(await GetTokenAsync(ct));
```

Plaintext: `INexusClient.IsSecure` is true for TLS, `wss://`, `https://`, QUIC and UDS; false for TCP, `ws://`, `http://`
(also `NexusSessionSnapshot.IsSecure` on client snapshots; null on server). When false, each client logs one Warning on
its first connect: `NexNet: unencrypted transport (<tcp|ws://|http://>); credentials and data are visible on the network.`
`protected internal virtual bool IsSecureTransport` defaults to false: a custom `ClientConfig` subclass that does not
override it is plaintext and warns, named by its `TransportName` or, if unset, its type name.

## Authorization

Declarative method/collection authorization via `[NexusAuthorize<TPermission>]`. Server-only. Permission enum must be backed by `int` (default).

```csharp
// 1. Define permission enum
public enum Permission { Read, Write, Admin }

// 2. Decorate methods on the server nexus class
[NexusAuthorize<Permission>(Permission.Admin)]
public ValueTask AdminMethod() { ... }

[NexusAuthorize<Permission>(Permission.Read, Permission.Write)]
public ValueTask MultiPermMethod() { ... }

[NexusAuthorize<Permission>()]  // marker-only: requires auth, no specific permission
public ValueTask AnyAuthMethod() { ... }

// 3. Decorate collections on the interface
public partial interface IServerNexus {
    [NexusCollection(NexusCollectionMode.ServerToClient)]
    [NexusAuthorize<Permission>(Permission.Read)]
    INexusList<string> SecureItems { get; }
}

// 4. Override OnAuthorize on the server nexus
protected override ValueTask<AuthorizeResult> OnAuthorize(
    ServerSessionContext<ClientProxy> context, int methodId,
    string methodName, ReadOnlyMemory<int> requiredPermissions)
{
    // requiredPermissions contains int-cast enum values
    // Return: Allowed, Unauthorized (error to client), Disconnect (kill session)
    var user = context.Identity;
    return new(HasPermissions(user, requiredPermissions)
        ? AuthorizeResult.Allowed : AuthorizeResult.Unauthorized);
}

// 5. Client-side: catch ProxyUnauthorizedException
try { await client.Proxy.AdminMethod(); }
catch (ProxyUnauthorizedException) { /* denied */ }
```

Auth guard runs before deserialization. If `OnAuthorize` throws, session disconnects (fail-safe). Collections use `Disconnect` for unauthorized access since they lack a return channel.

### Authorization Caching

Opt-in TTL-based caching per session. Only `Allowed` and `Unauthorized` results are cached; `Disconnect` and exceptions are never cached.

```csharp
// Server-wide default (null = disabled)
serverConfig.AuthorizationCacheDuration = TimeSpan.FromSeconds(30);

// Per-method override via attribute (-1 = use server config, 0 = never cache, >0 = seconds)
[NexusAuthorize<Permission>(Permission.Read, CacheDurationSeconds = 60)]   // 60s override
[NexusAuthorize<Permission>(Permission.Admin, CacheDurationSeconds = 0)]   // never cache
[NexusAuthorize<Permission>(Permission.Write)]                              // use server default

// Explicit invalidation (inside nexus methods)
InvalidateAuthorizationCache();           // clear all cached results
InvalidateAuthorizationCache(methodId);   // clear single method
```

### Diagnostics

| ID | Description |
|---|---|
| NEXNET024 | `[NexusAuthorize]` on client nexus (server-only) |
| NEXNET025 | `[NexusAuthorize]` without `OnAuthorize` override |
| NEXNET026 | Mixed permission enum types across attributes |
| NEXNET027 | Permission enum not backed by `int` |

## Duplex Pipes (Byte Streaming)

NOT thread-safe. For large data or continuous streams.

```csharp
// Interface method
ValueTask Upload(INexusDuplexPipe pipe);
// Client
var pipe = client.CreatePipe();
await client.Proxy.Upload(pipe);
await pipe.ReadyTask;
await stream.CopyToAsync(pipe.Output);
await pipe.CompleteAsync();
// Server
public async ValueTask Upload(INexusDuplexPipe pipe) {
    await pipe.Input.CopyToAsync(destStream);
}
```

- Relay: `await source.ForwardToAsync(destination, ct)` copies with flow control (a slow destination stalls the
  source), half-closes the destination's output when the source completes, never completes the source. Cancel:
  `OperationCanceledException`, neither pipe completed.
- `await a.BridgeAsync(b, ct)`: both directions; returns when both finished; if one pipe ends abnormally (reset,
  disconnect) both are completed.

## Channels (Typed Streaming)

Thread-safe writing. `INexusDuplexChannel<T>`: each item is one MessagePack value (any serializable `T`). For bulk
numeric data use a primitive array item type (`int[]`, `float[]`, ...), encoded as ext 78, a raw little-endian block.
A `T` used only through `CreateChannel<T>()`/`GetChannel<T>()` needs a formatter (NEXNET038).

```csharp
// Interface
ValueTask StreamData(INexusDuplexChannel<int> channel);
// Client
await using var channel = client.CreateChannel<int>();
await client.Proxy.StreamData(channel);
var reader = await channel.GetReaderAsync();
await foreach (var item in reader) { }
// Server
public async ValueTask StreamData(INexusDuplexChannel<int> channel) {
    var writer = await channel.GetWriterAsync();
    await writer.WriteAsync(42);
    await writer.CompleteAsync();
}
// Extensions
await channel.WriteAndComplete(enumerable, chunkSize: 100);
var list = await reader.ReadUntilComplete(estimatedSize: 1000);
```

- Relay: `await sourceChannel.ForwardToAsync(destinationChannel, ct)` forwards items as raw bytes (no
  deserialize/serialize), half-closes the destination on completion. An item over the destination's MaxMessageSize
  throws `NexusMessageTooLargeException` before any of it is sent; the source's next read returns that item. Do not
  write the destination's writer during a forward.

### Different types via pipe

```csharp
var pipe = client.CreatePipe();
await client.Proxy.StreamData(pipe);
await pipe.ReadyTask;
var writer = await pipe.GetChannelWriter<long>();
var reader = await pipe.GetChannelReader<string>();
// Also: GetChannel<T>
```

## Synchronized Collections

Auto-synced server-to-client. Modes: `ServerToClient` (read-only client), `BiDirectional` (client can mutate), `Relay` (hierarchical).

```csharp
// Interface
public interface IServerNexus {
    [NexusCollection(NexusCollectionMode.BiDirectional)]
    INexusList<int> Items { get; }
}
// Client usage
var list = client.Proxy.Items;
await list.ConnectAsync();   // EnableAsync() + ReadyTask
list.Changed.Subscribe(args => { /* Action: Add, Remove, Replace, Move, Reset, Ready */ });
await list.AddAsync(1);
await list.InsertAsync(0, 2);
await list.RemoveAsync(1);
await list.RemoveAtAsync(0);
await list.ReplaceAsync(0, 99);
await list.MoveAsync(0, 1);
await list.ClearAsync();
foreach (var item in list) { }  // read local copy
await list.DisableAsync();
```

- `ReadyTask` is fresh per `EnableAsync()`. It **faults** (`InvalidOperationException`) when the enable fails or the
  collection disconnects before its first sync, so `ConnectAsync()` throws then instead of returning.
- `list.State` (`NexusCollectionState`): `Connected` after the initial sync, `Disconnected` before it and after the pipe closes.
- Server-side processor failure: the processor restarts (backoff from 100 ms, doubling; at most 5 restarts per minute,
  then the collection stops and refuses connects until the server restarts) and that collection's clients are
  disconnected from it (their collection pipes close; the sessions stay up).
- Client-side processor failure: the collection is disabled (`State` = `Disconnected`, `ReadyTask` faults, a pending
  `EnableAsync` throws). Plain client lists must call `EnableAsync`/`ConnectAsync` again; relays re-enable themselves.

### Relay mode

```csharp
// Master interface: [NexusCollection(NexusCollectionMode.ServerToClient)]
// Relay interface:  [NexusCollection(NexusCollectionMode.Relay)]
var masterPool = new NexusClientPool<MasterClient, MasterClient.ServerProxy>(poolConfig);
var relayServer = RelayNexus.CreateServer(config, () => new RelayNexus(),
    cfg => cfg.Context.Collections.Items.ConfigureRelay(
        masterPool.GetCollectionConnector(p => p.Items)));
```

## Versioning

Server-only. All methods need `[NexusMethod(id)]` with unique IDs. `HashLock` prevents accidental changes. The hash covers
what goes on the wire, structurally: parameter types, the return kind (`void`/`ValueTask`/`ValueTask<T>`) and `T`, and
each collection's kind and item type. For `[NexusObject]` types: keys, member types, class vs struct, union tags. Enums:
underlying type and values. `Nullable<T>` is hashed; built-in/CLR/custom-formatter types by .NET identity (`List<int>` to
`int[]` changes it). Not hashed: names of types, members and enum members, and reference nullability (`string?`). So
renaming keeps the `HashLock`; adding, removing or renumbering a key, or changing a member type, enum value or returned
type's structure, changes it.

```csharp
[NexusVersion(Version = "v1.0", HashLock = 1408991834)]
public interface IServerV1 {
    [NexusMethod(1)] ValueTask<bool> GetStatus();
}
[NexusVersion(Version = "v2.0", HashLock = 325983114)]
public interface IServerV2 : IServerV1 {
    [NexusMethod(2)] ValueTask<string> GetInfo();
}
// V2 server supports V1+V2 clients
[Nexus<IServerV2, IClient>(NexusType = NexusType.Server)]
public partial class ServerV2 { ... }
```

Attribute options: `[NexusMethod(Ignore = true)]`, `[NexusCollection(Id = 1)]`, `[NexusCollection(Ignore = true)]`.

## Multi-language Clients (opt-in)

Java and JavaScript clients are generated from the same nexus interfaces (same method ids, hashes, handshake). The
generator also emits each client **runtime**, so consumers install nothing: the runtimes are **not published** to
npm or Maven; `@dtronix/nexnet` and `com.dtronix.nexnet` name the emitted runtime. Without any of the below,
the generator's output and the build are unchanged. Docs: docs/articles/multi-language-clients.md,
javascript-client.md, java-client.md.

| Attribute | Target | Meaning |
|---|---|---|
| `[Nexus<TServer, TClient>(NexusType = NexusType.Server, Targets = NexusTargets.Java \| NexusTargets.JavaScript)]` | server nexus class | Export a client of this nexus for those languages. Export name = class name |
| `[assembly: NexusClientExport<TServer, TClient>(Targets = ..., Name = "...")]` | assembly (multiple) | Export a client from two interfaces with no class, e.g. an older version `IServerNexusV1`. `Targets` is required; `Name` defaults to the server interface name without its leading `I`. Same ids, hashes and handshake as a C# client nexus of those interfaces |
| `[assembly: NexusTargetFormatter<T>(NexusTargets target, "fq.native.Formatter")]` (`NexNet.Serialization`) | assembly (multiple) | Native formatter for a `[NexusFormatter]` type `T` in one language (combined flags apply to each). One per (T, language). Java: FQCN of a `Formatter<T>` with a public no-arg constructor; JS: `"./module.js#Export"` relative to the output dir |
| `[NexusJsNumber]` (`NexNet.Serialization`) | property, field, parameter, `[return:]`, assembly | JS maps `long`/`ulong` there (incl. inside nullables, sequences, sets, dictionaries, tuples, generic args, channel and collection items) to a checked `number` instead of `bigint`; beyond ±(2^53 − 1) throws. Primitive arrays (`long[]`, `List<long>`) stay `BigInt64Array`; 64-bit enums stay `bigint`. No effect on wire, C#, Java or hashes. Silently ignored on non-64-bit members (no diagnostic) |

`NexusTargets` (`NexNet`, flags): `None = 0`, `Java = 1`, `JavaScript = 2`. Generated names drop a trailing
`ServerNexus`/`Nexus` from the export name: `ChatServerNexus` → `ChatServerProxy`, `ChatClientNexusBase`,
`ChatHandshake`, JS `createChatClient(config, nexus)` + `ChatClientBinding`, Java `ChatClient.create(config, nexus)`.

Output (MSBuild, in the project that holds the exported nexus):

```xml
<PropertyGroup>
  <NexNetJavaOutputDir>../chat-java/src/generated/java</NexNetJavaOutputDir>  <!-- enables Java -->
  <NexNetJavaPackage>com.example.chat</NexNetJavaPackage>                    <!-- required for Java (NEXNET045) -->
  <NexNetJavaEmitRuntime>true</NexNetJavaEmitRuntime>                        <!-- default true: write com/dtronix/nexnet/** -->
  <NexNetJavaNullness>none</NexNetJavaNullness>                              <!-- none (default with runtime) | jspecify -->
  <NexNetJavaEmitRuntimeModules>kotlin;okhttp</NexNetJavaEmitRuntimeModules> <!-- optional modules; default none -->
  <NexNetJavaScriptOutputDir>../chat-web/src/generated</NexNetJavaScriptOutputDir> <!-- enables JavaScript -->
  <NexNetJavaScriptEmitRuntime>true</NexNetJavaScriptEmitRuntime>            <!-- default true: write nexnet-runtime/ -->
  <NexNetJavaScriptRuntimeImport>package</NexNetJavaScriptRuntimeImport>     <!-- package (default) | relative -->
  <NexNetJavaScriptModuleName>chat-client</NexNetJavaScriptModuleName>       <!-- optional; set => EmitRuntime defaults false -->
  <NexNetIrOutputPath>obj/nexnet-ir.json</NexNetIrOutputPath>                <!-- default -->
</PropertyGroup>
<!-- Same as the properties; metadata other than OutputDir becomes a generator option of that target: -->
<ItemGroup><NexNetTarget Include="java" OutputDir="../chat-java/src/generated/java" Package="com.example.chat" Nullness="jspecify" /></ItemGroup>
```

Emitted runtime (each file has a version + MIT header line; regenerated with the generator, so never skewed):
- JS: `<OutputDir>/nexnet-runtime/` (`package.json` named `@dtronix/nexnet` with `browser`/`node`/`default`
  exports, `LICENSE`, `*.js`). `RuntimeImport=package`: generated code imports `@dtronix/nexnet`; consumer adds
  `"@dtronix/nexnet": "file:<OutputDir>/nexnet-runtime"` + `npm install` (or a bundler alias); in Node the factory
  gets every Node transport. `relative`: imports `./nexnet-runtime/index.js`, no install, factory knows WebSocket
  only (Node: `NodeNexusClient.create(config, nexus, XClientBinding)` from `./nexnet-runtime/node.js`). TypeScript:
  generated code and runtime both ship `.d.ts` (each beside its `.js`); no `allowJs` needed.
- Java: `<OutputDir>/com/dtronix/nexnet/**` + `LICENSE.txt`; add `<OutputDir>` as a source root (Gradle
  `sourceSets.main { java.srcDir(...) }`, Android `sourceSets["main"].java.srcDir(...)`, Maven build-helper).
  `Nullness=none` strips JSpecify `@Nullable` from runtime and generated code; `jspecify` keeps them (consumer adds
  `compileOnly("org.jspecify:jspecify:1.0.0")`). Invalid option values: NEXNET045.
- Java optional modules (`EmitRuntimeModules` / `NexNetJavaEmitRuntimeModules`, list of `android`, `kotlin`,
  `micrometer`, `okhttp`, separated by `;`, `,` or spaces; default none): each is emitted beside the core runtime as
  `<OutputDir>/com/dtronix/nexnet/<module>/**`. Needs the emitted core runtime (else NEXNET045). The consumer adds
  the third-party deps: `android` → `androidx.lifecycle:lifecycle-process:2.11.0`,
  `androidx.annotation:annotation:1.11.0` (Android build only, minSdk 24); `kotlin` →
  `org.jetbrains.kotlinx:kotlinx-coroutines-core:1.11.0` + Kotlin Gradle plugin (compiles the `.kt` in the source
  root); `okhttp` → `com.squareup.okhttp3:okhttp:5.5.1`; `micrometer` → `io.micrometer:micrometer-core:1.17.2`.

Build mechanics:
- The generator does no file IO: it adds `NexNet.Targets.g.cs`, comments only, carrying every file (base64 + sha256) and
  `nexnet-ir.json`. After `CoreCompile`, the `NexNetUnpackTargets` target (package `build/` + `buildTransitive/`)
  verifies and writes them, rewriting only changed files (atomically). Output is deterministic.
- Files no longer generated are deleted (list in `obj/nexnet-targets.manifest`; `dotnet clean` deletes them all).
  Treat output directories as generated; do not edit them.
- The build turns on `EmitCompilerGeneratedFiles`. Multi-targeting writes from the first TFM only. Design-time builds
  report diagnostics but write nothing. Without any `NexNetTarget`, none of this runs.
- Build messages: NEXNETB001 (warning) target configured but no bundle (generator not referenced as an analyzer);
  B002 (error) corrupt or mismatched bundle, or an invalid path; B003 (error) bundle has files for a target with no
  `OutputDir`; B004 (error) a file cannot be read or written (warning when a stale file cannot be deleted);
  B005 (warning) `NexNetTarget` declared twice, first wins.

| ID | Severity | Meaning |
|---|---|---|
| NEXNET040 | Error | A type used by an export cannot be represented in an opted-in language (incl. a `[NexusFormatter]` type with no `NexusTargetFormatter`) |
| NEXNET041 | Error | Name collision in an opted-in language, or two exports with the same namespace and name (give each `NexusClientExport` a distinct `Name`) |
| NEXNET042 | Error | Duplicate method names (see Method Signatures); also reported for a `NexusClientExport` interface (the export is skipped) |
| NEXNET043 | Error | `Targets` set on a client nexus; set it on the server nexus or use `NexusClientExport` |
| NEXNET044 | Warning | A nexus opts in to a language but no output directory is configured for it (`NexNet<Lang>OutputDir` or a `NexNetTarget` item with `OutputDir`); nothing is generated for it |
| NEXNET045 | Error | Invalid target configuration: unknown target in `NexNetTargets`, a missing or invalid option (`Package`, `EmitRuntime`, `RuntimeImport`, `Nullness`, `EmitRuntimeModules`), an optional Java module without the emitted runtime, or an unknown `NexusTargets` value |
| NEXNET046 | Warning | A set element or dictionary key compares by reference in an opted-in language |
| NEXNET047 | Error | Two exports or types (or a generated and a runtime file) would write the same output file (paths compared ignoring case) |
| NEXNET048 | Error | Invalid `NexusTargetFormatter`: `None` or undefined target, empty formatter name, or a second one for the same (T, language) |

### JavaScript client (Node 22+, browsers)

```js
import { createChatClient, ChatClientNexusBase, ChatClientBinding } from './generated/ChatServerNexus.js';
import { ChatMessageFormatter } from './generated/formatters.js';
import { DefaultReconnectionPolicy, NexusClientPool, NexusMetrics, ConsoleLogger, isCancellationError } from '@dtronix/nexnet';

class ChatNexus extends ChatClientNexusBase {          // client nexus: camelCase methods, may return a Promise
  message(m) {}                                        // C# void Message(ChatMessage)
  getStatus() { return 'online'; }                     // C# ValueTask<string> GetStatus()
  onConnected(isReconnected) {} onDisconnected(reason) {} onReconnecting() {}   // optional hooks
}
const client = createChatClient({
  webSocket: { url: 'wss://host/nexus' },              // exactly one: webSocket | httpSocket | tcp | tcpTls | uds
  authenticate: async ({ signal }) => new TextEncoder().encode(token),   // greeting token; every (re)connect
  reconnectionPolicy: new DefaultReconnectionPolicy(),  // Node default: none; browser default: this; null = off
  logger: new ConsoleLogger({ minLevel: 'information' }),
}, new ChatNexus());
await client.connect();                                // tryConnect() -> { success, state, disconnectReason, error }
client.proxy.send('hi');                               // void
const h = await client.proxy.history(20, { signal: AbortSignal.timeout(5000) });   // CancellationToken -> { signal }
client.addEventListener('statechange', e => e.detail.state);   // also 'disconnected' (detail.reason)
await client.disconnect();                             // client.disconnected: promise; client.isSecure; client.getSnapshot()
```

- Config: C# `ClientConfig` names in camelCase, durations in ms. Transports: `webSocket: { url, headers?, queryToken?, tls? }`
  (browser + Node), `httpSocket: { url, headers?, queryToken?, tls? }`, `tcp: { host, port }`, `tcpTls: { host, port, tls? }`,
  `uds: { path }` (Node only). `tls` (Node): `ca`, `cert`/`key`, `pfx`/`passphrase`, `servername`,
  `rejectUnauthorized`, `pins` (base64 SHA-256 of cert DER or SPKI). Browser: WebSocket only; no headers, client
  certs, CA or pins; keepalive in a `blob:` Web Worker (CSP `worker-src blob:`); reconnects on
  `visibilitychange`/`online`.
- `queryToken: { name, value }` appends `name=value` (URL-encoded) to the upgrade URL for ASP `AccessTokenQueryParameter`;
  the browser's way to send an ASP.NET token (Java: `ClientConfig.Builder.queryToken(n, v)`).
- Errors: `NexusTransportError` (`reason`), `NexusRemoteInvocationError` (`code`, `remoteType`,
  `remoteMessage`), `NexusUnauthorizedError`, `NexusBusyError`, `NexusMessageTooLargeError` (all `NexusError`).
  Canceled, or pending when the session ends: `AbortError` (`cause` = `NexusTransportError`).
- Try surface: `proxy.results.<method>(...)` → `Promise<NexusResult<T>>`/`Promise<NexusSendResult>`, never rejects
  (see Try Surface above).
- Pipes: `const p = client.createPipe(); await proxy.upload(p, name); await p.ready;` `p.readable`
  (`ReadableStream<Uint8Array>`; credit granted as read), `p.writable` (closing it half-closes), `p.completed`,
  `await p[Symbol.asyncDispose]()` frees the slot. `forwardTo`, `NexusDuplexPipe.bridge`.
- Channels: `client.createChannel(ChatMessageFormatter)`; `await getReader()` (async iterable, `read`, `readBatch`,
  `readUntilComplete`), `await getWriter()` (`write`, `writeMany`, `complete`, `writeAndComplete`).
- Collections: `proxy.rooms` (same `NexusList` each time): `enable()` → bool, `disable()`, `changed` event
  (`detail.action` add/remove/replace/move/reset/ready), `toArray()`, `count`, `get`, `at`; BiDirectional:
  `add`/`insert`/`remove`/`removeAt`/`replace`/`move`/`clear` → `Promise<boolean>` (applied when the server's change arrives).
- Pool: `new NexusClientPool({ clientConfig, maxConnections, maxIdleTime, minIdleConnections }, () => new ChatNexus(), ChatClientBinding)`;
  `const r = await pool.rent(); r.proxy…; r.release();` `collectionConnector(p => p.rooms)`.
- Metrics/diagnostics: `NexusMetrics.shared.track(client)`, `addListener({ add, record })`, `collect(observe)`
  (C# instrument names); `client.getSnapshot()`; `@dtronix/nexnet/diagnostics` leak counters.
- Types: `long`/`ulong`/`BigInteger` → `bigint`; `decimal`/`DateTime`/… → runtime `NexusDecimal`/`NexusDateTime`/…;
  `Guid` → string; `Dictionary`/`HashSet` → `Map`/`Set`; objects: `new ChatMessage({ user, text })`, `equals`, `hashKey`.

### Java client (Java 11+, Android API 24+)

```java
final class ChatNexus extends ChatClientNexusBase {        // runs on the invocation executor
    @Override protected void message(ChatMessage m) { }
    @Override protected CompletableFuture<String> getStatus() { return CompletableFuture.completedFuture("online"); }
}
ClientConfig config = ClientConfig.webSocket(URI.create("wss://host/nexus"))   // httpSocket(URI) | tcp(h, p) | tcpTls(h, p); no UDS/QUIC
    .authenticate(() -> token)                             // or authenticateAsync(Supplier<CompletableFuture<byte[]>>)
    .tls(TlsOptions.builder().trustCaCertificates(pem, false).pinCertificateSha256(sha).build())
    .authorization("Bearer " + jwt)                       // WS/HttpSocket header; also header(n, v), queryToken(n, v)
    .reconnectionPolicy(new DefaultReconnectionPolicy())  // default: none
    .callbackExecutor(mainExecutor)                       // completes user futures (default shared pool)
    .logger((level, category, ex, msg) -> { })            // default: no logging
    .build();
NexusClient<ChatServerProxy> client = ChatClient.create(config, new ChatNexus());
client.connect().join();                                   // tryConnect() -> ConnectionResult; both take a CancellationToken
client.proxy().send("hi");
List<ChatMessage> h = client.proxy().history(20, cts.token()).join();   // CancellationTokenSource; future.cancel(true) cancels remotely
client.disconnect().join(); client.close();                // close() waits for the reader/writer threads
```

- Futures complete on `callbackExecutor`, never on the `nexnet-<id>-reader`/`-writer` threads; `connect()` does no
  IO on the caller thread. Exceptions: `NexusTransportException` (`TransportError`), `NexusRemoteInvocationException`,
  `NexusUnauthorizedException`, `NexusBusyException`, `NexusMessageTooLargeException`; cancel: `CancellationException`.
- Try surface: `proxy().tryCall().<method>(...)` → `CompletableFuture<NexusResult<T>>`/`<NexusSendResult>`, never
  completes exceptionally (see Try Surface above).
- Pipes: `NexusDuplexPipe p = client.createPipe();` `read()` (`ByteBuffer`, null at end), `write(ByteBuffer)`,
  `completeOutput()`, blocking `inputStream()`/`outputStream()` (close completes output; never on Android main),
  `close()`. Channels: `client.createChannel(Formatters.ChatMessage)` (`<package>.formatters.Formatters`),
  `reader()`/`writer()` futures; reader `read()` (`Optional`), `readItem()`, `readBatch`, `readUntilComplete`;
  writer `write`, `writeAll`, `complete`, `writeAndComplete`; `NexusDuplexChannel.over(pipe, formatter)`.
- Collections: `proxy().rooms()` → `NexusList<T>` (read-only `java.util.List`): `enable()`, `disable()`,
  `ready()`, `addChangeListener`, `addAsync`/`insertAsync`/`removeAsync`/`removeAtAsync`/`replaceAsync`/`moveAsync`/`clearAsync`.
- Pool: `new NexusClientPool<>(new NexusClientPoolConfig(config).maxConnections(8), () -> ChatClient.create(config, new ChatNexus()))`;
  `try (RentedNexusClient<ChatServerProxy> r = pool.rent().join()) { ... }`.
- Metrics/diagnostics: `NexusMetrics.shared().track(client)`, `addListener`, `collect`; `Diagnostics.snapshot(client)`.
- Types: `byte`/`ushort` → `int`, `uint` → `long` (checked), `ulong` → `long` raw bits (`UnsignedLongs`), `decimal` →
  `BigDecimal`, `DateTime`/… → runtime `NexusDateTime`/… (no `java.time`), `Guid` → `UUID`, collections →
  `List`/`Set`/`Map`, `Stack`/`Queue` → `ArrayDeque`, tuples → `Tuple1..7`; objects: POJO with value `equals`.
- Android: `callbackExecutor(ContextCompat.getMainExecutor(ctx))`; never `join()` on the main thread; API 24 safe.
- Optional modules (opt-in with `EmitRuntimeModules`, deps above): `android` (`NexusAndroid.mainThreadExecutor()`,
  `NexusConnectionKeeper`, `AndroidNexusLogger`, `NexusJavaTime`), `kotlin` (`connectAwait()`,
  `nexusCall { token -> }`, `asFlow()`, `changes()`), `okhttp` (`OkHttpWebSocketConnector`), `micrometer`
  (`NexusMicrometerBinder`).

Parity exceptions (everything else matches C#): browser = WebSocket only, no headers/client cert/custom CA/pinning/
`RemoteCertificate` (use the greeting token; ASP `AccessTokenQueryParameter`, `AllowedOrigins`); Java has no UDS;
QUIC is .NET-only; `AsyncLocal` flow is C#-only; JS awaits `void` client methods (holds the slot); Java `decimal`
loses `-0`; JS `Half` NaN payload lost; Java/JS apply only constant member initializers for members an older peer
did not send. One server can serve every language: see Multiple endpoints.

## ASP.NET Integration

Requires `NexNet.Asp`.

```csharp
builder.Services.AddNexusServer<ServerNexus, ServerNexus.ClientProxy>();
app.UseAuthentication();
app.UseAuthorization();
// HttpSocket
// Use*NexusServerAsync is synchronous: it returns the NexusServer, which you then start.
var server = app.UseHttpSocketNexusServerAsync<ServerNexus, ServerNexus.ClientProxy>(c => {
    c.NexusConfig.Path = "/nexus";
    c.NexusConfig.AspEnableAuthentication = true;
    c.NexusConfig.AspAuthenticationScheme = "BearerToken";
    c.NexusConfig.TrustProxyHeaders = false; // X-Forwarded-For (default: false)
});
await server.StartAsync(app.Lifetime.ApplicationStopped);
// WebSocket: UseWebSocketNexusServerAsync instead
// Use*NexusServerAsync on an already configured server attaches another endpoint instead of throwing.

// Multi-endpoint + hosted lifecycle (starts on ApplicationStarted, stops on ApplicationStopping):
builder.Services.AddNexusServer<ServerNexus, ServerNexus.ClientProxy>(o => {
    o.Configure(tcpConfig);              // primary; Logger/MeterFactory default to the app's
    o.AddListener(udsConfig, "uds");
});
var srv = app.Services.GetRequiredService<NexusServer<ServerNexus, ServerNexus.ClientProxy>>();
app.UseWebSockets();
app.MapNexusWebSocket(srv, new WebSocketServerConfig { Path = "/ws" });          // AddExternalEndpoint, name "websocket"
app.UseHttpSockets();
app.MapNexusHttpSocket(srv, new HttpSocketServerConfig { Path = "/hs" }, "http"); // own session settings
// MapWebSocketNexus/MapHttpSocketNexus(cfg, server): primary cfg = old behavior; another cfg = its own endpoint.

// Browser clients (cookies, no Authorization header on a WebSocket):
c.NexusConfig.AllowedOrigins.Add("https://app.example.com"); // WebSocketServerConfig; empty (default) or "*" = any origin
// HttpSocket: c.SocketOptions.AllowedOrigins (HttpSocketOptions). Other Origin -> 403; a request with no Origin is allowed.
// Failed AspEnableAuthentication: HttpSocket -> 401; WebSocket -> 101, then DisconnectReason.Authentication in-protocol,
// so every client (browsers included) reports TransportError.AuthenticationError.
c.NexusConfig.AccessTokenQueryParameter = "access_token";    // WebSocket + HttpSocket configs; null (default) = off
// With AspEnableAuthentication: ?access_token=<t> becomes "Authorization: Bearer <t>" when no Authorization header is
// sent, before AspAuthenticationScheme runs; removed from the query string, never logged. The greeting token
// (ClientConfig.Authenticate) stays the canonical mechanism.
```

Browser clients: docs/articles/asp-net-integration.md#browser-clients.

## Logging

```csharp
config.Logger = new ConsoleLogger();                // stdout
config.Logger = new RollingLogger(maxLines: 200);   // circular buffer, Flush(TextWriter)
// NexusLogLevel: Trace, Debug, Information, Warning, Error, Critical, None
// NexusLogBehaviors flags: Default, ProxyInvocationsLogAsInfo, LocalInvocationsLogAsInfo, LogTransportData
```

## Metrics and Snapshots

```csharp
// System.Diagnostics.Metrics meter "NexNet" (NexusMeter.Name); tags nexnet.role, nexnet.transport, nexnet.endpoint (server).
builder.Services.AddOpenTelemetry().WithMetrics(m => m.AddMeter("NexNet"));

// Live state of one session or a server; not atomic, exposes internal state: never serve unauthenticated.
NexusSessionSnapshot s = Context.GetSnapshot();      // inside a nexus method
NexusSessionSnapshot? c = client.GetSnapshot();      // null when not connected; c.PingInterval = interval in use
NexusServerSnapshot all = server.GetSnapshot();      // authenticated sessions, pending handshakes, rate limiter
```

Instruments and snapshot fields: docs/articles/metrics.md.

## CancellationToken

```csharp
// Must be last parameter in interface
ValueTask Operation(int data, CancellationToken ct);
using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
await client.Proxy.Operation(42, cts.Token);
```

Canceled before or after send: the call throws `TaskCanceledException` (`ValueTask` and `ValueTask<T>`); before send, nothing is sent. Through `Proxy.Try` the call returns state `Canceled` instead; pending when the session ends: `Disconnected`.
