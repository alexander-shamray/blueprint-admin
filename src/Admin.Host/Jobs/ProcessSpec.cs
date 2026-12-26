namespace Admin.Host.Jobs;

/// <summary>What to run and where. Arguments are passed as a list, never joined into a shell string.</summary>
public sealed record ProcessSpec(string FileName, IReadOnlyList<string> Arguments, string WorkingDirectory)
{
    /// <summary>The command as the host shows and logs it, each of <see cref="Secrets"/> scrubbed out of it.</summary>
    public string CommandLine => Arguments.Count == 0 ? FileName : $"{FileName} {string.Join(' ', Arguments.Select(Shown))}";

    /// <summary>
    /// Whether <see cref="JobRegistry"/> keeps the job, so that <c>/api/jobs</c> lists it and a screen can reopen
    /// its output by id. False for a read whose output reaches a screen only as the view its caller parses: the
    /// <c>ps</c> and the <c>exec</c> reads that <c>ComposeService</c> runs (spec §5.2). An <c>exec</c> the operator caused
    /// is kept (<c>ComposeService.ExecListedAsync</c>).
    /// </summary>
    public bool Listed { get; init; } = true;

    /// <summary>
    /// The job's ring, in lines. A read parsed whole, which fails once its first line has left the ring
    /// (<see cref="OneShot"/>), names a larger one.
    /// </summary>
    public int OutputCapacity { get; init; } = Job.DefaultCapacity;

    /// <summary>
    /// The steps a job runs one after another under this one job, in order, or null for a job that is a single command.
    /// <see cref="JobStream"/> sends them first, so the output pane can show the steps not yet reached. Each is named by
    /// the marker line the job writes when it starts: <c>== name</c>, or a <c>$ command line</c> that contains it.
    /// </summary>
    public IReadOnlyList<string>? Steps { get; init; }

    /// <summary>
    /// Variables set for the child on top of the host's own, each a line run-locally.md gives as <c>$env:Name = …</c>.
    /// Never part of <see cref="CommandLine"/>: a value may be a connection string.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Environment { get; init; }

    /// <summary>
    /// Values never shown as they are, wherever this spec is: one is scrubbed out of any argument or variable that
    /// holds it, in <see cref="CommandLine"/>, which the job list and the host's log print, and in the transcript.
    /// No pattern can recognise these by value: the dead-letter operator's password is random hex, minted for one run
    /// (<c>Broker/DeadLetterService.cs</c>), and a password inside a connection string may hold the character a pattern
    /// ends at (<c>Broker/BffReplayConnections.cs</c>).
    /// </summary>
    public IReadOnlySet<string> Secrets { get; init; } = new HashSet<string>();

    /// <summary>
    /// Text written to the child's stdin, then closed; null leaves the host's. For a value no argument may carry, as
    /// any process can read another's argv: the dead-letter password (<c>Broker/DeadLetterService.cs</c>). Neither
    /// <see cref="CommandLine"/> nor the transcript shows it.
    /// </summary>
    public string? StandardInput { get; init; }

    /// <summary>
    /// A word as it may be shown: <see cref="Fakes.FixtureScrubber.Scrubbed"/> for each of <see cref="Secrets"/> in it,
    /// the longest first, so that one inside another leaves no tail.
    /// </summary>
    public string Shown(string word) =>
        Secrets.Where(s => s.Length > 0).OrderByDescending(s => s.Length).Aggregate(
            word, (shown, secret) => shown.Replace(secret, Fakes.FixtureScrubber.Scrubbed, StringComparison.Ordinal));
}
