using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json.Nodes;
using NexNet.Collections.Lists;
using NexNet.Interop.Reflection;
using NexNet.Interop.Remote;
using NexNet.Invocation;
using NexNet.Messages;
using NexNet.Pipes;

namespace NexNet.Interop.InProc;

/// <summary>
/// Runs remote-proxy calls on a C# client's real server proxy: the typed-JSON arguments are decoded to the parameter
/// types of the server nexus interface, the method is invoked and its result encoded back, so the in-process row goes
/// through the same typed-JSON path as the language hosts.
/// </summary>
internal sealed class InProcInvoker : IRemoteInvoker
{
    private static readonly MethodInfo AwaitResultMethod =
        typeof(InProcInvoker).GetMethod(nameof(AwaitResultAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static readonly MethodInfo GetChannelMethod =
        typeof(NexusDuplexPipeExtensions).GetMethod(nameof(NexusDuplexPipeExtensions.GetChannel))!;

    private static readonly ConcurrentDictionary<Type, Func<object, Task<object?>>> ResultAwaiters = new();

    private static readonly MethodInfo AwaitTryResultMethod =
        typeof(InProcInvoker).GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
            .Single(m => m.Name == nameof(AwaitTryResultAsync) && m.IsGenericMethodDefinition);

    private static readonly ConcurrentDictionary<Type, Func<object, Task<RemoteTryResult>>> TryAwaiters = new();

    private static readonly ConcurrentDictionary<(Type, MethodInfo), (PropertyInfo Accessor, MethodInfo Method)> TryMethods = new();

    private readonly Func<object> _proxy;
    private object? _lastProxy;
    private readonly ConcurrentDictionary<Task, byte> _detached = new();
    private int _pending;

    /// <summary>Counts the collection watches of one client that are still attached.</summary>
    internal sealed class WatchCounter
    {
        private int _count;

        /// <summary>Watches not disposed.</summary>
        public int Count => Volatile.Read(ref _count);

        public void Increment() => Interlocked.Increment(ref _count);

        public void Decrement() => Interlocked.Decrement(ref _count);
    }

    /// <param name="proxy">Returns the client's current server proxy.</param>
    public InProcInvoker(Func<object> proxy)
    {
        _proxy = proxy;
    }

    /// <summary>Invocations started and not completed.</summary>
    public int Pending => Volatile.Read(ref _pending);

    /// <summary>Collection watches (<see cref="IRemoteList{T}.WatchAsync"/>) not disposed.</summary>
    public WatchCounter Watches { get; } = new();

    /// <summary>Fire-and-forget invocations not completed.</summary>
    public Task WhenDetachedCompleteAsync() => Task.WhenAll(_detached.Keys);

    public void Invoke(RemoteInvocation invocation)
    {
        var task = CallAsync(invocation);
        if (task.IsCompleted)
        {
            // Errors of fire-and-forget calls are not observed.
            _ = task.Exception;
            return;
        }

        _detached.TryAdd(task, 0);
        task.ContinueWith(
            static (t, state) =>
            {
                _ = t.Exception;
                ((ConcurrentDictionary<Task, byte>)state!).TryRemove(t, out _);
            },
            _detached,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    public async ValueTask InvokeAsync(RemoteInvocation invocation) => await CallAsync(invocation).ConfigureAwait(false);

    public async ValueTask<JsonNode?> InvokeWithResultAsync(RemoteInvocation invocation)
    {
        var method = NexusTypes.FindMethod(CallProxy().GetType(), invocation.Method);
        var result = await CallAsync(invocation).ConfigureAwait(false);
        return ClrCodec.Encode(method.ReturnType.GetGenericArguments()[0], result);
    }

    /// <summary>
    /// Calls the method through the real proxy's <c>Try</c> surface and reports its outcome as the try result object
    /// of control protocol section 6.5.1: <c>thrown</c> is what the result's <c>GetValueOrThrow</c> /
    /// <c>ThrowIfFailed</c> throws, mapped as an <c>invoke</c> failure is.
    /// </summary>
    public async ValueTask<RemoteTryResult> TryInvokeAsync(RemoteInvocation invocation)
    {
        Interlocked.Increment(ref _pending);
        var timer = CreateCancellation(invocation.Cancel, out var token);
        try
        {
            var proxy = CallProxy();
            var method = NexusTypes.FindMethod(proxy.GetType(), invocation.Method);
            if (invocation.Pipe != null)
                throw new ArgumentException($"{invocation.Method} has no Try surface: a tryInvoke takes no pipe.");

            var (accessor, tryMethod) = TryMethods.GetOrAdd((proxy.GetType(), method), static key => FindTryMethod(key.Item1, key.Item2));
            var arguments = BuildArguments(method, invocation, token);

            object returned;
            try
            {
                returned = tryMethod.Invoke(accessor.GetValue(proxy), arguments)!;
            }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }

            var awaiter = TryAwaiters.GetOrAdd(returned.GetType(), static t => AwaitTryMethod(t));
            return await awaiter(returned).ConfigureAwait(false);
        }
        finally
        {
            timer?.Dispose();
            Interlocked.Decrement(ref _pending);
        }
    }

    public IRemoteList<T> GetList<T>(RemoteCollection collection, TypedCodec<T> codec)
    {
        var proxy = _proxy();
        var list = (INexusList<T>)NexusTypes.FindProperty(proxy.GetType(), collection).GetValue(proxy)!;
        return new InProcRemoteList<T>(collection, list, Watches);
    }

    /// <summary>
    /// The proxy a call goes through: the client's current proxy, or, once the client refuses it because it is not
    /// connected, the last one it gave. A C# caller holding the proxy gets the runtime's own not-connected outcome
    /// (<c>NotConnected</c>, "Session is not connected"), as the other languages' clients report it. A disposed
    /// rental's refusal (<see cref="ObjectDisposedException"/>) is not replaced.
    /// </summary>
    /// <summary>Records the proxy <paramref name="proxy"/> returns (a connected client's) for <see cref="CallProxy"/>.</summary>
    internal void Remember(Func<object> proxy)
    {
        try
        {
            Volatile.Write(ref _lastProxy, proxy());
        }
        catch (InvalidOperationException)
        {
            // Disconnected again before the handler ran: the next connect records it.
        }
    }

    private object CallProxy()
    {
        try
        {
            var proxy = _proxy();
            Volatile.Write(ref _lastProxy, proxy);
            return proxy;
        }
        catch (InvalidOperationException e) when (e is not ObjectDisposedException && Volatile.Read(ref _lastProxy) is not null)
        {
            return Volatile.Read(ref _lastProxy)!;
        }
    }

    /// <summary>The token of <paramref name="cancel"/>; disposing the result stops an <see cref="RemoteCancelKind.After"/> timer.</summary>
    internal static IDisposable? CreateCancellation(RemoteCancel cancel, out CancellationToken token)
    {
        switch (cancel.Kind)
        {
            case RemoteCancelKind.After:
                var source = new CancellationTokenSource(cancel.AfterMilliseconds);
                token = source.Token;
                return source;
            case RemoteCancelKind.Token:
                token = cancel.Token;
                return null;
            default:
                token = CancellationToken.None;
                return null;
        }
    }

    private async Task<object?> CallAsync(RemoteInvocation invocation)
    {
        Interlocked.Increment(ref _pending);
        var timer = CreateCancellation(invocation.Cancel, out var token);
        try
        {
            var proxy = CallProxy();
            var method = NexusTypes.FindMethod(proxy.GetType(), invocation.Method);
            var arguments = BuildArguments(method, invocation, token);

            object? returned;
            try
            {
                returned = method.Invoke(proxy, arguments);
            }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                throw;
            }

            switch (returned)
            {
                case null:
                    return null;
                case ValueTask valueTask:
                    await valueTask.ConfigureAwait(false);
                    return null;
                default:
                    var awaiter = ResultAwaiters.GetOrAdd(returned.GetType(), static t =>
                        AwaitResultMethod.MakeGenericMethod(t.GetGenericArguments()[0])
                            .CreateDelegate<Func<object, Task<object?>>>());
                    return await awaiter(returned).ConfigureAwait(false);
            }
        }
        finally
        {
            timer?.Dispose();
            Interlocked.Decrement(ref _pending);
        }
    }

    private static object?[] BuildArguments(MethodInfo method, RemoteInvocation invocation, CancellationToken token)
    {
        var parameters = method.GetParameters();
        var arguments = new object?[parameters.Length];
        var next = 0;
        for (var i = 0; i < parameters.Length; i++)
        {
            var type = parameters[i].ParameterType;
            if (type == typeof(CancellationToken))
            {
                arguments[i] = token;
            }
            else if (type == typeof(INexusDuplexPipe))
            {
                arguments[i] = RequirePipe(invocation).Pipe;
            }
            else if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(INexusDuplexChannel<>))
            {
                arguments[i] = GetChannelMethod.MakeGenericMethod(type.GetGenericArguments()[0])
                    .Invoke(null, [RequirePipe(invocation).Pipe]);
            }
            else
            {
                if (next >= invocation.Arguments.Count)
                    throw new ArgumentException($"{invocation.Method} takes more arguments than the {invocation.Arguments.Count} given.");
                arguments[i] = ClrCodec.Decode(type, invocation.Arguments[next++]);
            }
        }

        if (next != invocation.Arguments.Count)
            throw new ArgumentException($"{invocation.Method} takes {next} serialized arguments, not {invocation.Arguments.Count}.");
        return arguments;
    }

    private static InProcRemotePipe RequirePipe(RemoteInvocation invocation)
        => invocation.Pipe as InProcRemotePipe
           ?? throw new ArgumentException($"{invocation.Method} needs a pipe created by this client's CreatePipeAsync.");

    private static async Task<object?> AwaitResultAsync<T>(object valueTask) => await ((ValueTask<T>)valueTask).ConfigureAwait(false);

    /// <summary>The proxy's <c>Try</c> accessor and the method of its <c>TryMethods</c> struct matching <paramref name="method"/>.</summary>
    private static (PropertyInfo Accessor, MethodInfo Method) FindTryMethod(Type proxyType, MethodInfo method)
    {
        var parameters = method.GetParameters().Select(p => p.ParameterType).ToArray();
        if (parameters.Any(t => t == typeof(INexusDuplexPipe) || t.IsGenericType && t.GetGenericTypeDefinition() == typeof(INexusDuplexChannel<>)))
            throw new ArgumentException($"{method.Name} has a pipe or channel parameter and no Try surface.");

        var accessor = proxyType.GetProperty("Try", BindingFlags.Public | BindingFlags.Instance)
                       ?? throw new InvalidOperationException($"{proxyType} has no Try surface.");
        var tryMethod = accessor.PropertyType.GetMethod(method.Name, BindingFlags.Public | BindingFlags.Instance, parameters)
                        ?? throw new InvalidOperationException($"{accessor.PropertyType} has no Try method {method.Name}.");
        return (accessor, tryMethod);
    }

    private static Func<object, Task<RemoteTryResult>> AwaitTryMethod(Type valueTaskType)
    {
        var result = valueTaskType.GetGenericArguments()[0];
        if (result == typeof(NexusResult))
            return static v => AwaitTryResultAsync((ValueTask<NexusResult>)v);
        if (result == typeof(NexusSendResult))
            return static v => AwaitSendResultAsync((ValueTask<NexusSendResult>)v);
        return AwaitTryResultMethod.MakeGenericMethod(result.GetGenericArguments()[0])
            .CreateDelegate<Func<object, Task<RemoteTryResult>>>();
    }

    private static async Task<RemoteTryResult> AwaitTryResultAsync<T>(object valueTask)
    {
        var result = await ((ValueTask<NexusResult<T>>)valueTask).ConfigureAwait(false);
        JsonObject? thrown = null;
        if (!result.IsSuccess)
        {
            try
            {
                result.GetValueOrThrow();
            }
            catch (Exception e)
            {
                thrown = ControlErrors.FromException(e);
            }
        }

        return Build((int)result.State, result.State.ToString(), result.IsSuccess ? ClrCodec.Encode(typeof(T), result.Value) : null,
            result.Error, result.DisconnectReason, thrown);
    }

    private static async Task<RemoteTryResult> AwaitTryResultAsync(ValueTask<NexusResult> valueTask)
    {
        var result = await valueTask.ConfigureAwait(false);
        JsonObject? thrown = null;
        if (!result.IsSuccess)
        {
            try
            {
                result.ThrowIfFailed();
            }
            catch (Exception e)
            {
                thrown = ControlErrors.FromException(e);
            }
        }

        return Build((int)result.State, result.State.ToString(), null, result.Error, result.DisconnectReason, thrown);
    }

    private static async Task<RemoteTryResult> AwaitSendResultAsync(ValueTask<NexusSendResult> valueTask)
    {
        var result = await valueTask.ConfigureAwait(false);
        JsonObject? thrown = null;
        if (!result.IsSent)
        {
            try
            {
                result.ThrowIfFailed();
            }
            catch (Exception e)
            {
                thrown = ControlErrors.FromException(e);
            }
        }

        return Build((int)result.State, result.State.ToString(), null, result.Error, result.DisconnectReason, thrown);
    }

    /// <summary>The try result object of control protocol section 6.5.1 for a runtime result's members.</summary>
    internal static RemoteTryResult Build(int state, string name, JsonNode? value, Exception? error, DisconnectReason reason, JsonObject? thrown)
    {
        JsonObject? errorObject = null;
        if (state != 0)
        {
            var remote = state == (int)NexusResultState.RemoteError ? error as ProxyRemoteInvocationException : null;
            var tooLarge = state == (int)NexusResultState.TooLarge ? error as NexusMessageTooLargeException : null;
            errorObject = new JsonObject
            {
                ["code"] = remote?.RemoteErrorCode,
                ["remoteType"] = remote?.RemoteExceptionType,
                ["remoteMessage"] = remote?.RemoteMessage,
                // int in section 6.5.1: a size or limit never exceeds int (MaxMessageSize is an int).
                ["size"] = tooLarge == null ? null : checked((int)tooLarge.Size),
                ["limit"] = tooLarge == null ? null : checked((int)tooLarge.Limit),
                ["cause"] = state == (int)NexusResultState.LocalFailure && error != null ? ControlErrors.FromException(error) : null,
            };
        }

        return new RemoteTryResult(
            state,
            name,
            value,
            errorObject,
            state == (int)NexusResultState.Disconnected ? reason.ToString() : null,
            state == 0 ? null : thrown);
    }
}
