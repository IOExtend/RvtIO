using ICSharpCode.SharpZipLib.Zip.Compression;
using OpenMcdf;
using RvtIO.Parsing;
using RvtIO.Writing;
using Xunit;
using Xunit.Abstractions;

namespace RvtIO.Tests;

/// <summary>Runs the page codec over the paged streams of the Revit project files found in the private fixture folder
/// (<see cref="TestFiles"/>): every file directly in the folder or in one level of subfolders. Skipped when there is none. A stream
/// over 128 MB is left out to keep the memory use of the test low.</summary>
public class PageCodecSampleTests(ITestOutputHelper output)
{
    private static readonly string[] PagedStorages = ["Formats", "Global", "Partitions"];
    private const long MaxStreamBytes = 128L * 1024 * 1024;

    private sealed record PagedStream(string File, string Name, byte[] Raw);

    internal static List<string> ProjectFiles() => RevitFiles("*.rvt");

    private static List<string> RevitFiles(params string[] patterns)
    {
        var files = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string root in TestFiles.Roots())
        {
            foreach (string folder in Directory.EnumerateDirectories(root).Prepend(root))
                foreach (string pattern in patterns)
                    files.UnionWith(Directory.EnumerateFiles(folder, pattern));
        }
        if (files.Count == 0) throw TestFiles.Missing(string.Join(", ", patterns) + " Revit files");
        return [.. files];
    }

    private static IEnumerable<PagedStream> PagedStreams(string path)
    {
        using var root = RootStorage.OpenRead(path);
        foreach (var storageEntry in root.EnumerateEntries().Where(e => e.Type == EntryType.Storage && PagedStorages.Contains(e.Name)))
        {
            var storage = root.OpenStorage(storageEntry.Name);
            foreach (var entry in storage.EnumerateEntries().Where(e => e.Type == EntryType.Stream && e.Length <= MaxStreamBytes))
            {
                using var stream = storage.OpenStream(entry.Name);
                var raw = new byte[stream.Length];
                stream.ReadExactly(raw);
                yield return new PagedStream(Path.GetFileName(path), $"{storageEntry.Name}/{entry.Name}", raw);
            }
        }
    }

    /// <summary>Where the single gzip member of a Formats or Global stream ends in the decoded body, or -1.</summary>
    private static int MemberEnd(byte[] body)
    {
        int start = body.Length > 18 && body[0] == 0x1F ? 0 : PagedGzipStream.PrefixLength;
        if (body.Length < start + 18 || body[start] != 0x1F || body[start + 1] != 0x8B || body[start + 2] != 0x08 || body[start + 3] != 0) return -1;
        var inflater = new Inflater(noHeader: true);
        inflater.SetInput(body, start + GzipMember.HeaderLength, body.Length - start - GzipMember.HeaderLength);
        var buffer = new byte[81_920];
        while (!inflater.IsFinished)
            if (inflater.Inflate(buffer) == 0 && (inflater.IsNeedingInput || inflater.IsNeedingDictionary)) return -1;
        return start + GzipMember.HeaderLength + (int)inflater.TotalIn + 8;
    }

    [SkippableTheory]
    [InlineData(105, 4, "PartitionTable")]
    [InlineData(106, 5, "DocumentIncrementTable")]
    [InlineData(256, 5, "DocumentIncrementTable")]
    [InlineData(257, 6, "DocumentIncrementTable")]
    [InlineData(549, 7, "DocumentIncrementTable")]
    public void NativeShortTailBoundary_UsesTheExpectedParityWidth(int contentBytes, int parityBits, string streamName)
    {
        string path = TestFiles.Find($"crcio-tail-{contentBytes}.rvt");
        using var root = RootStorage.OpenRead(path);
        using var stream = root.OpenStorage("Global").OpenStream(streamName);
        Assert.InRange(stream.Length, contentBytes + 1L, PagedGzipStream.PageStride - 1L);
        var native = new byte[stream.Length];
        stream.ReadExactly(native);

        byte[]? decoded = PagedGzipStream.Decompress(native);
        Assert.NotNull(decoded);
        Assert.Equal(contentBytes, MemberEnd(native));
        var layout = Assert.Single(PageCodecReference.ShortTailLayouts(native));
        Assert.Equal(parityBits, layout.ParityBits);
        Assert.Equal(new PageCheck(PageCheckStatus.Valid, 0), PageCodec.Verify(native));

        byte[] encoded = PageCodec.Encode(native.AsSpan(0, contentBytes));
        Assert.Equal(layout, Assert.Single(PageCodecReference.ShortTailLayouts(encoded)));
        Assert.Equal(new PageCheck(PageCheckStatus.Valid, 0), PageCodec.Verify(encoded));
        Assert.Equal(decoded, PagedGzipStream.Decompress(encoded));

        native[layout.DataEnd / 8] ^= (byte)(1 << (layout.DataEnd % 8));
        Assert.Equal(decoded, PagedGzipStream.Decompress(native));
        Assert.Equal(new PageCheck(PageCheckStatus.BadTail, 0), PageCodec.Verify(native));
    }

    [SkippableTheory]
    [InlineData(548, 77, 63, 6, 0x61)]
    [InlineData(1_274, 85, 127, 7, 0xC1)]
    [InlineData(1_275, 65, 167, 9, 0x221)]
    [InlineData(5_081, 81, 511, 9, 0x221)]
    [InlineData(5_082, 65, 637, 11, 0xA01)]
    [InlineData(16_541, 65, 2_047, 11, 0xA01)]
    [InlineData(16_542, 67, 2_047, 11, 0xA01)]
    public void NativePartitionTailBoundary_MatchesTheExpectedLayout(int contentBytes, int lanes, int codeBits,
        int parityBits, int generator)
    {
        string path = TestFiles.Find($"crcio-tail-{contentBytes}.rvt");
        using var root = RootStorage.OpenRead(path);
        var framing = RecordRouting.Begin(FormatsSchema.TryRead(root), out string? failure);
        Assert.True(framing is not null, failure);

        bool Frames(byte[] raw) => PartitionFraming.Walk(raw, framing.Tags, framing.IdWidth, _ => { }, out _, out _);

        // The partition must frame through its terminator at exactly this length.
        byte[] native = Assert.Single(PagedStreams(path), stream =>
            stream.Name.StartsWith("Partitions/", StringComparison.Ordinal) &&
            stream.Raw.Length > contentBytes && stream.Raw.Length < PagedGzipStream.PageDataLength &&
            Frames(stream.Raw[..contentBytes]) && !Frames(stream.Raw[..(contentBytes - 1)])).Raw;

        var layout = new PageCodecReference.ShortTailLayout(lanes, codeBits, parityBits, generator);
        Assert.True(PageCodecReference.MatchesShortTail(native, layout));
        Assert.Equal(new PageCheck(PageCheckStatus.Valid, 0), PageCodec.Verify(native));

        byte[] content = native[..contentBytes];
        byte[] encoded = PageCodec.Encode(content);
        Assert.True(PageCodecReference.MatchesShortTail(encoded, layout));
        Assert.Equal(new PageCheck(PageCheckStatus.Valid, 0), PageCodec.Verify(encoded));
        Assert.Equal(content, encoded[..contentBytes]);
        Assert.True(Frames(encoded));

        native[layout.DataEnd / 8] ^= (byte)(1 << (layout.DataEnd % 8));
        Assert.True(Frames(native));
        Assert.Equal(new PageCheck(PageCheckStatus.BadTail, 0), PageCodec.Verify(native));
    }

    [SkippableFact]
    public void NativeShortTails_MatchTheIndependentParityCheck()
    {
        var counts = new SortedDictionary<int, int>();
        var rewritten = new HashSet<int>();
        int measuredFiles = 0;
        foreach (string path in RevitFiles("*.rvt", "*.rfa", "*.rte", "*.rft"))
        {
            using var root = RootStorage.OpenRead(path);
            var framing = RecordRouting.Begin(FormatsSchema.TryRead(root), out _);
            bool measured = false;
            foreach (var stream in PagedStreams(path))
            {
                byte[] raw = stream.Raw;
                int pages = raw.Length / PagedGzipStream.PageStride;
                int size = raw.Length % PagedGzipStream.PageStride;
                if (size is < PageCodecReference.SmallestMeasuredTailSize or >= PageCodecReference.FirstLongTailSize) continue;

                byte[]? decoded = null;
                if (stream.Name.StartsWith("Partitions/", StringComparison.Ordinal))
                {
                    if (framing == null || !uint.TryParse(stream.Name.AsSpan("Partitions/".Length), out _) ||
                        !PartitionFraming.Walk(raw, framing.Tags, framing.IdWidth, _ => { }, out _, out _))
                        continue;
                }
                else if ((decoded = PagedGzipStream.Decompress(raw)) == null)
                    continue;

                var tail = raw.AsSpan(raw.Length - size);
                var layouts = PageCodecReference.ShortTailLayouts(tail);
                Assert.True(layouts.Count == 1, $"{stream.File} {stream.Name}: expected one short-tail layout, got {layouts.Count}.");
                var layout = layouts[0];
                measured = true;
                counts[layout.ParityBits] = counts.GetValueOrDefault(layout.ParityBits) + 1;
                Assert.Equal(new PageCheck(PageCheckStatus.Valid, pages), PageCodec.Verify(raw));

                if (decoded is not null &&
                    PagedGzipStream.RemoveSegments(raw) is { } body && MemberEnd(body) is > 0 and var end)
                {
                    int tailStart = pages * PagedGzipStream.PageDataLength;
                    int tailLength = end - tailStart;
                    Assert.True(tailLength * 8 <= layout.DataEnd);
                    if (tailLength >= PageCodec.MinTailLength)
                    {
                        byte[] encodedTail = PageCodec.Encode(body.AsSpan(tailStart, tailLength));
                        Assert.True(PageCodecReference.MatchesShortTail(encodedTail, layout),
                            $"{stream.File} {stream.Name}: the short writer selected a different layout for {tailLength} content bytes.");
                    }

                    // Also exercise complete-stream rewriting and parity-only damage once per observed code.
                    if (!rewritten.Add(layout.ParityBits)) continue;
                    byte[] stored = PageCodec.EncodePadded(body.AsSpan(0, end));
                    Assert.Equal(PageCheckStatus.Valid, PageCodec.Verify(stored).Status);
                    Assert.Equal(decoded, PagedGzipStream.Decompress(stored));

                    // The gzip payload is intact if only a page parity bit changes.
                    int parityByte = raw.Length - size + layout.DataEnd / 8;
                    raw[parityByte] ^= (byte)(1 << (layout.DataEnd % 8));
                    Assert.Equal(decoded, PagedGzipStream.Decompress(raw));
                    Assert.Equal(new PageCheck(PageCheckStatus.BadTail, pages), PageCodec.Verify(raw));
                    Assert.Throws<InvalidDataException>(() => PagedStreamCodec.ReadPrefix(raw));
                }
            }
            if (measured) measuredFiles++;
        }
        if (measuredFiles == 0) throw new SkipException("No native short pages in a CRC-checked gzip or framed partition stream.");
        output.WriteLine($"Revit files={measuredFiles}; short tails by parity width: " +
            string.Join(", ", counts.Select(pair => $"{pair.Key} bits={pair.Value}")));
    }

    [SkippableFact]
    public void FullPages_OfRealStreams_AreReproducedByteForByte()
    {
        int files = 0, streams = 0, pages = 0, reproduced = 0, markedPages = 0, writtenForm = 0, otherForm = 0;
        foreach (string path in ProjectFiles())
        {
            files++;
            foreach (var stream in PagedStreams(path))
            {
                streams++;
                byte[] raw = stream.Raw;
                int fullPages = raw.Length / PagedGzipStream.PageStride;
                for (int page = 0; page < fullPages; page++)
                {
                    int at = page * PagedGzipStream.PageStride;
                    pages++;
                    byte[] expected = PageCodec.FullPageTrailer(raw.AsSpan(at, PagedGzipStream.PageDataLength));
                    if (expected.AsSpan().SequenceEqual(raw.AsSpan(at + PagedGzipStream.PageDataLength, PagedGzipStream.SegmentLength)))
                    {
                        reproduced++;
                        continue;
                    }

                    // The one kind of page that is not reproduced from its payload: the page that ends a stream exactly and has set bits
                    // in the 12 bits between its payload and its parity. The codec writes those bits as zero. The page is still a codeword
                    // of the same code (Verify takes the 12 bits as data), so only the premise of the writer differs, not the code.
                    string where = $"{stream.File} {stream.Name} page {page} of {fullPages}";
                    Assert.True(page == fullPages - 1 && raw.Length == fullPages * PagedGzipStream.PageStride, where + " is not the last page");
                    Assert.True(raw[at + PagedGzipStream.PageDataLength] != 0 || (raw[at + PagedGzipStream.PageDataLength + 1] & 0x0F) != 0,
                        where + " differs although its 12 bits after the payload are zero");
                    Assert.Equal(new PageCheck(PageCheckStatus.Valid, 1), PageCodec.Verify(raw.AsSpan(at, PagedGzipStream.PageStride)));
                    markedPages++;
                }

                int tailStart = fullPages * PagedGzipStream.PageStride;
                if (raw.Length - tailStart < PageCodecReference.FirstLongTailSize) continue;
                var tail = PageCodec.Verify(raw.AsSpan(tailStart));
                Assert.True(tail.Status is PageCheckStatus.Valid or PageCheckStatus.UnsupportedTail,
                    $"{stream.File} {stream.Name}: the long last page has a length this codec writes, with other check bytes");
                if (tail.Status == PageCheckStatus.Valid) writtenForm++; else otherForm++;
            }
        }
        output.WriteLine($"files={files} streams={streams} full pages={pages} reproduced from the payload={reproduced} " +
            $"accepted with set bits after the payload={markedPages}; long last pages in the written form={writtenForm}, in another form={otherForm}");
        Assert.Equal(pages, reproduced + markedPages);
        Assert.True(reproduced > 0 && writtenForm > 0);
    }

    [SkippableFact]
    public void SingleMemberStreams_WithALastPageOfTheWrittenForm_KeepTheirLengthAndFullPages_WhenRewritten()
    {
        int rewritten = 0, notWritten = 0;
        foreach (string path in ProjectFiles())
        {
            foreach (var stream in PagedStreams(path).Where(s => !s.Name.StartsWith("Partitions/", StringComparison.Ordinal)))
            {
                byte[] raw = stream.Raw;
                int tailStart = raw.Length / PagedGzipStream.PageStride * PagedGzipStream.PageStride;
                if (raw.Length - tailStart < PageCodecReference.FirstLongTailSize ||
                    PageCodec.Verify(raw.AsSpan(tailStart)).Status != PageCheckStatus.Valid)
                {
                    notWritten++; // the last page is stored in a form this codec does not write
                    continue;
                }

                byte[]? body = PagedGzipStream.RemoveSegments(raw);
                int end = body is null ? -1 : MemberEnd(body);
                Assert.True(end > 0, $"{stream.File} {stream.Name}: no single gzip member");
                byte[] stored = PageCodec.EncodePadded(body.AsSpan(0, end));

                // The same pages and the same length; the last page differs in the bits that the original leaves at the end of its data
                // region (the codec leaves them zero) and in the parity that depends on them.
                Assert.Equal(raw.Length, stored.Length);
                Assert.True(raw.AsSpan(0, tailStart).SequenceEqual(stored.AsSpan(0, tailStart)), $"{stream.File} {stream.Name}: full pages differ");
                Assert.Equal(PageCheckStatus.Valid, PageCodec.Verify(stored).Status);
                Assert.Equal(PagedGzipStream.Decompress(raw), PagedGzipStream.Decompress(stored));
                rewritten++;
            }
        }
        output.WriteLine($"rewritten to the same length={rewritten}; last page in another form (not rewritten)={notWritten}");
        Assert.True(rewritten > 0);
    }
}
