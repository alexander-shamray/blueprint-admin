using Admin.Host.Config;
using Anthropic;
using Common.Assistant.Anthropic;
using Common.Assistant.Providers;

namespace Admin.Host.Assistant;

/// <summary>
/// Builds the Anthropic provider (AI assistant design §8.2, §9.1). It sits in its own type so that nothing of the vendor
/// SDK is touched until <see cref="AssistantRuntime"/> asks for it, which it does only when the provider is
/// <c>anthropic</c>: with the assistant off, or on the fake, this assembly's code is never loaded.
/// </summary>
internal static partial class AnthropicProviderFactory
{
    /// <summary>
    /// The client is the SDK's own, so the credential is whatever the SDK resolves: <c>ANTHROPIC_API_KEY</c>, or the
    /// profile <c>ant auth login</c> stores. The console keeps none; with none the provider reports
    /// <c>no-credential</c>. Any other failed probe is <c>unreachable</c>, and the log names the exception's type.
    /// </summary>
    public static IAssistantProvider Create(AssistantOptions options, TimeProvider time, ILogger logger) =>
        Create(new AnthropicClient(), options, time, logger);

    /// <summary>The same provider over a client the caller built, so a test can point one at a closed port.</summary>
    internal static IAssistantProvider Create(
        AnthropicClient client,
        AssistantOptions options,
        TimeProvider time,
        ILogger logger) =>
        new AnthropicProvider(
            client,
            new AnthropicSettings(options.Model, options.Effort).Validated($"{AdminOptions.Section}:Assistant"),
            time,
            failure => ProbeFailed(logger, failure));

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "The assistant's provider is unreachable: its status probe failed with {Exception}")]
    private static partial void ProbeFailed(ILogger logger, string exception);
}
