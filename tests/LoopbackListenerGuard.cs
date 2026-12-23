using System;
using System.Collections.Concurrent;
using System.Diagnostics.Tracing;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using LoopbackOnly;
using Xunit;

[assembly: AssemblyFixture(typeof(LoopbackListenerGuard))]

namespace LoopbackOnly;

/// <summary>
/// Fails the run of a test process that bound a socket beyond loopback, where the Windows firewall would ask and nobody
/// answer. Directory.Build.props compiles it into every test project, so it uses the framework and xunit alone. It does
/// not hear a child process, nor HttpListener on Windows, whose socket is the kernel's.
/// </summary>
internal sealed class LoopbackListenerGuard : EventListener
{
    private readonly ConcurrentQueue<string> wide = new();
    private volatile bool heard;

    public LoopbackListenerGuard()
    {
        // The event is the runtime's internal diagnostics, so a release may rename it: a guard that hears nothing says
        // so instead of passing every run.
        using Socket probe = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        probe.Bind(new IPEndPoint(IPAddress.Loopback, 0));

        if (!heard)
        {
            throw new InvalidOperationException("The loopback listener guard cannot hear this runtime bind a socket.");
        }
    }

    public override void Dispose()
    {
        base.Dispose();

        if (!wide.IsEmpty)
        {
            throw new InvalidOperationException(
                "A test process may listen on loopback alone. It bound:" + Environment.NewLine
                + string.Join(Environment.NewLine, wide.Distinct()));
        }
    }

    protected override void OnEventSourceCreated(EventSource eventSource)
    {
        if (eventSource.Name == "Private.InternalDiagnostics.System.Net.Sockets")
        {
            EnableEvents(eventSource, EventLevel.Informational, EventKeywords.All);
        }
    }

    protected override void OnEventWritten(EventWrittenEventArgs eventData)
    {
        // The payload is the socket, the member that wrote it and its message, here the endpoint.
        if (eventData.Payload is not [_, "Bind", string message]
            || !IPEndPoint.TryParse(message, out IPEndPoint? endpoint))
        {
            return;
        }

        heard = true;

        if (!IPAddress.IsLoopback(endpoint.Address))
        {
            string opener = TestContext.Current.Test?.TestDisplayName
                ?? "no test, from" + Environment.NewLine + Environment.StackTrace;
            wide.Enqueue($"{endpoint} in {opener}");
        }
    }
}
