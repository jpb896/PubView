// SPDX-License-Identifier: MIT

namespace PubView.Core.Cfb;

public enum CfbEntryType : byte
{
    Unknown = 0,
    Storage = 1,
    Stream = 2,
    Root = 5,
}

/// <summary>
/// One node of an OLE compound file (CFB) tree: the root, a storage, or a stream.
/// Stream contents are held fully in memory so the whole file can be re-serialised.
/// </summary>
public sealed class CfbEntry
{
    public string Name { get; set; } = "";
    public CfbEntryType Type { get; set; }
    public Guid Clsid { get; set; }
    public uint StateBits { get; set; }
    public ulong CreationTime { get; set; }
    public ulong ModifiedTime { get; set; }

    /// <summary>Stream payload. Empty for storages.</summary>
    public byte[] Data { get; set; } = Array.Empty<byte>();

    public List<CfbEntry> Children { get; } = new();

    public bool IsStream => Type == CfbEntryType.Stream;

    public CfbEntry? Find(string name) =>
        Children.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Finds a descendant by a '/'-separated path, e.g. "Quill/QuillSub/CONTENTS".</summary>
    public CfbEntry? FindPath(string path)
    {
        CfbEntry? cur = this;
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            cur = cur?.Find(part);
            if (cur == null) return null;
        }
        return cur;
    }

    public byte[]? ReadStream(string path)
    {
        var e = FindPath(path);
        return e is { IsStream: true } ? e.Data : null;
    }

    public void SetStream(string path, byte[] data)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var cur = this;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            var next = cur.Find(parts[i]);
            if (next == null)
            {
                next = new CfbEntry { Name = parts[i], Type = CfbEntryType.Storage };
                cur.Children.Add(next);
            }
            cur = next;
        }
        var leaf = cur.Find(parts[^1]);
        if (leaf == null)
        {
            leaf = new CfbEntry { Name = parts[^1], Type = CfbEntryType.Stream };
            cur.Children.Add(leaf);
        }
        leaf.Data = data;
    }
}
