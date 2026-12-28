using System.Collections.Concurrent;

namespace MeshSignalMonitor;

/// <summary>Works out which router an ID stands for, and what it is called.</summary>
public sealed class RouterNames(Snapshot data)
{
    private readonly HashSet<string> _heard = data.Receptions.Select(r => r.RouterId).OfType<string>().ToHashSet();
    private readonly Dictionary<string, string> _longIds = LongIds(data.Receptions.Select(r => r.RouterId).OfType<string>().ToHashSet());
    private readonly ConcurrentDictionary<string, string> _names = []; // filled by every open page at once

    /// <summary>
    /// Packets may carry 1, 2 or 3 bytes of a router's key. A short ID is taken to be the longer one
    /// when exactly one router we hear fits it. Otherwise it stays as it is.
    /// </summary>
    private static Dictionary<string, string> LongIds(HashSet<string> heard)
    {
        var result = new Dictionary<string, string>();
        foreach (var id in heard)
        {
            var longer = heard.Where(h => h.Length > id.Length && h.StartsWith(id, StringComparison.Ordinal)).ToList();
            longer.RemoveAll(h => longer.Any(o => o.Length > h.Length && o.StartsWith(h, StringComparison.Ordinal)));
            if (longer.Count == 1) result[id] = longer[0];
        }
        return result;
    }

    public string Resolve(string id) => _longIds.GetValueOrDefault(id, id);

    /// <summary>The router's name, or its ID when unknown or shared by several.</summary>
    public string NameOf(string id) => _names.GetOrAdd(Resolve(id), key => Candidates(key) is [var only] ? only : key);

    /// <summary>As <see cref="NameOf"/>, but for a shared ID it adds which of the routers we hear it may be.</summary>
    public string Describe(string id)
    {
        var name = NameOf(id);
        if (name != Resolve(id)) return name;
        var maybe = _heard.Where(h => h.Length > id.Length && h.StartsWith(id, StringComparison.Ordinal))
            .Select(NameOf).Distinct().Order(StringComparer.Ordinal).ToList();
        return maybe.Count is 0 or > 3 ? name : $"{name} ({string.Join(" or ", maybe)}?)";
    }

    public List<string> Candidates(string id) => data.Nodes
        .Where(n => n.Type is NodeType.Repeater or NodeType.Room && n.PublicKey.StartsWith(id, StringComparison.Ordinal))
        .Select(n => n.Name).Order(StringComparer.Ordinal).ToList();
}
