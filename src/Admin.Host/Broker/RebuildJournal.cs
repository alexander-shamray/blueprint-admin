namespace Admin.Host.Broker;

/// <summary>
/// The record a projection rebuild keeps while it may have <c>web-bff</c> stopped (spec §5.5): written before the stop
/// and deleted once the start has run, so a host that ends between the two leaves it for the next start to find. Its
/// presence is the whole record; the line it holds is for a person who opens the file, and nothing parses it.
/// </summary>
public sealed class RebuildJournal(string path)
{
    public string Path => path;

    public bool Exists => File.Exists(path);

    public void Write(DateTimeOffset stoppedAt)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        string temporary = path + ".tmp";
        File.WriteAllText(
            temporary,
            $"web-bff stopped for a projection rebuild at {stoppedAt:O}; the next host start starts it again.");
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>Deletes the journal; a file that cannot be deleted is the error, for the caller to say.</summary>
    public string? TryDelete()
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"The rebuild journal at {path} could not be deleted: {ex.Message}";
        }
    }
}
