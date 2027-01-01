using System.Net;
using System.Net.Sockets;
using Admin.Host.Assistant;
using Anthropic;
using Common.Assistant.Protocol;
using Common.Assistant.Providers;
using Microsoft.Extensions.Logging;
using Shouldly;

namespace Admin.Host.Tests.Assistant;

public sealed class AnthropicProviderFactoryTests
{
    [Fact]
    public async Task An_unreachable_probe_logs_the_exceptions_type_name()
    {
        // Bound and never listening, so a connection is refused and no other process can take the port.
        using Socket closed = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        closed.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        AnthropicClient client = new()
        {
            ApiKey = "not-a-key",
            BaseUrl = $"http://{closed.LocalEndPoint}",
            MaxRetries = 0,
        };
        CapturingLogger logger = new();
        IAssistantProvider provider = AnthropicProviderFactory.Create(
            client,
            new AssistantOptions(),
            TimeProvider.System,
            logger);

        ProviderStatus status = await provider.StatusAsync(TestContext.Current.CancellationToken);

        status.Available.ShouldBeFalse();
        status.Reason.ShouldBe(StatusReason.Unreachable);
        (LogLevel level, string message) = logger.Entries.ShouldHaveSingleItem();
        level.ShouldBe(LogLevel.Warning);
        message.ShouldEndWith("failed with AnthropicIOException");
    }

    private sealed class CapturingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add((logLevel, formatter(state, exception)));
    }
}
