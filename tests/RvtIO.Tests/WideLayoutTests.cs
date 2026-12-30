using System.Buffers.Binary;
using RvtIO.Internal;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

/// <summary>A file of 64-bit element identifiers is read by its own layout: the identifier width of a view, the size of a GInfo,
/// and the narrowing of the owner of each record and block (<see cref="WideHeaderNarrower"/>), on synthetic data.</summary>
public class WideLayoutTests
{
    private static SchemaDocument Shipped()
    {
        using var stream = typeof(RvtFileReader).Assembly.GetManifestResourceStream("RvtIO.Resources.r22_schemas.json")!;
        return TfSchemaReader.ReadShipped2022(stream);
    }

    [Fact]
    public void AViewOfWideIdentifiersReadsEightBytesAndTheKeyOfTheLowHalf()
    {
        var shipped = Shipped();
        const long id = 0x1_0000_0009L;
        var data = new byte[12];
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(2), id);

        Assert.Equal(4, TfBlockDeserializer.FileIdBytes);
        using (TfBlockDeserializer.UseFile(new FileLayout(shipped, shipped, 8), null))
        {
            Assert.Equal(8, TfBlockDeserializer.FileIdBytes);
            Assert.Equal(8, TfBlockDeserializer.IdWidthOfFile);
            // no key map: the low 32 bits, as the rewrite into the Revit 2022 layout kept them
            Assert.Equal(9, TfBlockDeserializer.FileIdKey(id));
            Assert.Equal(9, TfBlockDeserializer.ReadIdAt(data, 2));
        }
        using (TfBlockDeserializer.UseFile(new FileLayout(shipped, shipped, 4), null))
        {
            Assert.Equal(4, TfBlockDeserializer.FileIdBytes);
            Assert.Equal(unchecked((int)(id >> 32)), TfBlockDeserializer.ReadIdAt(data, 6));
        }
        Assert.Equal(4, TfBlockDeserializer.FileIdBytes);
    }

    [Fact]
    public void TheGInfoOfAWideFileHoldsAnEightByteCategoryId()
    {
        var shipped = Shipped();
        var plain = TfBlockDeserializer.GInfoLayout;
        Assert.Equal(16, plain.Size);
        using (TfBlockDeserializer.UseFile(new FileLayout(shipped, shipped, 8), null))
        {
            var wide = TfBlockDeserializer.GInfoLayout;
            // the category is an element identifier: it is the only field that grows
            Assert.Equal(plain.Size + 4, wide.Size);
            Assert.Equal(plain.Tag, wide.Tag);
            Assert.Equal(plain.Control, wide.Control);
            Assert.Equal(plain.Category, wide.Category);
            Assert.Equal(plain.Flags + 4, wide.Flags);
        }
        using (TfBlockDeserializer.UseFile(new FileLayout(shipped, shipped, 4), null))
            Assert.Equal(plain, TfBlockDeserializer.GInfoLayout);
    }

    /// <summary>The header of a file of 64-bit identifiers gives its category under the condition of the Revit 2022 layout: only where
    /// the identifier of the owner view, the second one behind it, is unset.</summary>
    [Theory]
    [InlineData(-1L, -2000011)]
    [InlineData(1234L, null)]
    public void TheCategoryOfAWideHeaderIsTakenOnlyWithoutAnOwnerView(long ownerView, int? expected)
    {
        static SchemaField Field(string name, byte type, int? reference = null) => new(name, type, 0, 0, null, reference, null, null);
        var shipped = Shipped();
        // the classes that give the entry of the regeneration history its shape, as a file of 64-bit identifiers declares them
        var own = new SchemaDocument
        {
            Classes =
            [
                new(20, "Identifier", 0, 2, [Field("m_id64", 11)], []),
                new(21, "ElementRegenerationInfo", 0, 3,
                    [Field("m_otherElementId", 14, 20), Field("m_otherInt64", 11), Field("m_nAtomType", 3)], []),
                new(22, "Pair", 0, 1, [Field("first", 14, 21), Field("second", 4)], []),
                new(23, "Map", 0, 1, [Field("m_pairs", 14, 22)], []),
                new(24, shipped.Classes.First(c => c.Id == 1340).Name, 0, 1, [Field("m_regenHistory", 14, 23)], []),
            ],
        };
        // no history entry: [high half of the count][category][family][owner view][design option]
        byte[] body = Bytes(Filled(2, 0), BitConverter.GetBytes(-2000011L), Filled(8, 0xFF), BitConverter.GetBytes(ownerView), Filled(8, 0xFF));
        var record = new ElementRecord { ElemId = 5, Body = body, Subclass = 0 };
        using (TfBlockDeserializer.UseFile(new FileLayout(own, shipped, 8), null))
        {
            Assert.Equal(22, TfBlockDeserializer.FileRegenEntryLength());
            RecordParser.ExtractBodyParams(record);
        }
        Assert.Equal(expected, record.CategoryId);
    }

    /// <summary>The class tag of ElementParents is the file's own number, which can equal two bytes of an identifier in front of it:
    /// the lists of the record are searched behind the identifiers of the header.</summary>
    [Fact]
    public void TheParentListsOfARecordAreNotSearchedInTheIdentifiersOfItsHeader()
    {
        const int tag = 0x0582, family = 0x058210;
        var shipped = Shipped();
        var own = new SchemaDocument { Classes = [new(tag, shipped.Classes.First(c => c.Id == 1352).Name, 0, 1, [], [])] };
        // [high half of the count][category][family][owner view][design option][outline][tag][count][two ids][repeated size]
        byte[] body = Bytes(Filled(2, 0), Filled(4, 0xFF), U32(family), Filled(8, 0xFF), Filled(48, 0),
            BitConverter.GetBytes((ushort)tag), U32(2), U32(1003), U32(1004), Filled(4, 0));
        var record = new ElementRecord { ElemId = family + 8, Body = body, Subclass = 0 };
        using (TfBlockDeserializer.UseFile(new FileLayout(own, shipped, 4), null))
        {
            Assert.Equal(tag, TfBlockDeserializer.FileTagOf(1352));
            RecordParser.ExtractReferences(record);
        }
        Assert.Equal([1003u, 1004u], record.References);
    }

    /// <summary>The level, family, phases and design option behind the id of an element have the width of the file's identifiers.</summary>
    [Theory]
    [InlineData(4, -1L, true)]
    [InlineData(8, -1L, true)]
    [InlineData(4, 77L, false)]
    [InlineData(8, 77L, false)]
    public void TheBaseFieldsOfAnElementHaveTheIdentifierWidthOfTheFile(int width, long ownerView, bool read)
    {
        var shipped = Shipped();
        long[] ids = [500, 11, 12, -1, ownerView, 13, -1, -4];
        byte[] block = Bytes([Filled(6, 0xFF), .. ids.Select(id => Owner(width, id))]);
        var fields = new Dictionary<uint, BaseElementFields>();
        using (TfBlockDeserializer.UseFile(new FileLayout(shipped, shipped, width), null))
            BlockParser.ExtractBaseFieldsFromBlock(block, 0, block.Length, 500, fields);

        Assert.Equal(read, fields.TryGetValue(500, out var found));
        if (!read) return;
        Assert.Equal((11, 12, 13, -1, -4),
            (found!.AssocLevelId, found.FamId, found.CreatedPhaseId, found.DemolishedPhaseId, found.BaseDesignOptionId));
    }

    /// <summary>A table read as a block gives no category in a file read by its own layout: it has one byte, or another class than the
    /// index states for the element.</summary>
    [Theory]
    [InlineData(1, null, null)]
    [InlineData(24, null, -2000240)]
    [InlineData(24, 0x02DE, -2000240)]
    [InlineData(24, 0x07C6, null)]
    public void OnlyTheOwnBlockOfAnElementGivesItsCategory(int size, int? ownClass, int? expected)
    {
        var shipped = Shipped();
        byte[] chunk = Bytes(U32(40), U32(0), U32((uint)size), U32(0x02DE), Filled(size + 8, 0));
        var state = new ParsingState { WideSchema = new FileSchema(new SchemaDocument()), R22View = true };
        state.Records[40] = new ElementRecord { ElemId = 40, Body = Filled(4, 0), Subclass = 0 };
        if (ownClass is int own)
        {
            state.NativeRootClassNames[40] = "Own";
            state.ElemClassIdx[40] = (ushort)own;
        }
        using (TfBlockDeserializer.UseFile(new FileLayout(shipped, shipped, 8), null))
            BlockParser.ParseBlock(chunk, 0, 40, (uint)size, true, state, false, []);
        Assert.Equal(expected, state.Records[40].CategoryId);
    }

    /// <summary>A string parameter of a family symbol ends in two unset identifiers with a marker between them. The text around a value
    /// in a tag label ends in one, which is eight bytes long in a 64-bit file.</summary>
    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    public void ATextBeforeOneUnsetIdentifierIsNoParameter(int width)
    {
        var shipped = Shipped();
        byte[] text = [(byte)'A', 0], key = Owner(width, -1001529);
        byte[] parameter = Bytes(Filled(8, 0), U32(1), text, Owner(width, -1), U32(0x0EB6), Filled(6, 0), Owner(width, -1), key, Filled(8, 0));
        byte[] label = Bytes(Filled(8, 0), U32(1), text, Owner(width, -1), key, Filled(8, 0));
        var strings = new Dictionary<uint, Dictionary<int, string>>();
        using (TfBlockDeserializer.UseFile(new FileLayout(shipped, shipped, width), null))
        {
            BlockParser.ExtractFamilySymbolStrings(parameter, 0, parameter.Length, 40, strings);
            BlockParser.ExtractFamilySymbolStrings(label, 0, label.Length, 41, strings);
        }
        Assert.Equal("A", strings[40][-1001529]);
        Assert.False(strings.ContainsKey(41));
    }
    /// <summary>The scans for curve blocks hit other elements too; the class the file states for an element says it is no curve.</summary>
    [Theory]
    [InlineData("FillPatternElem", true, false)]
    [InlineData("ProjectPhase", true, false)]
    [InlineData("CurveElem", true, true)]
    [InlineData(null, true, true)]
    [InlineData("FillPatternElem", false, true)]
    public void OnlyACurveElementKeepsAScannedCurve(string? rootClass, bool ownSchema, bool kept)
    {
        var state = new ParsingState { WideSchema = ownSchema ? new FileSchema(new SchemaDocument()) : null, R22View = true };
        if (rootClass != null) state.NativeRootClassNames[3] = rootClass;
        state.DetailCurveStyles[3] = 44;
        state.SketchCurves[3] = new RvtIO.Model.LocationCurve { Length = 1 };
        state.CurveGeometry[3] = (44, 1, null, null);
        state.CurveBlockOwners.Add(3);
        ElementBuilder.DropCurvesOfOtherClasses(state);
        Assert.Equal((kept, kept, kept, kept), (state.DetailCurveStyles.ContainsKey(3), state.SketchCurves.ContainsKey(3),
            state.CurveGeometry.ContainsKey(3), state.CurveBlockOwners.Contains(3)));
    }
    /// <summary>The style a curve stores takes the place of the empty value its record lists, not of a stored one.</summary>
    [Theory]
    [InlineData(true, 1, false, 44)]
    [InlineData(true, 4, false, -1)]
    [InlineData(true, 1, true, -1)]
    [InlineData(false, 1, false, -1)]
    public void TheStoredStyleOfACurveReplacesTheEmptyValueOfItsRecord(bool ownSchema, int storage, bool stored, int expected)
    {
        var state = new ParsingState { WideSchema = ownSchema ? new FileSchema(new SchemaDocument()) : null, R22View = true };
        state.DetailCurveStyles[3] = 44;
        var parameter = BipHelpers.MakeBipParam(-1006210, "BUILDING_CURVE_GSTYLE",
            storage == 1 ? RvtIO.Model.StorageType.Integer : RvtIO.Model.StorageType.ElementId, -1);
        parameter.FromNativeFields = stored;
        var curve = new RvtIO.Model.Element { Id = 3, Parameters = [parameter] };
        ElementBuilder.ApplyCapturedCurveStyles(new RvtIO.Model.RevitFileInfo { Elements = [curve] }, state);
        Assert.Equal(expected, Assert.Single(curve.Parameters, p => p.Id == -1006210).Value);
    }
    /// <summary>The wall of a release without a cross section field stores its two flags where Revit 2022 has that field.</summary>
    [Theory]
    [InlineData(true, 1, 1)]
    [InlineData(false, null, 1)]
    public void AWallOfAReleaseWithoutACrossSectionGivesNone(bool stored, int? crossSection, int significant)
    {
        var shipped = Shipped();
        var own = new SchemaDocument
        {
            Classes = [.. shipped.Classes.Select(c => c.Id != 362 || stored ? c
                : c with { Fields = [.. c.Fields.Where(field => field.Name != "m_wallCrossSection")] })],
        };
        byte[] block = Bytes(U32(500), U32(11), U32(unchecked((uint)-9)), U32(unchecked((uint)-12)), U32(unchecked((uint)-12)),
            Filled(4, 0xFF), U32(0), U32(3), U32(0), U32(0), U32(2), stored ? U32(1) : [], [0, 1], Filled(16, 0));
        var state = new ParsingState();
        state.Records[40] = new ElementRecord { ElemId = 40, CategoryId = -2000011 };
        using (TfBlockDeserializer.UseFile(new FileLayout(own, shipped, 4), null))
            BlockParser.ExtractWallIntBipsFromBlock(block, 0, block.Length, 40, state.ElemBipInts, state.Records);

        var read = state.ElemBipInts[40];
        Assert.Equal(crossSection, read.TryGetValue(-1019100, out int value) ? value : null);
        Assert.Equal((2, significant), (read[-1001122], read[-1001596]));
    }

    /// <summary>A 64-bit file gives the shading entry of a material by its fields: the appearance asset holds the colour of a material
    /// that has neither a background pattern nor structural properties.</summary>
    [Theory]
    [InlineData(8, -1, 0, -1, true)]
    [InlineData(8, 20, 0, -1, false)]
    [InlineData(8, -1, 255, -1, false)]
    [InlineData(8, -1, 0, 600, false)]
    [InlineData(4, -1, 0, -1, false)]
    public void TheShadingEntryOfAMaterialComesFromItsFields(int width, int pattern, int patternColor, int structural, bool held)
    {
        var shipped = Shipped();
        var material = new TfBlockDeserializer.NativeParams();
        foreach (var (name, value) in new[] { ("2479:m_color", 0x102030), ("2479:m_shininess", 64), ("m_appearanceAssetId", 500),
            ("m_surfaceBackgroundPatternId", pattern), ("m_surfaceBackgroundPatternColor", patternColor), ("m_structuralPropertySetId", structural) })
            material.Fields[name] = value;
        var state = new ParsingState();
        using (TfBlockDeserializer.UseFile(new FileLayout(shipped, shipped, width), null))
            BlockParser.ExtractMaterialFields(material, 700, state);
        Assert.True(state.MaterialAppearances.ContainsKey(700));
        if (!held) Assert.Empty(state.ShadingEntries);
        else
        {
            Assert.Equal([500u], state.ShadingEntries.Keys);
            Assert.Equal([((0x102030, 64), 1)], state.ShadingEntries[500].Select(vote => (vote.Key, vote.Value)));
        }
    }
    /// <summary>Keys of identifiers above the 32-bit range are the same for every reader that asks at the same time.</summary>
    [Fact]
    public void IdentifiersKeepOneKeyForReadersOfSeveralThreads()
    {
        var ids = new ElementIdMap([new ElemTableLayout.Row(int.MaxValue, int.MaxValue, 0, 0, 0)]);
        long[] sources = [.. Enumerable.Range(1, 2000).Select(i => (long)int.MaxValue + i)];
        var keys = new int[8][];
        Parallel.For(0, keys.Length, reader => keys[reader] = [.. sources.Select(ids.Key)]);
        Assert.All(keys, own => Assert.Equal(keys[0], own));
        Assert.Equal(sources.Length, keys[0].Distinct().Count());
        Assert.DoesNotContain(int.MaxValue, keys[0]);
        Assert.Equal(sources, keys[0].Select(ids.SourceId));
        Assert.Equal((500, -1), (ids.Key(500), ids.Key(-1)));
    }
    /// <summary>The regeneration history of a header names a text parameter without an element: that is no value of it.</summary>
    [Theory]
    [InlineData(-1, "")]
    [InlineData("a text", "a text")]
    [InlineData(7, 7)]
    public void AnUnsetReferenceIsNoValueOfATextParameter(object stored, object expected)
    {
        var held = BipHelpers.MakeBipParam(-1002002, "ALL_MODEL_FAMILY_NAME", null, stored);
        ElementBuilder.TakeTypeLevelDefault(held,
            BipHelpers.MakeBipParam(-1002002, "ALL_MODEL_FAMILY_NAME", RvtIO.Model.StorageType.String, "", hasNoRevitValue: true));
        Assert.Equal(expected, held.Value);
    }
    private static byte[] Bytes(params byte[][] parts) => [.. parts.SelectMany(part => part)];

    private static byte[] Filled(int length, byte value) => Enumerable.Repeat(value, length).ToArray();

    private static byte[] U32(uint value) => BitConverter.GetBytes(value);

    private static byte[] Owner(int width, long value) => width == 8 ? BitConverter.GetBytes(value) : BitConverter.GetBytes((uint)value);

    // [owner][u32 size][size bytes][u32 size]
    private static byte[] Record(int width, long owner, int size, byte fill) =>
        Bytes(Owner(width, owner), U32((uint)size), Filled(size, fill), U32((uint)size));

    // [owner][u32 adler][u32 size][size bytes][u32 size]
    private static byte[] Block(int width, long owner, int size, byte fill) =>
        Bytes(Owner(width, owner), U32(0xABCD), U32((uint)size), Filled(size, fill), U32((uint)size));

    // ff*4, then the count (counted separators only), then eight zero bytes; ff*width in the source width
    private static byte[] Separator(int width, bool counted, uint count) =>
        counted ? Bytes(Filled(width, 0xFF), U32(count), Filled(8, 0)) : Bytes(Filled(width, 0xFF), Filled(8, 0));

    private static byte[] Stream(int width) => Bytes(
        Record(width, 7, 6, 0x11), Record(width, 8, 9, 0x12),
        Separator(width, false, 0),
        Block(width, 7, 20, 0x21), Block(width, 8, 30, 0x22),
        Separator(width, true, 2),
        Block(width, 7, 10, 0x31),
        Separator(width, true, 1));

    [Fact]
    public void ARecordAndABlockOfAWideStreamKeepEverythingButTheWidthOfTheirOwner()
    {
        byte[] wide = Stream(8);
        var placed = new Dictionary<long, WideHeaderNarrower.Placed>();
        var chunks = new WideHeaderNarrower(8, null).Stream([wide], placed);

        // the same stream as a file of 4-byte identifiers stores it
        Assert.Equal(Stream(4), Assert.Single(chunks));
        // three blocks were placed, each narrower by the four bytes of its owner
        Assert.Equal(3, placed.Count);
        Assert.All(placed.Values, block => Assert.Equal(block.SourceLength - 4, block.Length));
    }

    [Fact]
    public void AnUnreadTailLongerThanOneArrayKeepsItsChunksAndIsReported()
    {
        byte[] sections = Stream(8);
        // the same chunk many times, which takes no memory of its own
        byte[] unknown = Filled(1 << 20, 0x5A);
        var narrower = new WideHeaderNarrower(8, null);
        var chunks = narrower.Stream([sections, .. Enumerable.Repeat(unknown, 2048)]);

        Assert.Equal(2049, chunks.Count);
        Assert.Equal(Stream(4), chunks[0]);
        Assert.All(chunks.Skip(1), chunk => Assert.Same(unknown, chunk));
        Assert.Contains(FormattableString.Invariant($"{sections.Length:N0} of {sections.Length + 2048L * unknown.Length:N0} decoded bytes"), narrower.StoppedEarly);
        Assert.Contains("5A5A", narrower.StoppedEarly);

        narrower.Stream([sections]);
        Assert.Null(narrower.StoppedEarly);
    }

    /// <summary>A stream that ends after an item, before the separator that has to follow it, is cut off although no byte is left: it is
    /// reported, also after a whole section, and what is there is still narrowed. A stream of whole sections and an empty one are not.</summary>
    [Fact]
    public void AStreamThatEndsInsideASectionIsReported()
    {
        static byte[][] Parts(int width) =>
        [
            Record(width, 7, 6, 0x11), Separator(width, false, 0), Block(width, 7, 20, 0x21), Separator(width, true, 1),
            Block(width, 7, 10, 0x31), Separator(width, true, 1),
        ];
        var narrower = new WideHeaderNarrower(8, null);
        foreach (int before in new[] { 0, 1 })
            for (int count = 0; count <= 6; count++)
            {
                byte[] Cut(int width) => Bytes([.. Enumerable.Repeat(Stream(width), before), .. Parts(width).Take(count)]);
                byte[] wide = Cut(8);
                Assert.Equal(Cut(4), Bytes([.. narrower.Stream([wide])]));
                Assert.Equal(count is 0 or 6, narrower.StoppedEarly == null);
                Assert.Equal(narrower.StoppedEarly, narrower.CheckSections([wide]));
            }
    }

    /// <summary>A separator is an empty item. One whose size or closing size is not zero announces a body that is not there: the section does
    /// not end with it, and its bytes stay as the file stores them.</summary>
    [Theory]
    [InlineData(0, 8)]
    [InlineData(0, 12)]
    [InlineData(1, 12)]
    [InlineData(1, 16)]
    [InlineData(2, 12)]
    [InlineData(2, 16)]
    public void ASeparatorWithASizeEndsNoSection(int which, int word)
    {
        byte[] record = Record(8, 7, 6, 0x11), root = Block(8, 7, 20, 0x21), second = Block(8, 7, 10, 0x31);
        byte[][] parts = [record, Separator(8, false, 0), root, Separator(8, true, 1), second, Separator(8, true, 1)];
        int at = parts.Take(2 * which + 1).Sum(part => part.Length);
        byte[] wide = Bytes(parts);
        var narrower = new WideHeaderNarrower(8, null);
        narrower.Stream([wide]);
        Assert.Null(narrower.StoppedEarly);

        wide[at + word] = 2;
        byte[] narrowed = Bytes([.. narrower.Stream([wide])]);

        Assert.Contains(FormattableString.Invariant($"the sections end at {at:N0} of {wide.Length:N0} decoded bytes"), narrower.StoppedEarly);
        Assert.Equal(narrower.StoppedEarly, narrower.CheckSections([wide]));
        Assert.Equal(wide[at..], narrowed[^(wide.Length - at)..]);
    }

    /// <summary>An element without geometry can have a block of no bytes in the last part of a section, also in a section without records: the
    /// section goes on to its separator. A header or a root has the tag of its class at least, and a body of one byte is none anywhere: the
    /// stream is reported as stopped there. An owner of zeros with nothing in it is no item.</summary>
    [Theory]
    [InlineData(8, 10, 10, 0, true)]
    [InlineData(8, 2, 2, 2, true)]
    [InlineData(8, 9_000_000, 10, 10, true)]
    [InlineData(0, 10, 10, 0, false)]
    [InlineData(8, 0, 10, 10, false)]
    [InlineData(8, 1, 10, 10, false)]
    [InlineData(8, 10, 0, 10, false)]
    [InlineData(8, 10, 1, 10, false)]
    [InlineData(8, 10, 10, 1, false)]
    public void OnlyAGeometryBlockCanBeEmpty(long owner, int record, int root, int geometry, bool whole)
    {
        byte[] Section(int width) => Bytes(Record(width, owner, record, 0x11), Separator(width, false, 0),
            Block(width, owner, root, 0x21), Separator(width, true, 1), Block(width, owner, geometry, 0x31), Separator(width, true, 1),
            Separator(width, false, 0), Separator(width, true, 0), Block(width, owner, geometry, 0x31), Separator(width, true, 1));
        var narrower = new WideHeaderNarrower(8, null);

        byte[] wide = Bytes(Section(8), Stream(8)), narrowed = Bytes([.. narrower.Stream([wide])]);

        Assert.Equal(whole, narrower.StoppedEarly == null);
        Assert.Equal(narrower.StoppedEarly, narrower.CheckSections([wide]));
        if (whole) Assert.True(narrowed.AsSpan().SequenceEqual(Bytes(Section(4), Stream(4))));
    }

    [Fact]
    public void AnOwnerIsNarrowedToItsKeyAndASplitStreamIsCutAtItemBoundaries()
    {
        byte[] wide = Stream(8);
        // the stream arrives in two chunks, cut in the middle of the first block
        int cut = Stream(8).Length / 2;
        var chunks = new WideHeaderNarrower(8, null).Stream([wide[..cut], wide[cut..]]);
        Assert.Equal(Stream(4), Assert.Single(chunks));

        // an owner with bits above the low half keeps the low half without a key map
        byte[] big = Bytes(Record(8, 0x1_0000_0007L, 6, 0x11), Separator(8, false, 0), Separator(8, true, 0), Separator(8, true, 0));
        var narrowed = new WideHeaderNarrower(8, null).Stream([big]);
        Assert.Equal(7u, BitConverter.ToUInt32(Assert.Single(narrowed), 0));
    }

    [Fact]
    public void AnItemTheGrammarDoesNotTakeIsCopiedAsItIs()
    {
        // a trailing run that is no record, block or separator is not touched
        byte[] tail = [1, 2, 3, 4, 5, 6, 7];
        byte[] wide = Bytes(Stream(8), tail);
        var chunks = new WideHeaderNarrower(8, null).Stream([wide]);
        Assert.Equal(Bytes(Stream(4), tail), Bytes([.. chunks]));
    }

    // a section with no records and no blocks, then one with a record: the first is skipped as a section, not read as a stop
    [Fact]
    public void ASectionWithoutItemsIsPassedAndTheNextOneIsNarrowed()
    {
        byte[] Pruned(int width) => Bytes(Separator(width, false, 0), Separator(width, true, 0), Separator(width, true, 0));
        byte[] Stream2(int width) => Bytes(Pruned(width), Record(width, 10, 6, 0x11), Pruned(width));
        var chunks = new WideHeaderNarrower(8, null).Stream([Stream2(8)]);
        Assert.Equal(Stream2(4), Bytes([.. chunks]));
    }

    [Fact]
    public void AFrameOfTheProjectBlockListsItsRecordsNarrowedAndLeavesOutTheHeaders()
    {
        // [owner:8][channel != 101: checksum:4][size:4][payload][size:4]; a header (channel 101) has no checksum
        byte[] Item(long owner, bool header, int size, byte fill) =>
            header ? Record(8, owner, size, fill) : Block(8, owner, size, fill);
        byte[] header = Item(123, true, 12, 0x11), root = Item(123, false, 12, 0x21), geometry = Item(456, false, 8, 0x31);
        byte[] stream = [.. header, .. root, .. geometry];
        int cut = header.Length + 10; // the root runs into the next segment
        var source = new PartitionFraming.Framed([stream[..cut], stream[cut..]],
            [new(101, 123, 0, header.Length), new(102, 123, header.Length, root.Length), new(103, 456, header.Length + root.Length, geometry.Length)], 8);
        var narrower = new WideHeaderNarrower(8, null);

        var framed = narrower.Framed(source)!;

        Assert.Equal(4, framed.IdWidth);
        Assert.Equal([(102, 123UL), (103, 456UL)], framed.Items.Select(i => (i.Channel, i.Owner)));
        byte[][] expected = [Block(4, 123, 12, 0x21), Block(4, 456, 8, 0x31)];
        for (int i = 0; i < 2; i++)
        {
            var (data, start, copied) = framed.Bytes(framed.Items[i]);
            Assert.False(copied);
            Assert.Equal(expected[i], data.AsSpan(start, framed.Items[i].Length).ToArray());
        }
        // a frame of another width than the file's is not narrowed
        Assert.Null(narrower.Framed(source with { IdWidth = 4 }));
    }

    [Fact]
    public void AFrameIsReadFromTheChunksTheStreamWasNarrowedInto()
    {
        byte[] record = Record(8, 7, 6, 0x11), root = Block(8, 7, 20, 0x21), otherRoot = Block(8, 8, 30, 0x22), second = Block(8, 7, 10, 0x31);
        byte[] stream = Bytes(record, Separator(8, false, 0), root, otherRoot, Separator(8, true, 2), second, Separator(8, true, 1));
        int rootAt = record.Length + 16, otherRootAt = rootAt + root.Length, secondAt = otherRootAt + otherRoot.Length + 20;
        // the second root block runs from one chunk into the next
        List<byte[]> chunks = [stream[..(otherRootAt + 10)], stream[(otherRootAt + 10)..]];
        var source = new PartitionFraming.Framed(chunks,
            [new(101, 7, 0, record.Length), new(102, 7, rootAt, root.Length), new(102, 8, otherRootAt, otherRoot.Length),
                new(103, 7, secondAt, second.Length)], 8);
        var narrower = new WideHeaderNarrower(8, null);
        var alone = narrower.Framed(source)!;
        var placed = new Dictionary<long, WideHeaderNarrower.Placed>();
        var narrowed = narrower.Stream(chunks, placed);

        var over = narrower.FramedOver(source, narrowed, placed)!;

        Assert.Equal(narrowed, over.Segments);
        Assert.Equal(4, over.IdWidth);
        Assert.Equal(alone.Items.Select(i => (i.Channel, i.Owner, i.Length)), over.Items.Select(i => (i.Channel, i.Owner, i.Length)));
        for (int i = 0; i < over.Items.Count; i++)
        {
            var (expected, expectedStart, _) = alone.Bytes(alone.Items[i]);
            var (data, start, copied) = over.Bytes(over.Items[i]);
            Assert.False(copied);
            Assert.Equal(expected.AsSpan(expectedStart, alone.Items[i].Length).ToArray(), data.AsSpan(start, over.Items[i].Length).ToArray());
        }
        // a record that is no block of the stream, or not the whole of one: the frame is left to a narrowing of its own
        Assert.Null(narrower.FramedOver(source with { Items = [.. source.Items, new(102, 9, rootAt + 3, root.Length)] }, narrowed, placed));
        Assert.Null(narrower.FramedOver(source with { Items = [new(102, 7, rootAt, root.Length - 1)] }, narrowed, placed));
        Assert.Null(narrower.FramedOver(source with { IdWidth = 4 }, narrowed, placed));
    }
}