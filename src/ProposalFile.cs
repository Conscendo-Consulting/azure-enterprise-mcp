using System.Text.Json;

namespace Credits;

/// <summary>Single-writer local snapshot for synthetic data. The directory must be private.</summary>
public sealed class ProposalFile(string path) : IDisposable
{
    private readonly FileStream _lease = File.Open(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);

    public Dictionary<string, Proposal> Load()
    {
        try
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize<Dictionary<string, Proposal>>(stream)
                ?? throw new InvalidDataException("Missing proposal snapshot.");
        }
        catch (FileNotFoundException)
        {
            return [];
        }
    }

    public void Save(Dictionary<string, Proposal> proposals)
    {
        var temporary = path + ".tmp";
        using (var stream = File.Create(temporary))
        {
            JsonSerializer.Serialize(stream, proposals);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, path, overwrite: true);
    }

    public void Dispose() => _lease.Dispose();
}
