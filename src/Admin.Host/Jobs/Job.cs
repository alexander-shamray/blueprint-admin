using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Admin.Host.Compose;

namespace Admin.Host.Jobs;

/// <summary>
/// One run of a child process, one-shot or long-running alike: its output as a bounded ring of numbered lines, the
/// last line of each Compose resource a long <c>--progress json</c> pull scrolled out of it, and a channel per live
/// follower; <see cref="Follow"/> and <see cref="FollowToEnd"/> say how far behind each may fall.
/// </summary>
public sealed class Job
{
    /// <summary>The lines a job keeps unless its spec names another number
    /// (<see cref="ProcessSpec.OutputCapacity"/>).</summary>
    public const int DefaultCapacity = 2000;

    private readonly Lock gate = new();
    private readonly OutputLine?[] ring;
    private readonly List<Channel<OutputLine>> followers = [];
    private readonly Dictionary<string, OutputLine> resources = [];
    private readonly TaskCompletionSource<int> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TimeProvider time;
    private long next;

    public Job(string id, ProcessSpec spec, TimeProvider time, int? capacity = null)
    {
        Id = id;
        Spec = spec;
        this.time = time;
        ring = new OutputLine?[capacity ?? spec.OutputCapacity];
        StartedAt = time.GetUtcNow();
    }

    public string Id { get; }

    public ProcessSpec Spec { get; }

    /// <summary>The ring's fixed line capacity: how many trailing lines <see cref="Since"/> can ever return.</summary>
    public int Capacity => ring.Length;

    public DateTimeOffset StartedAt { get; }

    // Private, so no reader outside this class can skip the lock: <see cref="Status"/> is the one way to see either.
    private JobState State { get; set; } = JobState.Running;

    private int? ExitCode { get; set; }

    private DateTimeOffset? exitedAt;

    /// <summary>
    /// When the job exited, or null while it runs: what <see cref="JobRegistry"/> orders its trim by.
    /// </summary>
    internal DateTimeOffset? ExitedAt
    {
        get
        {
            lock (gate)
            {
                return exitedAt;
            }
        }
    }

    /// <summary>
    /// An atomic snapshot of the state and the exit code, ordered against <see cref="MarkExited"/> by its lock: the two
    /// read apart could be seen mid-update (Running with an exit code, or Exited without one).
    /// </summary>
    public (JobState State, int? ExitCode) Status
    {
        get
        {
            lock (gate)
            {
                return (State, ExitCode);
            }
        }
    }

    public Task<int> Completion => completion.Task;

    /// <summary>Live followers still registered; for tests.</summary>
    internal int FollowerCount
    {
        get
        {
            lock (gate)
            {
                return followers.Count;
            }
        }
    }

    public void Append(OutputStream stream, string text)
    {
        lock (gate)
        {
            OutputLine line = new(next, time.GetUtcNow(), stream, text);
            ring[next % ring.Length] = line;
            next++;
            Keep(line);

            // Never wait on a slow reader here: this runs on the process's output
            // thread. A full channel means that follower is a ring behind, so it is
            // completed (it drains what it has, then ends) and dropped.
            followers.RemoveAll(follower =>
            {
                if (follower.Writer.TryWrite(line))
                {
                    return false;
                }

                follower.Writer.TryComplete();

                return true;
            });
        }
    }

    public void MarkExited(int exitCode)
    {
        lock (gate)
        {
            if (State == JobState.Exited)
            {
                return;
            }

            State = JobState.Exited;
            ExitCode = exitCode;
            exitedAt = time.GetUtcNow();

            foreach (Channel<OutputLine> follower in followers)
            {
                follower.Writer.TryComplete();
            }
        }

        completion.TrySetResult(exitCode);
    }

    /// <summary>Buffered lines with a sequence greater than <paramref name="afterSequence"/>. Pass -1 for everything still in the ring.</summary>
    public IReadOnlyList<OutputLine> Since(long afterSequence)
    {
        lock (gate)
        {
            return SinceUnlocked(afterSequence);
        }
    }

