using System.Data.Common;
using System.Text;
using Admin.Host.Config;

namespace Admin.Host.Broker;

/// <summary>
/// The connections <c>tools/bff-replay</c> reads from its environment, as run-locally.md sets them against the local
/// Compose stack. The key names are copied from blueprint-backend's tool (<c>ReplaySettings</c>, <c>Publisher</c>), the
/// databases and BFF broker account from <c>deploy/compose/services/</c>; tests/Admin.Host.Tests/Drift reads them all.
/// </summary>
public static class BffReplayConnections
{
    public const string BffKey = "ConnectionStrings__Bff";

    public const string BrokerKey = "ConnectionStrings__RabbitMq";

    /// <summary>
    /// SQL Server as Compose publishes it, on <c>127.0.0.1</c> alone (infrastructure.yml). The address is literal because
    /// <c>localhost</c> may resolve to <c>::1</c> first, where nothing listens: the tool timed out on it, measured live.
    /// </summary>
    public const string SqlServer = "127.0.0.1,1433";

    /// <summary>The publishers whose outboxes the tool reads, each with the database its service owns.</summary>
    public static readonly string[] Publishers = ["Catalog", "Ordering", "Payments", "Shipping", "Receipts"];

    public static string OutboxKey(string publisher) => $"ConnectionStrings__{publisher}Outbox";

    public static IReadOnlyDictionary<string, string> For(AdminOptions options)
    {
        Dictionary<string, string> connections = new(StringComparer.Ordinal)
        {
            [BffKey] = Sql(options, "Bff"),
            [BrokerKey] = options.BffBrokerConnection,
        };

        foreach (string publisher in Publishers)
        {
            connections[OutboxKey(publisher)] = Sql(options, publisher);
        }

        return connections;
    }

    /// <summary>
    /// The passwords inside <see cref="For"/>'s values, for <see cref="Jobs.ProcessSpec.Secrets"/>: SQL Server's also as
    /// its connection string spells it, where a quote inside it is doubled.
    /// </summary>
    public static IReadOnlySet<string> Secrets(AdminOptions options)
    {
        HashSet<string> secrets = new(StringComparer.Ordinal)
        {
            options.SqlPassword,
            SqlPasswordPair(options)["Password=".Length..],
        };

        if (BrokerPassword(options) is { } broker)
        {
            secrets.Add(broker);
        }

        return secrets;
    }

    /// <summary>
    /// The password as <see cref="AdminOptions.BffBrokerConnection"/> spells it, or null when it holds none. Read by
    /// hand, not by <see cref="Uri"/>, which normalises what it parses and reads
    /// <c>user:12/x@host</c> as a host and a port.
    /// </summary>
    internal static string? BrokerPassword(AdminOptions options)
    {
        string url = options.BffBrokerConnection;
        int scheme = url.IndexOf("://", StringComparison.Ordinal);
        int start = scheme < 0 ? 0 : scheme + 3;
        int end = url.LastIndexOf('@');
        int colon = end > start ? url.IndexOf(':', start, end - start) : -1;

        return colon >= 0 && colon + 1 < end ? url[(colon + 1)..end] : null;
    }

    private static string Sql(AdminOptions options, string database) =>
        $"Server={SqlServer};Database={database};User Id=sa;{SqlPasswordPair(options)};TrustServerCertificate=True";

    // Quoted where it has to be: a ';' or a leading quote would otherwise end the value early.
    private static string SqlPasswordPair(AdminOptions options)
    {
        StringBuilder pair = new();
        DbConnectionStringBuilder.AppendKeyValuePair(pair, "Password", options.SqlPassword);

        return pair.ToString();
    }
}
