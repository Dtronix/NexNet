using Microsoft.CodeAnalysis;

namespace NexNet.Generator.Tests;

/// <summary>
/// The non-throwing <c>Try</c> surface of every generated proxy, and NEXNET050 for a nexus member whose name collides
/// with it.
/// </summary>
class GeneratorTrySurfaceTests
{
    private const string Pair = """
using NexNet;
using NexNet.Pipes;
using NexNet.Invocation;
using System.Threading;
using System.Threading.Tasks;
namespace NexNetDemo;
partial interface IClientNexus
{
    void Notify(string text);
}
partial interface IServerNexus
{
    ValueTask<int> Add(int a, int b, CancellationToken ct);
    ValueTask Run();
    void Fire(int value);
    ValueTask Upload(INexusDuplexPipe pipe);
    ValueTask Stream(INexusDuplexChannel<int> channel);
}
[Nexus<IClientNexus, IServerNexus>(NexusType = NexusType.Client)]
partial class ClientNexus
{
    public void Notify(string text) { }
}
[Nexus<IServerNexus, IClientNexus>(NexusType = NexusType.Server)]
partial class ServerNexus
{
    public ValueTask<int> Add(int a, int b, CancellationToken ct) => new(a + b);
    public ValueTask Run() => default;
    public void Fire(int value) { }
    public ValueTask Upload(INexusDuplexPipe pipe) => default;
    public ValueTask Stream(INexusDuplexChannel<int> channel) => default;
}
""";

    private static (GeneratorDriverRunResult Result, Diagnostic[] Errors) Run(string source)
    {
        // A file path, as in a real build: diagnostics are reported at file locations, which need one.
        var compilation = CSharpGeneratorRunner.CreateCompilation(source);
        var tree = compilation.SyntaxTrees.Single();
        compilation = compilation.ReplaceSyntaxTree(tree, tree.WithFilePath("Source.cs"));
        var (_, result, errors) = CSharpGeneratorRunner.RunGeneratorWithResult(compilation);
        return (result, errors);
    }

    private static string TryStruct(GeneratorDriverRunResult result, string nexus)
    {
        var code = result.GeneratedTrees.Single(t => t.FilePath.EndsWith(nexus + ".Nexus.g.cs")).ToString();
        var start = code.IndexOf("public readonly struct TryMethods", StringComparison.Ordinal);
        var end = code.IndexOf("IInvocationMethodHash.MethodHash", start, StringComparison.Ordinal);
        return code.Substring(start, end - start);
    }

    [Test]
    public async Task TrySurfaceCompilesWithTheResultTypes()
    {
        var (result, errors) = Run(Pair + """
static class Use
{
    static async Task Client(ClientNexus.ServerProxy proxy, CancellationToken ct)
    {
        NexusResult<int> added = await proxy.Try.Add(1, 2, ct);
        NexusResult ran = await proxy.Try.Run();
        NexusSendResult fired = await proxy.Try.Fire(3);
        _ = (added, ran, fired);
    }

    static async Task Server(ServerNexus.ClientProxy proxy)
    {
        NexusSendResult notified = await proxy.Try.Notify("x");
        _ = notified;
    }
}
""");

        await Assert.That(result.Results.Select(r => r.Exception).OfType<Exception>().ToArray()).IsEmpty();
        await Assert.That(errors.Select(e => e.ToString())).IsEmpty();
    }

    [Test]
    public async Task PipeAndChannelMethodsHaveNoTryMember()
    {
        var (result, errors) = Run(Pair);
        await Assert.That(errors.Select(e => e.ToString())).IsEmpty();

        var trySurface = TryStruct(result, "ClientNexus");
        await Assert.That(trySurface).Contains(" Add(").And.Contains(" Run(").And.Contains(" Fire(");
        await Assert.That(trySurface).DoesNotContain(" Upload(").And.DoesNotContain(" Stream(");
    }

    [Test]
    public async Task PipeMethodTryCallDoesNotCompile()
    {
        var (_, errors) = Run(Pair + """
static class Use
{
    static ValueTask Client(ClientNexus.ServerProxy proxy) => proxy.Try.Upload(null!);
}
""");

        await Assert.That(errors.Any(e => e.Id == "CS1061" && e.GetMessage().Contains("Upload"))).IsTrue();
    }

    [Test]
    public async Task TryMethodsCallTheTryEntryPoints()
    {
        var (result, _) = Run(Pair);
        var trySurface = TryStruct(result, "ClientNexus");

        await Assert.That(trySurface).Contains("ValueTask<global::NexNet.Invocation.NexusResult<global::System.Int32>> Add(");
        await Assert.That(trySurface).Contains("ProxyTryInvokeAndWaitForResultCore<global::System.Int32>(0, __args, ct);");
        await Assert.That(trySurface).Contains("ValueTask<global::NexNet.Invocation.NexusResult> Run(");
        await Assert.That(trySurface).Contains("ProxyTryInvokeAndWaitForResultCore(");
        await Assert.That(trySurface).Contains("ValueTask<global::NexNet.Invocation.NexusSendResult> Fire(");
        await Assert.That(trySurface).Contains("ProxyTryInvokeMethodCore(");
        await Assert.That(trySurface).DoesNotContain("ProxyInvokeAndWaitForResultCore").And.DoesNotContain("ProxyInvokeMethodCore");
    }

