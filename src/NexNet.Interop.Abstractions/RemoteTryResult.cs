using System;
using System.Text.Json.Nodes;

namespace NexNet.Interop;

/// <summary>
/// Outcome of a call through a generated remote proxy's <c>Try</c> surface: the try result object of the interop
/// control protocol (op <c>tryInvoke</c>, section 6.5.1), as the client under test reported it.
/// </summary>
public class RemoteTryResult
{
    /// <summary>Creates a result.</summary>
    /// <param name="state">State code: <c>NexusResultState</c> for a method with a result, <c>NexusSendState</c> for
    /// a fire-and-forget method.</param>
    /// <param name="name">The C# name of <paramref name="state"/>.</param>
    /// <param name="result">The typed-JSON value of a successful <c>ValueTask&lt;T&gt;</c> method, otherwise null.</param>
    /// <param name="error">The <c>error</c> member: null when <paramref name="state"/> is 0.</param>
    /// <param name="disconnectReason">The <c>DisconnectReason</c> name of a <c>Disconnected</c> state, otherwise null.</param>
    /// <param name="thrown">The error object (kind, message, detail) of what the runtime's <c>GetValueOrThrow</c> /
    /// <c>ThrowIfFailed</c> throws for this result; null when <paramref name="state"/> is 0.</param>
    public RemoteTryResult(int state, string name, JsonNode? result, JsonObject? error, string? disconnectReason, JsonObject? thrown)
    {
        State = state;
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Result = result;
        Error = error;
        DisconnectReason = disconnectReason;
        Thrown = thrown;
    }

    /// <summary>Copies <paramref name="other"/>.</summary>
    /// <param name="other">The result to copy.</param>
    protected RemoteTryResult(RemoteTryResult other)
        : this((other ?? throw new ArgumentNullException(nameof(other))).State, other.Name, other.Result, other.Error, other.DisconnectReason, other.Thrown)
    {
    }

    /// <summary>
    /// State code: <c>NexusResultState</c> (Success 0, RemoteError 1, Unauthorized 2, Canceled 3, Disconnected 4,
    /// NotConnected 5, TooLarge 6, LocalFailure 7) for a method with a result, <c>NexusSendState</c> (Sent 0,
    /// Disconnected 4, NotConnected 5, TooLarge 6, LocalFailure 7) for a fire-and-forget method.
    /// </summary>
    public int State { get; }

    /// <summary>The C# name of <see cref="State"/> (<c>Sent</c> for a send result's 0).</summary>
    public string Name { get; }

    /// <summary>True when <see cref="State"/> is 0 (<c>Success</c> or <c>Sent</c>).</summary>
    public bool IsSuccess => State == 0;

    /// <summary>The typed-JSON value of a successful <c>ValueTask&lt;T&gt;</c> method; otherwise null.</summary>
    public JsonNode? Result { get; }

    /// <summary>
    /// The <c>error</c> member (<c>code</c>, <c>remoteType</c>, <c>remoteMessage</c>, <c>size</c>, <c>limit</c>,
    /// <c>cause</c>); null when <see cref="State"/> is 0.
    /// </summary>
    public JsonObject? Error { get; }

    /// <summary>The <c>DisconnectReason</c> name when <see cref="State"/> is 4 (<c>Disconnected</c>); otherwise null.</summary>
    public string? DisconnectReason { get; }

    /// <summary>
    /// The error object (<c>kind</c>, <c>message</c>, <c>detail</c>) of what the runtime throws for this result;
    /// null when <see cref="State"/> is 0.
    /// </summary>
    public JsonObject? Thrown { get; }

    /// <summary>The <c>kind</c> of <see cref="Thrown"/>, or null.</summary>
    public string? ThrownKind => Thrown?["kind"]?.GetValue<string>();

    /// <summary>Remote error code of a <c>RemoteError</c> state, or null.</summary>
    public int? RemoteErrorCode => Error?["code"]?.GetValue<int>();

    /// <summary>Remote exception type of a <c>RemoteError</c> state, or null.</summary>
    public string? RemoteExceptionType => Error?["remoteType"]?.GetValue<string>();

    /// <summary>Remote message of a <c>RemoteError</c> state, or null.</summary>
    public string? RemoteMessage => Error?["remoteMessage"]?.GetValue<string>();

    /// <summary>Reads a try result object.</summary>
    /// <param name="value">The try result object of a <c>tryInvoke</c> response.</param>
    /// <returns>The result.</returns>
    /// <exception cref="ArgumentException"><paramref name="value"/> has no <c>state</c> or <c>name</c>.</exception>
    public static RemoteTryResult FromJson(JsonObject value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var state = value["state"] ?? throw new ArgumentException("The try result object has no 'state'.", nameof(value));
        var name = value["name"] ?? throw new ArgumentException("The try result object has no 'name'.", nameof(value));
        return new RemoteTryResult(
            state.GetValue<int>(),
            name.GetValue<string>(),
            value["result"]?.DeepClone(),
            value["error"]?.DeepClone() as JsonObject,
            value["disconnectReason"]?.GetValue<string>(),
            value["thrown"]?.DeepClone() as JsonObject);
    }

    /// <summary>Writes the try result object of a <c>tryInvoke</c> response.</summary>
    /// <returns>A new object with every member of the try result object.</returns>
    public JsonObject ToJson() => new()
    {
        ["state"] = State,
        ["name"] = Name,
        ["result"] = Result?.DeepClone(),
        ["error"] = Error?.DeepClone(),
        ["disconnectReason"] = DisconnectReason,
        ["thrown"] = Thrown?.DeepClone(),
    };

    /// <inheritdoc />
    public override string ToString() => DisconnectReason == null ? Name : Name + " (" + DisconnectReason + ")";
}

/// <summary>
/// Outcome of a call to a <c>ValueTask&lt;T&gt;</c> method through a generated remote proxy's <c>Try</c> surface,
/// with the decoded value of a success.
/// </summary>
/// <typeparam name="T">Return type of the remote method.</typeparam>
public sealed class RemoteTryResult<T> : RemoteTryResult
{
    /// <summary>Creates a typed result.</summary>
    /// <param name="result">The try result object as read.</param>
    /// <param name="value">The decoded <see cref="RemoteTryResult.Result"/> when the call succeeded, otherwise the
    /// default value.</param>
    public RemoteTryResult(RemoteTryResult result, T? value)
        : base(result)
    {
        Value = value;
    }

    /// <summary>The value the remote method returned when <see cref="RemoteTryResult.State"/> is 0; otherwise the default value.</summary>
    public T? Value { get; }
}