    /// <summary>True when a line newer than <paramref name="sequence"/> has been appended.</summary>
    public bool HasLinesAfter(long sequence)
    {
        lock (gate)
        {
            return next - 1 > sequence;
        }
    }

    public IReadOnlyList<OutputLine> Tail(int count)
    {
        lock (gate)
        {
            return SinceUnlocked(next - count - 1);
        }
    }

    /// <summary>
    /// Replay what is buffered after <paramref name="afterSequence"/>, then every new line until the job
    /// exits or this follower falls a ring's worth of lines behind. Only in the first case is nothing left
    /// after the last line yielded; <see cref="HasLinesAfter"/> tells the two apart.
    /// </summary>
    public IAsyncEnumerable<OutputLine> Follow(long afterSequence, CancellationToken cancellationToken) =>
        Subscribe(afterSequence, bounded: true, cancellationToken);

    /// <summary>
    /// Replay the ring, then every new line until the job exits, however far behind: the channel is unbounded and never
    /// dropped. For a step runner copying a child job, which has no reconnect to recover lines that left the ring.
    /// </summary>
    public IAsyncEnumerable<OutputLine> FollowToEnd(CancellationToken cancellationToken) =>
        Subscribe(-1, bounded: false, cancellationToken);

    private IAsyncEnumerable<OutputLine> Subscribe(long afterSequence, bool bounded, CancellationToken token)
    {
        IReadOnlyList<OutputLine> replay;
        Channel<OutputLine>? live = null;

        lock (gate)
        {
            replay = [.. Evicted(afterSequence), .. SinceUnlocked(afterSequence)];

            if (State == JobState.Running)
            {
                live = bounded
                    ? Channel.CreateBounded<OutputLine>(new BoundedChannelOptions(ring.Length)
                    {
                        SingleReader = true,
                        FullMode = BoundedChannelFullMode.Wait,
                    })
                    : Channel.CreateUnbounded<OutputLine>(new UnboundedChannelOptions { SingleReader = true });
                followers.Add(live);
            }
        }

        return FollowCore(replay, live, token);
    }

    private async IAsyncEnumerable<OutputLine> FollowCore(
        IReadOnlyList<OutputLine> replay,
        Channel<OutputLine>? live,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // The replay is inside the try: a reader that stops during it still unregisters the follower Subscribe added.
        try
        {
            foreach (OutputLine line in replay)
            {
                yield return line;
            }

            if (live is null)
            {
                yield break;
            }

            await foreach (OutputLine line in live.Reader.ReadAllAsync(cancellationToken))
            {
                yield return line;
            }
        }
        finally
        {
            if (live is not null)
            {
                lock (gate)
                {
                    followers.Remove(live);
                }
            }
        }
    }

    /// <summary>Remembers a Compose line as its resource's latest, up to one resource per ring slot: past that, new resources are not kept.</summary>
    private void Keep(OutputLine line)
    {
        if (!line.Text.StartsWith("{\"id\":", StringComparison.Ordinal) || ComposeJsonLine.ResourceOf(line.Text) is not { } id)
        {
            return;
        }

        if (resources.ContainsKey(id) || resources.Count < ring.Length)
        {
            resources[id] = line;
        }
    }

    /// <summary>Each Compose resource's last line that has left the ring and follows <paramref name="afterSequence"/>, oldest first.</summary>
    private List<OutputLine> Evicted(long afterSequence)
    {
        long oldest = next - ring.Length;

        return [.. resources.Values.Where(l => l.Sequence < oldest && l.Sequence > afterSequence).OrderBy(l => l.Sequence)];
    }

    private List<OutputLine> SinceUnlocked(long afterSequence)
    {
        // A client that has seen the latest line has nothing to replay; returning
        // here also keeps afterSequence + 1 from wrapping at long.MaxValue.
        if (afterSequence >= next - 1)
        {
            return [];
        }

        long first = Math.Max(afterSequence + 1, next - ring.Length);
        List<OutputLine> lines = [];

        for (long sequence = Math.Max(first, 0); sequence < next; sequence++)
        {
            lines.Add(ring[sequence % ring.Length]!);
        }

        return lines;
    }
}
