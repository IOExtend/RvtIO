using System.Buffers.Binary;
using OpenMcdf;
using RvtIO.Parsing;

namespace RvtIO.Writing;

/// <summary>
/// Counts the elements of a file per class from its partition streams: every owner id with a record in channel 102 of the project's own
/// block (the null-key map) is one element, and the class is the class tag that opens the record body, resolved through the file's own
/// class table. An element that several partition streams hold is counted once, in the class of its last copy. Records of the keyed
/// blocks (loaded family documents) are not project elements and are not counted.
/// </summary>
internal sealed class ElementCensus(SchemaDocument document, int width)
{
    private readonly ulong _terminator = width == 8 ? ulong.MaxValue : uint.MaxValue;
    private readonly Dictionary<ulong, ushort> _tags = [];
    private readonly List<(ulong Owner, string Partition)> _taglessRecords = [];

    internal void Observe(PartitionFraming.Record record, string partition)
    {
        if (record.Block != 0 || record.Channel != 102 || record.Owner == _terminator) return;
        if (record.Body.Length < sizeof(ushort))
        {
            _taglessRecords.Add((record.Owner, partition));
            return;
        }
        _tags[record.Owner] = BinaryPrimitives.ReadUInt16LittleEndian(record.Body.Span);
    }

    internal Dictionary<string, int> CountByClass(IReadOnlySet<ulong>? onlyOwners = null)
    {
        CheckClassTags(onlyOwners);
        var nameOfTag = document.ById;
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (owner, tag) in _tags)
        {
            if (onlyOwners is not null && !onlyOwners.Contains(owner)) continue;
            string className = nameOfTag.TryGetValue(tag, out var c) ? c.Name : $"(class {tag})";
            counts[className] = counts.GetValueOrDefault(className) + 1;
        }
        return counts;
    }

    internal void CheckClassTags(IReadOnlySet<ulong>? onlyOwners = null)
    {
        foreach (var (owner, partition) in _taglessRecords)
            if (onlyOwners is null || onlyOwners.Contains(owner))
                throw new RvtInputException("truncated-or-damaged", $"Partition stream {partition} is damaged: it holds a record without a class tag.");
    }

    /// <summary>Elements per class name, or null with the reason in <paramref name="failure"/> when the count cannot be made from this
    /// file's layout: the class table has no framing classes, the id width is not known, or there is no partition stream.</summary>
    /// <exception cref="RvtInputException">A partition stream is present but its framing does not hold or a record has no class tag.</exception>
    internal static Dictionary<string, int>? CountByClass(RootStorage root, SchemaDocument document, out string? failure,
        MemoryStream? chainBuffer = null)
    {
        failure = null;
        var schema = new FormatsSchema(document);
        if (PartitionFraming.TagsOf(schema) is not { } tags) { failure = "the class table has no framing marker classes"; return null; }
        var saved = SchemaRelease.Saved(BasicFileInfoReader.Read(root).GetValueOrDefault("RevitVersion"));
        if (SchemaRelease.IdWidth(SchemaRelease.Effective(saved, SchemaRelease.FromSchema(schema))) is not int width) { failure = "the width of the element id is not known"; return null; }
        if (!root.TryOpenStorage("Partitions", out var storage)) { failure = "the file has no Partitions storage"; return null; }

        var names = storage.EnumerateEntries().Where(e => e.Type == EntryType.Stream).Select(e => e.Name)
            .Where(n => int.TryParse(n, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _))
            .OrderBy(n => int.Parse(n, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        if (names.Count == 0) { failure = "the file has no partition stream"; return null; }

        var census = new ElementCensus(document, width);
        foreach (string name in names)
        {
            using var stream = storage.OpenStream(name);
            bool ok = PartitionFraming.WalkStream(stream, tags, width, record => census.Observe(record, name),
                out string? walkFailure, out _, chainBuffer: chainBuffer);
            if (!ok) throw new RvtInputException("truncated-or-damaged", $"Partition stream {name} is damaged: its framing does not hold ({walkFailure}).");
            census.CheckClassTags(null);
        }
        return census.CountByClass();
    }
}
