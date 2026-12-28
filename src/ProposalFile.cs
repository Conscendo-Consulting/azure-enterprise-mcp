using System.Text.Json;

namespace Credits;

/// <summary>Single-writer local snapshot for synthetic data. The directory must be private.</summary>
public sealed class ProposalFile(string path) : IDisposable
{
    private readonly FileStream _lease = File.Open(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);

    private sealed record Entry(Order Order, Proposal Proposal);

    internal Dictionary<string, Proposal> Load(IReadOnlyDictionary<string, Order> orders)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var entries = JsonSerializer.Deserialize<Dictionary<string, Entry>>(stream)
                ?? throw new InvalidDataException("Missing proposal snapshot.");
            Dictionary<string, Proposal> proposals = [];
            foreach (var (key, entry) in entries)
            {
                if (!orders.TryGetValue(key, out var order) || entry?.Order is null || entry.Order with { Delivered = entry.Order.Delivered ?? order.Delivered } != order ||
                    entry.Proposal is not { } proposal || proposal.OrderId != key ||
                    proposal.Id == Guid.Empty || string.IsNullOrWhiteSpace(proposal.RequestedBy) ||
                    order.DaysLate < 1 || proposal.Cents <= 0 || proposal.Cents > order.ShippingCents)
                    throw new InvalidDataException("Snapshot does not match the current order book.");

                proposals.Add(key, proposal);
            }
            return proposals;
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Unreadable proposal snapshot.", error);
        }
        catch (FileNotFoundException)
        {
            return [];
        }
    }

    internal void Save(Dictionary<string, Proposal> proposals, IReadOnlyDictionary<string, Order> orders)
    {
        var temporary = path + ".tmp";
        using (var stream = File.Create(temporary))
        {
            var entries = proposals.ToDictionary(pair => pair.Key, pair => new Entry(orders[pair.Key], pair.Value));
            JsonSerializer.Serialize(stream, entries);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, path, overwrite: true);
    }

    public void Dispose() => _lease.Dispose();
}