    [Test]
    [Arguments("Try")]
    [Arguments("TryMethods")]
    public async Task MethodNamedLikeTheTrySurface_ReportsNexnet050(string name)
    {
        var source = """
using NexNet;
using System.Threading.Tasks;
namespace NexNetDemo;
partial interface IClientNexus { }
partial interface IServerNexus
{
    ValueTask NAME();
}
[Nexus<IServerNexus, IClientNexus>(NexusType = NexusType.Server)]
partial class ServerNexus
{
    public ValueTask NAME() => default;
}
""".Replace("NAME", name);
        var (result, errors) = Run(source);

        var collision = errors.Single(d => d.Id == DiagnosticDescriptors.TryMemberNameCollision.Id);
        await Assert.That(collision.Id).IsEqualTo("NEXNET050");
        await Assert.That(collision.Severity).IsEqualTo(DiagnosticSeverity.Error);
        await Assert.That(collision.GetMessage()).Contains("'IServerNexus'").And.Contains("'" + name + "'");
        await Assert.That(collision.Location.GetLineSpan().StartLinePosition.Line).IsEqualTo(6);
        await Assert.That(source.Substring(collision.Location.SourceSpan.Start, collision.Location.SourceSpan.Length)).IsEqualTo(name);
        await Assert.That(result.GeneratedTrees.Any(t => t.FilePath.EndsWith("ServerNexus.Nexus.g.cs"))).IsFalse();
    }

    [Test]
    public async Task ProxyInterfaceMethodNamedTry_ReportsNexnet050()
    {
        var (result, errors) = Run("""
using NexNet;
using System.Threading.Tasks;
namespace NexNetDemo;
partial interface IClientNexus
{
    void Try(int value);
}
partial interface IServerNexus { }
[Nexus<IServerNexus, IClientNexus>(NexusType = NexusType.Server)]
partial class ServerNexus { }
""");

        var collision = errors.Single(d => d.Id == DiagnosticDescriptors.TryMemberNameCollision.Id);
        await Assert.That(collision.GetMessage()).Contains("'IClientNexus'").And.Contains("'Try'");
        await Assert.That(result.GeneratedTrees.Any(t => t.FilePath.EndsWith("ServerNexus.Nexus.g.cs"))).IsFalse();
    }

    [Test]
    public async Task InheritedMethodNamedTry_ReportsNexnet050()
    {
        var (_, errors) = Run("""
using NexNet;
using System.Threading.Tasks;
namespace NexNetDemo;
partial interface IClientNexus { }
partial interface IServerNexusBase
{
    ValueTask<int> Try(int value);
}
partial interface IServerNexus : IServerNexusBase { }
[Nexus<IServerNexus, IClientNexus>(NexusType = NexusType.Server)]
partial class ServerNexus
{
    public ValueTask<int> Try(int value) => new(value);
}
""");

        var collision = errors.Single(d => d.Id == DiagnosticDescriptors.TryMemberNameCollision.Id);
        await Assert.That(collision.GetMessage()).Contains("'IServerNexus'").And.Contains("'Try'");
    }

    [Test]
    public async Task CollectionNamedTry_ReportsNexnet050()
    {
        var (result, errors) = Run("""
using NexNet;
using NexNet.Collections;
using NexNet.Collections.Lists;
namespace NexNetDemo;
partial interface IClientNexus { }
partial interface IServerNexus
{
    [NexusCollection(NexusCollectionMode.BiDirectional)]
    INexusList<int> Try { get; }
}
[Nexus<IServerNexus, IClientNexus>(NexusType = NexusType.Server)]
partial class ServerNexus { }
""");

        var collision = errors.Single(d => d.Id == DiagnosticDescriptors.TryMemberNameCollision.Id);
        await Assert.That(collision.GetMessage()).Contains("'IServerNexus'").And.Contains("'Try'");
        await Assert.That(result.GeneratedTrees.Any(t => t.FilePath.EndsWith("ServerNexus.Nexus.g.cs"))).IsFalse();
    }

    [Test]
    public async Task MethodsNamedLikeTry_AreNotReported()
    {
        var (_, errors) = Run("""
using NexNet;
using System.Threading.Tasks;
namespace NexNetDemo;
partial interface IClientNexus { }
partial interface IServerNexus
{
    ValueTask TryAgain();
    ValueTask Retry();
}
[Nexus<IServerNexus, IClientNexus>(NexusType = NexusType.Server)]
partial class ServerNexus
{
    public ValueTask TryAgain() => default;
    public ValueTask Retry() => default;
}
""");

        await Assert.That(errors.Select(e => e.ToString())).IsEmpty();
    }
}
