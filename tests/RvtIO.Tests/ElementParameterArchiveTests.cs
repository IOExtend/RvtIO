using System.Reflection;
using RvtIO.Internal;
using RvtIO.Model;
using RvtIO.Parsing;
using Xunit;

namespace RvtIO.Tests;

public class ElementParameterArchiveTests
{
    [Fact]
    public void ScratchWriterMatchesBinaryWriterAcrossBufferAndIntegerBoundaries()
    {
        var actual = new ParameterArchiveWriter();
        using var stream = new MemoryStream();
        using var expected = new BinaryWriter(stream);
        var prefix = new byte[actual.Capacity - 1];
        expected.Write(prefix);
        actual.Write(prefix);
        foreach (int value in new[] { 0, 127, 128, 16383, 16384, 1 << 21, 1 << 28, int.MaxValue, -1, int.MinValue })
        {
            expected.Write7BitEncodedInt(value);
            actual.Write7BitEncodedInt(value);
            expected.Write(value);
            actual.Write(value);
        }
        expected.Write(true);
        actual.Write(true);
        expected.Write(false);
        actual.Write(false);
        expected.Write(long.MinValue);
        actual.Write(long.MinValue);
        expected.Write(-0.0);
        actual.Write(-0.0);
        var tail = new byte[actual.Capacity + 1];
        tail[^1] = 42;
        expected.Write(tail);
        actual.Write(tail);
        Assert.Equal(stream.ToArray(), actual.Written.ToArray());

        actual.Reset();
        Assert.Equal(prefix.Length + 1, actual.Capacity);
        actual.Write((byte)77);
        Assert.Throws<ArgumentOutOfRangeException>(() => actual.Reserve(-1));
        Assert.Throws<OverflowException>(() => actual.Reserve(int.MaxValue));
        Assert.Equal(new byte[] { 77 }, actual.Written.ToArray());
    }

    /// <summary>The second parameter does not match the template the first one made, so it is stored by its own row.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AValueMeasuredOnSolidsKeepsItsMark(bool measured)
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        static Parameter Volume(double value, bool measured) => new()
        {
            Id = -1012806, StorageType = StorageType.Double, Value = value, IsReadOnly = true, IsMeasuredOnSolids = measured,
        };

        var other = new Element { Parameters = [Volume(5, !measured)] };
        var element = new Element { Parameters = [Volume(9, measured)] };
        archive.Archive(other);
        archive.Archive(element);

        var restored = Assert.Single(element.ReadParameters);
        Assert.Equal((9.0, StorageType.Double, measured), ((double)restored.Value!, restored.StorageType, restored.IsMeasuredOnSolids));
        Assert.Equal(!measured, Assert.Single(other.ReadParameters).IsMeasuredOnSolids);
    }

    [Fact]
    public void RepeatedBuiltInsUseShortReferencesAndRestoreIndependentParameters()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var definition = new Parameter.DefinitionData(-1, "Label", "LABEL");
        Parameter Make() => new(definition)
        {
            Id = -1, StorageType = StorageType.String, Value = "", IsReadOnly = true, HasNoRevitValue = true,
        };
        var first = new Element { Parameters = Enumerable.Range(0, 100).Select(_ => Make()).ToList() };
        var second = new Element { Parameters = [Make()] };
        var original = first.Parameters[0];
        archive.Archive(first);
        Assert.Equal(256, scratch.Length);
        archive.Archive(second);
        original.Definition.Name = "Changed after archiving";
        original.Value = "changed";

        var edit = first.Parameters[0];
        Assert.Equal("Label", edit.Definition.Name);
        Assert.Equal("", edit.Value);
        Assert.True(edit.IsReadOnly);
        Assert.True(edit.HasNoRevitValue);
        edit.Definition.Name = "Local";
        edit.Value = "edited";
        Assert.Equal("Label", first.Parameters[1].Definition.Name);
        Assert.Equal("", first.Parameters[1].Value);
        archive.Archive(first);
        Assert.Equal("Label", second.ReadParameters[0].DefinitionName);
        Assert.Equal("", second.ReadParameters[0].Value);
        Assert.Equal("Local", first.ReadParameters[0].DefinitionName);
        Assert.Equal("edited", first.ReadParameters[0].Value);
        Assert.False(first.ReadParameters[0].HasNoRevitValue);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ArchiveKeepsNativeValueProvenanceInBothEncodings(bool template)
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        Parameter Make() => template
            ? new Parameter(new Parameter.DefinitionData(-20, "Label", "LABEL"))
            {
                Id = -20, StorageType = StorageType.Integer, Value = 1, FromNativeFields = true,
                EqualsNativeFields = true, ReplacesNativeFields = true,
            }
            : new Parameter
            {
                Id = 20, StorageType = StorageType.Integer, Value = 1, FromNativeFields = true,
                EqualsNativeFields = true, ReplacesNativeFields = true, Definition = new Definition { Id = 20, Name = "Label" },
            };
        var element = new Element { Parameters = [Make()] };
        archive.Archive(element);

        var restored = Assert.Single(element.ReadParameters);
        Assert.True(restored.FromNativeFields);
        Assert.True(restored.EqualsNativeFields);
        Assert.True(restored.ReplacesNativeFields);
    }

    [Fact]
    public void BuiltInReferencesRespectExactValuesFlagsDefinitionsAndSlotCollisions()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var definition = new Parameter.DefinitionData(-32768, "A");
        Parameter Number(object value) => new(definition) { Id = definition.Id, StorageType = StorageType.Double, Value = value };
        var flagged = Number(0.0);
        flagged.FromNativeFields = flagged.HasNoRevitValue = flagged.IsApproximate = true;
        var units = Number(0.0);
        units.UnitSymbol = "mm";
        var collision = new Parameter.DefinitionData(-65536, "B");
        var other = new Parameter.DefinitionData(definition.Id, "Other");
        var element = new Element
        {
            Parameters =
            [
                Number(0.0), Number(-0.0), Number(0), flagged, units,
                new(collision) { Id = collision.Id, Value = false },
                new(other) { Id = definition.Id, StorageType = StorageType.Double, Value = 0.0 },
                Number(0.0), new() { Id = 9, Value = "tail" },
            ],
        };
        archive.Archive(element);
        var missing = new HashSet<int> { 9, 10 };
        element.RemovePresentPositiveParameterIds(missing);
        Assert.Equal(new[] { 10 }, missing);
        var restored = element.ReadParameters;
        Assert.Equal(0L, BitConverter.DoubleToInt64Bits((double)restored[0].Value!));
        Assert.Equal(long.MinValue, BitConverter.DoubleToInt64Bits((double)restored[1].Value!));
        Assert.IsType<int>(restored[2].Value);
        Assert.True(restored[3].IsApproximate && restored[3].HasNoRevitValue && restored[3].FromNativeFields);
        Assert.Equal("mm", restored[4].UnitSymbol);
        Assert.Equal(collision.Id, restored[5].Id);
        Assert.Equal(false, restored[5].Value);
        Assert.Equal("Other", restored[6].DefinitionName);
        Assert.Equal("A", restored[7].DefinitionName);
        Assert.Equal("tail", restored[8].Value);
        Assert.True(ElementParameterArchive.TryDeferDisplayUnits(element, Parameter.ZeroReferenceKinds.None,
            _ => new Parameter.Metadata(Symbol: "cm")));
        Assert.Equal("cm", element.ReadParameters[0].UnitSymbol);
        Assert.Equal("cm", element.ReadParameters[7].UnitSymbol);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void AnArchivedParameterKeepsWhetherItsValueIsTheOneOfTheFile(bool equals, bool replaces)
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        // Metadata keeps a built-in out of the short references, which hold every mark.
        Parameter Make(int id) => new()
        {
            Id = id, StorageType = StorageType.Double, Value = 1.5, UnitSymbol = "mm",
            EqualsNativeFields = equals, ReplacesNativeFields = replaces,
        };
        var element = new Element { Parameters = [Make(-1001105), Make(12), new() { Id = 13, Value = "tail" }] };
        archive.Archive(element);

        var missing = new HashSet<int> { 12, 13, 14 };
        element.RemovePresentPositiveParameterIds(missing);
        Assert.Equal([14], missing);
        foreach (var restored in element.ReadParameters.Take(2))
        {
            Assert.Equal(1.5, restored.Value);
            Assert.Equal("mm", restored.UnitSymbol);
            Assert.False(restored.FromNativeFields);
            Assert.Equal(equals, restored.EqualsNativeFields);
            Assert.Equal(replaces, restored.ReplacesNativeFields);
        }
        Assert.Equal("tail", element.ReadParameters[2].Value);
    }

    [Fact]
    public void AnUnassignedBuiltInReferenceFailsBothArchiveReaders()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var definition = new Parameter.DefinitionData(-1, "A");
        var element = new Element { Parameters = [new(definition) { Id = -1, Value = true }] };
        archive.Archive(element);
        scratch.GetBuffer()[1] ^= 1;
        Assert.Throws<InvalidDataException>(() => element.ReadParameters[0]);
        Assert.Throws<InvalidDataException>(() => element.RemovePresentPositiveParameterIds([1]));
    }

    [Fact]
    public void ArchiveSharesImmutableMetadataAndPreservesInlineMetadataAndEdits()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var shared = new Parameter.Metadata("forge\ud800", Guid.Empty, 4_294_967_311, "length", "mm", -0.0);
        var inline = shared with { ForgeId = new string('x', 600) };
        var element = new Element
        {
            Parameters = [WithMetadata(20, shared), WithMetadata(21, shared), WithMetadata(22, inline)],
        };
        archive.Archive(element);

        var missing = new HashSet<int> { 22, 99 };
        element.RemovePresentPositiveParameterIds(missing);
        Assert.Equal(new[] { 99 }, missing);
        var restored = element.ReadParameters;
        Assert.Same(shared, restored[0].SupplementalMetadata);
        Assert.Same(shared, restored[1].SupplementalMetadata);
        Assert.Equal(inline, restored[2].SupplementalMetadata);
        Assert.NotSame(inline, restored[2].SupplementalMetadata);
        Assert.Equal(BitConverter.DoubleToInt64Bits(-0.0), BitConverter.DoubleToInt64Bits(restored[2].ConversionFactor!.Value));
        Assert.Equal(4_294_967_311, restored[2].AsElementId64());

        element.Parameters[0].UnitSymbol = "cm";
        archive.Archive(element);
        Assert.Equal("cm", element.ReadParameters[0].UnitSymbol);
        Assert.Same(shared, element.ReadParameters[1].SupplementalMetadata);
        Assert.Equal(inline, element.ReadParameters[2].SupplementalMetadata);

        static Parameter WithMetadata(int id, Parameter.Metadata metadata)
        {
            var parameter = new Parameter { Id = id, StorageType = StorageType.ElementId, Value = 14 };
            parameter.RestoreSupplementalMetadata(metadata);
            return parameter;
        }
    }

    [Fact]
    public void FinalizingUnitsDoesNotReadOrRewriteArchivedListsAndMatchesResidentValues()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var state = new ParsingState { ArchiveSceneParameters = archive.Archive };
        state.ForgeParamSpecs["custom"] = "autodesk.spec.aec:area-2.0.0";
        var first = Numbers();
        var second = Numbers();
        var resident = Numbers();
        archive.Archive(first);
        archive.Archive(second);
        Assert.Null(first.ReadParameters[0].UnitSymbol); // already in the decode cache
        var before = (scratch.Reads, scratch.Writes);

        RvtFileReader.FinalizeParameterValues(new RevitFileInfo { Elements = [first, second] }, state);
        Assert.Equal(before, (scratch.Reads, scratch.Writes));
        RvtFileReader.FinalizeParameterValues(new RevitFileInfo { Elements = [resident] },
            new ParsingState { ForgeParamSpecs = state.ForgeParamSpecs });

        Assert.Equal("mm", first.ReadParameters[0].UnitSymbol);
        Assert.Equal("autodesk.spec.aec:area-2.0.0", first.ReadParameters[1].SpecType);
        Assert.Equal(Guid.Empty, first.ReadParameters[1].Guid);
        foreach (var element in new[] { second, first })
            Assert.Equal(resident.ReadParameters.Select(p => (p.Value, p.SupplementalMetadata)),
                element.ReadParameters.Select(p => (p.Value, p.SupplementalMetadata)));

        static Element Numbers() => new()
        {
            Id = 1,
            Parameters =
            [
                new() { Id = 1, StorageType = StorageType.Double, Value = 1.5, Definition = new Definition { Name = "WIDTH" } },
                new() { Id = 2, StorageType = StorageType.Double, Value = 2.5, Definition = new Definition { Name = "WIDTH" },
                    ForgeId = "custom", Guid = Guid.Empty, UnitSymbol = "old" },
                new() { Id = 3, StorageType = StorageType.Integer, Value = 4, Definition = new Definition { Name = "WIDTH" } },
                new() { Id = 4, StorageType = StorageType.Double, Value = null, UnitSymbol = "keep" },
            ],
        };
    }

    [Fact]
    public void EditingUnitsBackToTheOriginalBytesClearsTheDeferredChange()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var parameter = new Parameter { StorageType = StorageType.Double, Value = 1.5, UnitSymbol = "ft",
            Definition = new Definition { Name = "WIDTH" } };
        var original = parameter.SupplementalMetadata!;
        var element = new Element { Parameters = [parameter] };
        archive.Archive(element);
        RvtFileReader.FinalizeParameterValues(new RevitFileInfo { Elements = [element] },
            new ParsingState { ArchiveSceneParameters = archive.Archive });
        Assert.Equal("mm", element.ReadParameters[0].UnitSymbol);
        element.Parameters[0].RestoreSupplementalMetadata(original);
        archive.Archive(element);
        Assert.Equal(original, element.ReadParameters[0].SupplementalMetadata);
    }

    [Fact]
    public void UnitsAndOwnerDependentZeroReferencesAreFinalizedTogether()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var state = new ParsingState { ArchiveSceneParameters = archive.Archive };
        state.NativeRootClassNames[0] = "ProjectPhase";
        var element = new Element
        {
            Id = 1,
            Parameters =
            [
                new() { Id = (int)BuiltIns.BuiltInParameter.PHASE_CREATED, StorageType = StorageType.ElementId, Value = 0 },
                new() { Id = 99, StorageType = StorageType.ElementId, Value = 0, HasResolvedZeroElementId = true },
                new() { Id = 1, StorageType = StorageType.Double, Value = 1.5, Definition = new Definition { Name = "WIDTH" } },
            ],
        };
        archive.Archive(element);
        RvtFileReader.FinalizeParameterValues(new RevitFileInfo { Elements = [element] }, state);
        Assert.True(element.ReadParameters[0].HasResolvedZeroElementId);
        Assert.False(element.ReadParameters[1].HasResolvedZeroElementId);
        Assert.Equal("mm", element.ReadParameters[2].UnitSymbol);
    }

    [Fact]
    public void ArchivedIdScanSkipsValuesDefinitionsAndMetadataInRecordOrder()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var element = new Element
        {
            Parameters =
            [
                new() { Id = -20 },
                new() { Id = 20, Value = 7 },
                new()
                {
                    Id = 21, Value = new string('v', 600), Definition = new Definition { Id = 21, Name = new string('n', 600) },
                    Guid = Guid.Empty, ForgeId = "autodesk.spec.string", SpecType = "test", UnitSymbol = "m",
                    ConversionFactor = 0.3048, NativeElementId = 9,
                },
                new() { Id = 22, Value = 1.5, Definition = new Definition { Id = 22, Name = "Cached" } },
                new() { Id = 22, Value = true, Definition = new Definition { Id = 22, Name = "Cached" } },
                new() { Id = 23, Value = "Shared" },
                new(new Parameter.DefinitionData(-30, "Template")) { Id = -30, Value = -1 },
                new() { Id = -20, Value = 2 },
            ],
        };
        archive.Archive(element);

        var missing = new HashSet<int> { -20, 20, 21, 22, 23, 24 };
        element.RemovePresentPositiveParameterIds(missing);

        Assert.Equal(new[] { -20, 24 }, missing.Order());
        Assert.Equal(1, scratch.Reads);

        Assert.True(element.TryAppendArchivedWorkset(5));
        var positions = new Dictionary<int, int>();
        var archived = Assert.IsAssignableFrom<Element.IArchivedParameters>(element.ReadParameters);
        Assert.True(archived.TryIndexBuiltIns(positions));
        Assert.Equal(3, positions.Count);
        Assert.Equal(0, positions[-20]);
        Assert.Equal(6, positions[-30]);
        Assert.Equal(8, positions[-1002053]);
    }

    [Fact]
    public void NativeMetadataLeavesArchivedParametersUnread()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var state = new ParsingState { ArchiveSceneParameters = archive.Archive };
        var element = new Element { Id = 10, Parameters = [new() { Id = 20, Value = "Keep" }] };
        var native = state.NativeParams[10] = new TfBlockDeserializer.NativeParams();
        native.Fields["3471:m_bIsLocationless"] = 1;
        native.Fields["1286:m_idRoom"] = 71;
        archive.Archive(element);
        var stored = element.ReadParameters;
        int writes = scratch.Writes;

        ElementBuilder.ApplyNativeParams(new RevitFileInfo { Elements = [element] }, state,
            deferZeroElementIds: true, sceneOnly: true);

        Assert.True(element.SerializedRoomIsLocationless);
        Assert.Equal(71, element.SerializedRoomId);
        Assert.Same(stored, element.ReadParameters);
        Assert.Equal(0, scratch.Reads);
        Assert.Equal(writes, scratch.Writes);
        Assert.Equal("Keep", Assert.Single(element.ReadParameters).Value);

        element.Parameters[0].Value = "Edited";
        ElementBuilder.ApplyNativeParams(new RevitFileInfo { Elements = [element] }, state,
            deferZeroElementIds: true, sceneOnly: true);
        Assert.IsAssignableFrom<Element.IArchivedParameters>(element.ReadParameters);
        Assert.Equal("Edited", Assert.Single(element.ReadParameters).Value);
    }

    [Fact]
    public void NativeParameterIndexesBelongToTheCurrentElementAfterMetadataOnlyRecords()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var state = new ParsingState { ArchiveSceneParameters = archive.Archive };
        const int phase = -1012100, named = 100001;
        var first = new Element
        {
            Id = 1, Parameters =
            [
                new() { Id = phase, StorageType = StorageType.ElementId, Value = 28 },
                new() { Id = named, StorageType = StorageType.Integer, Value = 8 },
            ],
        };
        var metadata = new Element { Id = 2, Parameters = [new() { Id = 41, Value = 17 }] };
        var absent = new Element { Id = 3, Parameters = [new() { Id = 42, Value = 19 }] };
        var unset = new Element { Id = 4, Parameters = [new() { Id = phase, StorageType = StorageType.ElementId }] };
        var duplicate = new Element
        {
            Id = 5, Parameters =
            [
                new() { Id = named, StorageType = StorageType.Double, Value = 2.25 },
                new() { Id = named, StorageType = StorageType.Integer, Value = 4 },
            ],
        };
        var info = new RevitFileInfo { Elements = [first, metadata, absent, unset, duplicate] };
        foreach (var e in info.Elements)
        {
            archive.Archive(e);
            state.NativeParams[(uint)e.Id] = new TfBlockDeserializer.NativeParams();
        }
        state.NativeParams[1].Ints.Add((101, 1));
        state.NativeParams[2].Fields["1286:m_idRoom"] = 71;
        state.NativeParams[3].Fields["37:m_createdPhaseId"] = -1;
        state.NativeParams[4].Fields["37:m_createdPhaseId"] = -1;
        state.NativeParams[5].NamedParams.Add(new(named, null, 3.125, 0, 0, false, false));

        ElementBuilder.ApplyNativeParams(info, state, deferZeroElementIds: true, sceneOnly: true);

        Assert.Equal(28, first.ReadParameters[0].Value);
        Assert.Equal(8, first.ReadParameters[1].Value);
        Assert.Equal(17, Assert.Single(metadata.ReadParameters).Value);
        Assert.Equal(42, Assert.Single(absent.ReadParameters).Id);
        var updated = Assert.Single(unset.ReadParameters);
        Assert.Equal(-1, updated.Value);
        Assert.True(updated.FromNativeFields);
        Assert.True(updated.HasNoRevitValue);
        Assert.Equal(new object?[] { 3.125, 4 }, duplicate.ReadParameters.Select(p => p.Value));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EnrichmentWritesFamilyPlaceholdersAndDefaultsTogether(bool existing)
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var state = new ParsingState { ArchiveSceneParameters = archive.Archive };
        const int id = 100001;
        state.FamilyParamMaps[20] = new() { [1] = id, [2] = id };
        state.ForgeParamDefs[id] = ("autodesk.spec.bool", "Switch");
        state.ForgeParamSpecs["autodesk.spec.bool"] = "autodesk.spec.bool";
        var instance = new Element
        {
            Id = 10, CategoryId = -2000014, TypeId = 20,
            Parameters = [new() { Id = -20, StorageType = StorageType.Integer, Value = 1 }],
        };
        if (existing) instance.Parameters.Add(new() { Id = id, StorageType = StorageType.Integer, Value = 7 });
        var byId = new Dictionary<int, Element> { [10] = instance, [20] = new() { Id = 20 } };
        archive.Archive(instance);
        int writes = scratch.Writes;

        ElementBuilder.ApplyFamilyParameterRules(new RevitFileInfo { Elements = [instance] }, state, byId,
            enrichTypeLevels: true);

        Assert.Equal(1, scratch.Reads);
        Assert.Equal(writes + 1, scratch.Writes);
        var parameters = Assert.IsAssignableFrom<Element.IArchivedParameters>(instance.ReadParameters);
        var field = Assert.Single(parameters, p => p.Id == id);
        Assert.Equal("Switch", field.DefinitionName);
        if (existing) Assert.Equal(7, parameters[1].Value);
        else Assert.Equal(id, parameters[^1].Id);
        Assert.Contains(parameters, p => p.Id == -1001205);
    }

    [Fact]
    public void CommonTypeDefaultsKeepWarmReadsAndWorksetTailsInOrder()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var state = new ParsingState { ArchiveSceneParameters = archive.Archive };
        const int description = -1010103, cost = -1001205;
        // Occupy the template slot with a different value before encoding the first defaults.
        archive.Archive(new Element { Parameters = [new() { Id = description, StorageType = StorageType.String, Value = "Stored" }] });
        foreach (var (existing, workset) in new[] { (0, false), (cost, false), (description, true), (0, true), (0, false) })
        {
            var resident = Make();
            var stored = Make();
            var info = new RevitFileInfo { Elements = [stored] };
            archive.Archive(stored);
            if (workset)
            {
                resident.Parameters.Add(ElementBuilder.WorksetParameter(7));
                Assert.True(stored.TryAppendArchivedWorkset(7));
            }
            ElementBuilder.EnrichTypeLevelBips(new RevitFileInfo { Elements = [resident] }, new ParsingState(), new());
            int previous = stored.ReadParameters.ToArray().Length;
            int writes = scratch.Writes;
            ElementBuilder.EnrichTypeLevelBips(info, state, new());
            if (!workset) Assert.Equal(writes, scratch.Writes);
            var list = Assert.IsAssignableFrom<Element.IArchivedParameters>(stored.ReadParameters);
            Assert.True(list.Count > previous);
            Assert.Equal(resident.ReadParameters.Select(Fields), list.Select(Fields));
            var positions = new Dictionary<int, int>();
            Assert.True(list.TryIndexBuiltIns(positions));
            foreach (var (id, index) in positions) Assert.Equal(id, list[index].Id);
            Assert.Equal(list.Count, positions.Count);
            Assert.True(list.NeedsValueFinalization);

            // No duplicate defaults on a second pass. A later edit may re-encode the list.
            ElementBuilder.EnrichTypeLevelBips(info, state, new());
            Assert.Equal(resident.ReadParameters.Select(Fields), stored.ReadParameters.Select(Fields));
            if (!workset)
            {
                Assert.True(stored.TryAppendArchivedWorkset(8));
                resident.Parameters.Add(ElementBuilder.WorksetParameter(8));
                Assert.Equal(resident.ReadParameters.Select(Fields), stored.ReadParameters.Select(Fields));
            }
            stored.Parameters.Single(p => p.Id == description).Value = "Changed";
            archive.Archive(stored);
            Assert.Equal("Changed", stored.ReadParameters.Single(p => p.Id == description).Value);

            Element Make()
            {
                var e = new Element
                {
                    Id = 10, CategoryId = -2000014,
                    Parameters =
                    [
                        new() { Id = -1001352, StorageType = StorageType.ElementId, Value = -1 },
                        new() { Id = -1012100, StorageType = StorageType.ElementId, Value = -1 },
                        new() { Id = -1002108, StorageType = StorageType.ElementId, Value = -1 },
                        new() { Id = -1001370, StorageType = StorageType.Integer, Value = 0 },
                        new() { Id = -1154647, StorageType = StorageType.Double, Value = 0.0 },
                    ],
                };
                if (existing == cost) e.Parameters.Add(new() { Id = cost, StorageType = StorageType.Double, Value = 1.5 });
                if (existing == description) e.Parameters.Add(new() { Id = description, StorageType = StorageType.String, Value = "From file" });
                return e;
            }
        }

        static object Fields(Parameter p) => (p.Id, p.StorageType, p.Value, p.DefinitionName, p.HasNoRevitValue, p.IsReadOnly);
    }

    [Fact]
    public void DefinitionsOfALargeModelStaySharedAcrossLists()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        const int count = 8_192;
        var many = new Element { Parameters = Enumerable.Range(1, count).Select(Defined).ToList() };
        var first = new Element { Parameters = [Defined(count)] };
        var second = new Element { Parameters = [Defined(count)] };
        archive.Archive(many);
        archive.Archive(first);
        archive.Archive(second);

        var fromFirst = first.ReadParameters[0];
        var fromSecond = second.ReadParameters[0];
        Assert.Equal<(int, string?, string?)?>((count, $"Name {count}", "BUILT_IN"), fromFirst.DefinitionFields);
        Assert.Equal(count, fromFirst.Value);
        Assert.Same(fromFirst.DefinitionName, fromSecond.DefinitionName);
        Assert.Equal(Enumerable.Range(1, count).Select(id => $"Name {id}"),
            many.ReadParameters.Select(parameter => parameter.DefinitionName));

        static Parameter Defined(int id) =>
            new() { Id = id, Value = id, Definition = new Definition { Id = id, Name = $"Name {id}", BuiltInParameter = "BUILT_IN" } };
    }

    [Fact]
    public void ParametersOfAnArchivedListAreCopiedInOneStep()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var element = new Element { Parameters = Enumerable.Range(1, 5).Select(id => new Parameter { Id = id, Value = id }).ToList() };
        archive.Archive(element);
        var archived = element.ReadParameters;

        var parameters = element.Parameters;

        // A list grown one parameter at a time would have room for eight.
        Assert.Equal(5, parameters.Capacity);
        Assert.Equal(Enumerable.Range(1, 5), parameters.Select(parameter => parameter.Id));
        Assert.Same(archived[0], parameters[0]);
        parameters.Add(new Parameter { Id = 6 });
        Assert.Equal(5, archived.Count);
        Assert.Same(parameters, element.Parameters);
        Assert.Equal(1, scratch.Reads);
    }

    [Fact]
    public void FamilyLevelEditsSurviveCacheEvictionAndCanBeUndoneBySavingOriginalValues()
    {
        using var scratch = new MemoryStream();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var definition = new Parameter.DefinitionData(-1001352, "FAMILY_LEVEL_PARAM");
        Element Instance() => new()
        {
            Parameters =
            [
                new(definition) { Id = -1001352, StorageType = StorageType.ElementId, Value = -1,
                    HasNoRevitValue = true, IsReadOnly = true, IsApproximate = true },
                new(definition) { Id = -1001352, StorageType = StorageType.ElementId, Value = 27 },
                new() { Id = -1012100, StorageType = StorageType.ElementId, Value = 12 },
            ],
        };
        var first = Instance();
        var other = Instance();
        archive.Archive(first);
        archive.Archive(other);
        Assert.True(first.TryAppendArchivedWorkset(5));
        var list = Assert.IsAssignableFrom<Element.IArchivedParameters>(first.ReadParameters);
        var warm = list[0];
        Assert.Equal(-1, list.EditableFamilyLevel);
        Assert.Throws<ArgumentOutOfRangeException>(() => list.ReplaceFamilyLevel(0));
        list.ReplaceFamilyLevel(17);
        Assert.Equal(17, warm.Value);
        Assert.False(warm.HasNoRevitValue);
        Assert.True(warm.IsReadOnly);
        Assert.True(warm.IsApproximate);
        Assert.True(first.TryReplaceArchivedPhase(created: true, 9));
        Assert.Equal(-1, other.ReadParameters[0].Value);
        Assert.Equal(new object?[] { 17, 27, 9, 5 }, list.Select(p => p.Value));

        var plain = Instance();
        archive.Archive(plain);
        var archived = Assert.IsAssignableFrom<Element.IArchivedParameters>(plain.ReadParameters);
        archived.ReplaceFamilyLevel(42);
        var restored = plain.Parameters[0];
        Assert.Equal(42, restored.Value);
        restored.Value = -1;
        restored.HasNoRevitValue = true;
        archive.Archive(plain);
        Assert.Equal(-1, plain.ReadParameters[0].Value);
        Assert.True(plain.ReadParameters[0].HasNoRevitValue);
    }

    [Theory]
    [InlineData(0, "FAMILY_LEVEL_PARAM", null)]
    [InlineData(-1, "Other", null)]
    [InlineData(-1, "FAMILY_LEVEL_PARAM", "custom")]
    public void IneligibleLevelCannotBeReplacedViaLaterDuplicate(int value, string name, string? forgeId)
    {
        using var scratch = new MemoryStream();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var element = new Element
        {
            Parameters =
            [
                new(new Parameter.DefinitionData(-1001352, name)) { Id = -1001352, StorageType = StorageType.ElementId,
                    Value = value, ForgeId = forgeId },
                new(new Parameter.DefinitionData(-1001352, "FAMILY_LEVEL_PARAM")) { Id = -1001352,
                    StorageType = StorageType.ElementId, Value = -1 },
            ],
        };
        archive.Archive(element);
        var list = Assert.IsAssignableFrom<Element.IArchivedParameters>(element.ReadParameters);
        Assert.Null(list.EditableFamilyLevel);
        Assert.Throws<InvalidOperationException>(() => list.ReplaceFamilyLevel(42));
        Assert.Equal(new object?[] { value, -1 }, list.Select(p => p.Value));
    }

    [Fact]
    public void ListsWithEqualSummariesShareOneInstanceUntilOneIsEdited()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var first = TypedElement(1001);
        var second = TypedElement(1001);
        var other = TypedElement(2002);
        archive.Archive(first);
        archive.Archive(second);
        archive.Archive(other);

        Assert.Same(FactsOf(first), FactsOf(second));
        Assert.NotSame(FactsOf(first), FactsOf(other));
        Assert.Equal(2, UsersOf(FactsOf(first)));
        Assert.Equal(1, UsersOf(FactsOf(other)));
        Assert.Equal(2, SharedFactsCount(archive));

        Assert.True(first.TryReplaceArchivedPhase(created: true, 7));

        Assert.NotSame(FactsOf(first), FactsOf(second));
        Assert.Equal(7, first.FirstPositiveCreatedPhase);
        Assert.Equal(12, second.FirstPositiveCreatedPhase);
        Assert.Equal(7, ArchivedCreatedPhase(first));
        Assert.Equal(12, ArchivedCreatedPhase(second));
        Assert.Equal(1, UsersOf(FactsOf(second)));
        Assert.Equal(3, SharedFactsCount(archive));

        // A second edit takes another summary and gives up the one nobody holds any more, so the table does not grow.
        Assert.True(first.TryReplaceArchivedPhase(created: true, 9));
        Assert.Equal(1, UsersOf(FactsOf(first)));
        Assert.Equal(9, ArchivedCreatedPhase(first));
        Assert.Equal(12, ArchivedCreatedPhase(second));
        Assert.Equal(3, SharedFactsCount(archive));

        static Element TypedElement(int type) => new()
        {
            Parameters =
            [
                new() { Id = -1012100, StorageType = StorageType.ElementId, Value = 12 },
                new() { Id = -1002050, StorageType = StorageType.ElementId, Value = type },
            ],
        };
    }

    [Fact]
    public void AppendedParametersChangeOnlyTheSummaryOfTheirOwnList()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var first = new Element { Parameters = [new() { Id = 20, StorageType = StorageType.Integer, Value = 1 }] };
        var second = new Element { Parameters = [new() { Id = 20, StorageType = StorageType.Integer, Value = 1 }] };
        archive.Archive(first);
        archive.Archive(second);
        Assert.Same(FactsOf(first), FactsOf(second));

        Assert.True(first.TryAppendArchivedWorkset(5));

        Assert.NotSame(FactsOf(first), FactsOf(second));
        Assert.Equal(5, first.ArchivedWorkset!.Value.Value);
        Assert.Equal(-1, second.ArchivedWorkset!.Value.Index);
        Assert.Null(second.ArchivedWorkset!.Value.Value);
        Assert.Equal(2, first.ReadParameters.Count);
        Assert.Single(second.ReadParameters);
    }

    [Fact]
    public void AppendingMainModelAndWorksetSharesTheSameFactsAsArchivingTheCompleteList()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        static Parameter MainOption() => new() { Id = -1013201, StorageType = StorageType.ElementId, Value = -1 };
        var complete = new Element { Parameters =
            [MainOption(), ElementBuilder.MainModelDesignOptionName(), ElementBuilder.WorksetParameter(0)] };
        var appended = new Element { Parameters = [MainOption()] };
        archive.Archive(complete);
        archive.Archive(appended);

        Assert.True(appended.TryApplyArchivedMainModelDesignOptionName());
        Assert.True(appended.TryApplyArchivedMainModelDesignOptionName());
        Assert.True(appended.TryAppendArchivedWorkset(0));

        Assert.Same(FactsOf(complete), FactsOf(appended));
        Assert.Equal(2, UsersOf(FactsOf(complete)));
        Assert.Equal(1, SharedFactsCount(archive));
        Assert.Equal(new Element.WorksetParameter(2, 0, true), appended.ArchivedWorkset!.Value);
        Assert.Equal(0, scratch.Reads);
        Assert.Equal(complete.ReadParameters.Select(p => (p.Id, p.StorageType, p.Value)),
            appended.ReadParameters.Select(p => (p.Id, p.StorageType, p.Value)));
    }

    [Fact]
    public void MissingAndZeroProductValuesKeepSeparateFactsAcrossEdits()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        Element Make(int? value)
        {
            var element = new Element { Parameters =
                [new() { Id = (int)Element.ProductParameter.ExportToIfc, StorageType = StorageType.Integer, Value = value }] };
            archive.Archive(element);
            return element;
        }

        var missing = Make(null);
        var zero = Make(0);
        Assert.NotSame(FactsOf(missing), FactsOf(zero));
        Assert.Equal(2, SharedFactsCount(archive));

        Assert.True(zero.TryAppendArchivedWorkset(5));
        Assert.Same(FactsOf(missing), FactsOf(Make(null)));
        Assert.NotSame(FactsOf(zero), FactsOf(Make(0)));
        Assert.Equal(3, SharedFactsCount(archive));
        Assert.Null(missing.FirstProductParameterInteger(Element.ProductParameter.ExportToIfc));
        Assert.Equal(0, zero.FirstProductParameterInteger(Element.ProductParameter.ExportToIfc));
        Assert.Equal(0, scratch.Reads);
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData(0, null)]
    [InlineData(int.MinValue, int.MaxValue)]
    public void ArchiveKeysCompareEveryFieldIncludingMissingIntegers(int? value, int? other)
    {
        static void CheckEqual<T>(T first, T second) where T : struct
        {
            Assert.Equal(first, second);
            Assert.Equal(first.GetHashCode(), second.GetHashCode());
        }

        var product = new Element.ProductParameterValues(value, value, value);
        CheckEqual(product, new Element.ProductParameterValues(value, value, value));
        Assert.NotEqual(product, product with { PhaseCreated = other });
        Assert.NotEqual(product, product with { ExportToIfc = other });
        Assert.NotEqual(product, product with { ExportTypeToIfc = other });

        var phase = new Element.ArchivedPhaseParameter(2, value);
        CheckEqual(phase, new Element.ArchivedPhaseParameter(2, value));
        Assert.NotEqual(phase, phase with { Index = 3 });
        Assert.NotEqual(phase, phase with { ElementId = other });

        var workset = new Element.WorksetParameter(4, value, true);
        CheckEqual(workset, new Element.WorksetParameter(4, value, true));
        Assert.NotEqual(workset, workset with { Index = 5 });
        Assert.NotEqual(workset, workset with { Value = other });
        Assert.NotEqual(workset, workset with { HasStoredInteger = false });
    }

    [Fact]
    public void LevelElevationsOfDifferentSignKeepTheirOwnSummaries()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        int elevation = (int)RvtIO.BuiltIns.BuiltInParameter.LEVEL_ELEV;
        var positive = new Element { Parameters = [new() { Id = elevation, StorageType = StorageType.Double, Value = 0.0 }] };
        var negative = new Element { Parameters = [new() { Id = elevation, StorageType = StorageType.Double, Value = -0.0 }] };
        archive.Archive(positive);
        archive.Archive(negative);

        Assert.NotSame(FactsOf(positive), FactsOf(negative));
        Assert.Equal(0L, BitConverter.DoubleToInt64Bits(positive.ArchivedParameterNameFacts!.Value.FirstElevation!.Value));
        Assert.Equal(BitConverter.DoubleToInt64Bits(-0.0), BitConverter.DoubleToInt64Bits(negative.ArchivedParameterNameFacts!.Value.FirstElevation!.Value));
    }

    private static object FactsOf(Element element)
    {
        var list = typeof(Element).GetField("_storedParameters", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(element)!;
        return list.GetType().GetField("facts", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(list)!;
    }

    private static int UsersOf(object facts) => (int)facts.GetType().GetField("Users", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(facts)!;

    private static int SharedFactsCount(ElementParameterArchive archive)
    {
        var set = typeof(ElementParameterArchive).GetField("sharedFacts", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(archive)!;
        return (int)set.GetType().GetProperty("Count")!.GetValue(set)!;
    }

    private static int? ArchivedCreatedPhase(Element element)
    {
        Assert.True(element.TryGetArchivedPhases(out var created, out _));
        return created.ElementId;
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ForgeCoercionSkipsArchivedListsOnlyWhenTheRulesHaveNoCandidates(bool hasDefinitions)
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var element = new Element
        {
            Parameters =
            [
                new() { Id = -1002108, StorageType = StorageType.ElementId, Value = -1 },
                new() { Id = 20, ForgeId = "autodesk.spec.string", StorageType = StorageType.String, Value = "Assigned" },
                new() { Id = 25, StorageType = StorageType.ElementId, Value = -1 },
            ],
        };
        var state = new ParsingState { ArchiveSceneParameters = archive.Archive };
        if (hasDefinitions) state.ForgeParamDefs[25] = ("autodesk.spec.string", "Caption");
        archive.Archive(element);

        ElementBuilder.CoerceParamStorageByForge(new RevitFileInfo { Elements = [element] }, state);

        Assert.Equal(hasDefinitions ? 1 : 0, scratch.Reads);
        var parameter = element.ReadParameters[2];
        Assert.Equal(hasDefinitions ? "Caption" : null, parameter.DefinitionName);
        Assert.Equal(hasDefinitions ? StorageType.String : StorageType.ElementId, parameter.StorageType);
        Assert.Equal(hasDefinitions ? (object)"" : -1, parameter.Value);
        Assert.Equal(hasDefinitions, parameter.HasNoRevitValue);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ForgeCoercionConsidersStoredAndDeferredPhasePlaceholders(bool deferPhaseEdit)
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var element = new Element
        {
            Parameters =
            [
                new() { Id = -1012100, ForgeId = "autodesk.spec.string", StorageType = StorageType.ElementId, Value = deferPhaseEdit ? 12 : -1 },
            ],
        };
        archive.Archive(element);
        if (deferPhaseEdit) Assert.True(element.TryReplaceArchivedPhase(created: true, -1));

        ElementBuilder.CoerceParamStorageByForge(new RevitFileInfo { Elements = [element] }, null);

        var parameter = element.Parameters[0];
        Assert.Equal(StorageType.String, parameter.StorageType);
        Assert.Equal("", parameter.Value);
        Assert.True(parameter.HasNoRevitValue);
    }

    [Theory]
    [InlineData(1000, 2301, 2302, 2301)]
    [InlineData(1000, -1, 2302, 2302)]
    [InlineData(2400, 2301, 2302, 2400)]
    [InlineData(1000, 0, 1000, -1)]
    public void TypeVotingKeepsParameterOrderWithoutReadingScratch(int first, int family, int symbol, int expected)
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var element = new Element
        {
            Id = 2001,
            Parameters =
            [
                new() { Id = 12345, Value = 9900 },
                new() { Id = -1002050, Value = first },
                new() { Id = -1002052, Value = family },
                new() { Id = -1002000, Value = symbol },
            ],
        };
        var unresolved = new Element { Id = 2002, References = [2302, 2301, 2400] };
        var info = new RevitFileInfo { Elements = [element, unresolved] };
        Assert.Equal(expected, element.FirstTypeVote);
        archive.Archive(element);

        Assert.Equal(expected, element.FirstTypeVote);
        Assert.Equal(first, element.FirstBuiltInTypeParameterValue);
        ElementBuilder.ResolveTypeParams(info, info.Elements.ToDictionary(item => item.Id));

        Assert.Equal(0, scratch.Reads);
        Assert.Equal(expected, unresolved.FirstTypeVote);
    }

    [Theory]
    [InlineData(-1, -4, false, true)]
    [InlineData(-4, 3, false, true)]
    [InlineData(3, -1, false, false)]
    [InlineData(-1, -4, true, false)]
    public void MainModelNameUsesFirstOptionAndKeepsTheArchivedParameterOrder(
        int first, int second, bool hasName, bool addsName)
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var element = new Element
        {
            Parameters =
            [
                new() { Id = -1013201, StorageType = StorageType.ElementId, Value = first },
                new() { Id = -1013201, StorageType = StorageType.ElementId, Value = second },
                new() { Id = -1012100, StorageType = StorageType.ElementId, Value = 12 },
            ],
        };
        if (hasName)
            element.Parameters.Add(new() { Id = -1013200, StorageType = StorageType.String, Value = "Existing option" });
        var info = new RevitFileInfo { Elements = [element] };
        archive.Archive(element);
        int before = scratch.Writes;

        ElementBuilder.ApplyDerivedDesignOptionName(info, archive.Archive);
        ElementBuilder.ApplyDerivedDesignOptionName(info, archive.Archive);

        Assert.Equal(0, scratch.Reads);
        Assert.Equal(before, scratch.Writes);
        Assert.True(element.TryGetArchivedPhases(out var phase, out _));
        Assert.Equal(12, phase.ElementId);
        Assert.Equal(new object?[] { first, second, 12 }
                .Concat(hasName ? ["Existing option"] : addsName ? ["Main Model"] : []),
            element.ReadParameters.Select(parameter => parameter.Value));
    }

    [Fact]
    public void ProductTypeIdsUseParameterIdsAndSkipUnrelatedValuesWithoutReadingScratch()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var elements = new[]
        {
            new Element { Parameters =
            [
                new() { Id = -1002052, Value = 7 },
                new() { Id = -1002050, Value = 7 },
                new() { Id = -1002000, Value = 8 },
                new() { Id = 9, Definition = new Definition { Name = "ELEM_TYPE_PARAM" }, Value = 10 },
            ] },
            new Element { Parameters = [new() { Id = -1002052, Value = 11 }] },
            new Element { Parameters = [new() { Id = -1002050, Value = 12, HasNoRevitValue = true }] },
            new Element { Parameters = [new() { Id = -1002050, Value = -1 }, new() { Id = -1002052, Value = 0 }] },
            new Element { Parameters = [new() { Id = -1002050, Value = "13" }, new() { Id = -1002052, Value = 14.0 }] },
        };
        foreach (var element in elements) archive.Archive(element);

        Assert.Equal(new[] { 7, 11, 12 }, ProductRules.TypeElementIds(elements).Order());
        Assert.Equal(0, scratch.Reads);
    }

    [Fact]
    public void ProductTypeIdsIncludeLaterPositiveValuesAndFollowEdits()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var element = new Element
        {
            Parameters =
            [
                new() { Id = -1002050, Value = null },
                new() { Id = -1002052, Value = 0 },
                new() { Id = -1002052, Value = 21 },
                new() { Id = -1002050, Value = 22 },
                new() { Id = -1002050, Value = 23 },
                new() { Id = -1002052, Value = 21 },
                new() { Id = -1002052, Value = int.MaxValue },
            ],
        };
        archive.Archive(element);
        Assert.Equal(new[] { 21, 22, 23, int.MaxValue }, ProductRules.TypeElementIds([element]).Order());

        element.Parameters.Clear();
        element.Parameters.Add(new() { Id = -1002050, Value = 24 });
        Assert.Equal(24, Assert.Single(ProductRules.TypeElementIds([element])));
        archive.Archive(element);
        int reads = scratch.Reads;
        Assert.Equal(24, Assert.Single(ProductRules.TypeElementIds([element])));
        Assert.Equal(reads, scratch.Reads);
    }

    [Fact]
    public void DocumentKeepsPresentAndAbsentNamedParametersWithoutReadingScratch()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var first = new Element
        {
            Id = 1, CategoryId = -2000011,
            Parameters =
            [
                Named(1, "ELEM_CATEGORY_PARAM", null),
                Named(2, "ELEM_TYPE_PARAM", 37),
                Named(3, "SYMBOL_ID_PARAM", 0),
                Named(4, "ELEM_FAMILY_PARAM", ""),
            ],
        };
        var second = new Element { Id = 2, Parameters = [Named(-1002050, "ELEM_TYPE_PARAM", 38)] };
        archive.Archive(first);
        archive.Archive(second);
        int writes = scratch.Writes;

        var document = OpenArchived(new RevitFileInfo { Elements = [first, second] }, archive);
        Assert.Equal(37, document.GetElement(1)!.FamilyTypeId);
        Assert.Equal(38, document.GetElement(2)!.FamilyTypeId);
        Assert.Equal(0, scratch.Reads);
        Assert.Equal(writes, scratch.Writes);
        Assert.Equal(new object?[] { null, 37, 0, "" }, first.ReadParameters.Select(p => p.Value));
        Assert.Single(second.ReadParameters);
    }

    [Theory]
    [InlineData("ELEM_CATEGORY_PARAM")]
    [InlineData("elem_category_param")]
    public void DocumentRepairsOnlyTheFirstEmptyMatchByExactDefinitionName(string categoryName)
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var element = new Element
        {
            Id = 1, CategoryId = -2000011,
            Parameters =
            [
                Named(-1140362, categoryName, -2000011),
                Named(1, "ELEM_TYPE_PARAM", 81),
                Named(-1002000, "other", null),
                Named(2, "SYMBOL_ID_PARAM", null),
                Named(3, "SYMBOL_ID_PARAM", 82),
                Named(4, "ELEM_FAMILY_PARAM", 83),
                Named(5, "ELEM_FAMILY_PARAM", null),
            ],
        };
        var info = new RevitFileInfo { Elements = [element] };
        var expected = RvtDocument.FromInfo(info).GetElement(1)!;
        archive.Archive(element);
        var actual = OpenArchived(info, archive).GetElement(1)!;

        Assert.Equal(Snapshot(expected), Snapshot(actual));
        Assert.Single(actual.GetParameters("ELEM_CATEGORY_PARAM"));
        Assert.Equal(81, actual.ReadParameters[3].Value);
        Assert.Equal(StorageType.ElementId, actual.ReadParameters[3].StorageType);
        Assert.Null(actual.ReadParameters[6].Value);

        static (int, string?, object?, StorageType)[] Snapshot(Element element) =>
            element.ReadParameters.Select(p => (p.Id, p.DefinitionName, p.Value, p.StorageType)).ToArray();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RepeatedLevelLabelsReadEachLevelOnceIncludingAnEmptyFirstName(bool workPlane)
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var names = Lookup.RevitSystemFamilyNames.ForTests(new Dictionary<Lookup.SystemFamilyKind, string>(),
            texts: new Dictionary<Lookup.RevitUiText, string> { [Lookup.RevitUiText.LevelFamily] = "Level" });
        var first = new Element { Id = 1, IsNativeLevel = true, Parameters = [Named(-1007101, "LEVEL_NAME", "Ground")] };
        var second = new Element
        {
            Id = 2, IsNativeLevel = true,
            Parameters = [Named(-1007101, "LEVEL_NAME", ""), Named(-1007101, "LEVEL_NAME", "Ignored")],
        };
        archive.Archive(first);
        archive.Archive(second);
        var info = new RevitFileInfo
        {
            Elements = [first, second, new Element { Id = 11, SketchPlaneDatumId = 1 }, new Element { Id = 12, SketchPlaneDatumId = 2 }],
        };
        foreach (int level in new[] { 1, 2, 1, 2 })
            info.Elements.Add(new Element
            {
                Id = 20 + info.Elements.Count, NativeMasterSymbolId = 7, SerializedHostId = -1, AssocSketchPlaneId = 10 + level,
                Parameters = [Named(-1001352, "FAMILY_LEVEL_PARAM", level), Named(-1001363, "INSTANCE_FREE_HOST_PARAM", "old")],
            });

        if (workPlane) ElementBuilder.ApplyWorkPlaneLabels(info, names, archiveParameters: archive.Archive);
        else ElementBuilder.ApplyHostLabels(info, names, null, archiveParameters: archive.Archive);

        Assert.Equal(2, scratch.Reads);
        int id = workPlane ? -1001380 : -1001363;
        foreach (var instance in info.Elements.Skip(4))
        {
            if (instance.AssocSketchPlaneId == 11)
                Assert.Equal("Level : Ground", Assert.Single(instance.ReadParameters, p => p.Id == id).Value);
            else
                Assert.DoesNotContain(instance.ReadParameters, p => p.Id == id);
        }
    }

    [Fact]
    public void RepeatedFaceHostsReadThePanelAndItsTypeOnce()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var names = Lookup.RevitSystemFamilyNames.ForTests(new Dictionary<Lookup.SystemFamilyKind, string>());
        var type = new Element
        {
            Id = 1, Parameters = [Named(-1002001, "SYMBOL_NAME_PARAM", "Type"), Named(-1002002, "SYMBOL_FAMILY_NAME_PARAM", "Panel")],
        };
        var panel = new Element { Id = 2, TypeId = 1, Parameters = [Named(-1140078, "RBS_ELEC_PANEL_NAME", "LP")] };
        archive.Archive(type);
        archive.Archive(panel);
        static Element Instance(int id) => new()
        {
            Id = id, SerializedHostId = 2,
            Parameters = [Named(-1001363, "INSTANCE_FREE_HOST_PARAM", "old"), Named(-1002108, "HOST_ID_PARAM", -1)],
        };
        var info = new RevitFileInfo { Elements = [type, panel, Instance(3), Instance(4)] };

        ElementBuilder.ApplyHostLabels(info, names, null, archiveParameters: archive.Archive);

        Assert.Equal(2, scratch.Reads);
        foreach (var instance in info.Elements.Skip(2))
            Assert.Equal("Panel : LP", Assert.Single(instance.ReadParameters, p => p.Id == -1001363).Value);
    }

    private static Parameter Named(int id, string name, object? value) =>
        new() { Id = id, Definition = new Definition { Name = name }, Value = value };

    // FromInfo copies the parameters into mutable lists. Exercise the constructor used by OpenStream instead.
    private static RvtDocument OpenArchived(RevitFileInfo info, ElementParameterArchive archive) =>
        (RvtDocument)Activator.CreateInstance(typeof(RvtDocument), BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, args: [info, null, (Action<Element>)archive.Archive], culture: null)!;

    [Theory]
    [InlineData(2111, false)]
    [InlineData(2111, true)]
    [InlineData(277, false)]
    [InlineData(277, true)]
    public void TypeReferencesAppendInOrderAndKeepExistingIdsAndNamedReferences(int target, bool existing)
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var resident = MakeElement();
        var stored = MakeElement();
        var seed = new Element { Id = 2, Parameters = [new() { Id = -1002050, Value = 2111 }] };
        archive.Archive(seed);
        archive.Archive(stored);
        var writes = scratch.Writes;
        Resolve(resident, null);
        Resolve(stored, archive.Archive);
        Resolve(stored, archive.Archive);

        Assert.Equal(writes + 1, scratch.Writes);
        Assert.Equal(0, scratch.Reads);
        Assert.Equal(target > 1000 ? target : -1, stored.FirstTypeVote);
        Assert.Equal(existing ? -1 : target, stored.FirstBuiltInTypeParameterValue);
        Assert.Equal(existing ? 87 : target, stored.FamilyTypeId);
        Assert.Equal(existing ? 86 : target, stored.GetTypeReferenceId(includeFamilyAndType: true));
        Assert.Equal(resident.FamilyNameReferenceId, stored.FamilyNameReferenceId);
        foreach (var id in new[] { BuiltIns.BuiltInParameter.ELEM_TYPE_PARAM,
            BuiltIns.BuiltInParameter.ELEM_FAMILY_AND_TYPE_PARAM, BuiltIns.BuiltInParameter.SYMBOL_ID_PARAM })
            Assert.Equal(resident.ReadTypeParameterReference(id), stored.ReadTypeParameterReference(id));
        Assert.Equal(ProductRules.TypeElementIds([resident]).Order(), ProductRules.TypeElementIds([stored]).Order());
        Assert.Equal(0, scratch.Reads);
        Assert.Equal(Snapshot(resident), Snapshot(stored));

        var residentInfo = new RevitFileInfo { Elements = [resident] };
        var storedInfo = new RevitFileInfo { Elements = [stored] };
        ElementBuilder.AddCategoryAndFamilyParams(residentInfo, null);
        ElementBuilder.AddCategoryAndFamilyParams(storedInfo, archive.Archive);
        Assert.Equal(Snapshot(resident), Snapshot(stored));

        Element MakeElement()
        {
            var element = new Element { Id = 1, CategoryId = target == 277 ? -2000261 : null,
                References = [target], Parameters = [new() { Id = 5, Value = "original" }] };
            if (existing)
            {
                element.Parameters.Add(new Parameter { Id = 6, Definition = new Definition { Name = "ELEM_FAMILY_AND_TYPE_PARAM" }, Value = 86 });
                element.Parameters.Add(new Parameter { Id = 7, Definition = new Definition { Name = "ELEM_TYPE_PARAM" }, Value = 87 });
                element.Parameters.Add(new Parameter { Id = -1002050, Value = -1 });
                element.Parameters.Add(new Parameter { Id = -1002051, Value = 0 });
            }
            return element;
        }

        void Resolve(Element element, Action<Element>? save)
        {
            var info = new RevitFileInfo { Elements = [seed, element] };
            ElementBuilder.ResolveTypeParams(info, info.Elements.ToDictionary(e => e.Id), archiveParameters: save);
        }

        static (int, object?, StorageType, string?)[] Snapshot(Element element) =>
            element.ReadParameters.Select(p => (p.Id, p.Value, p.StorageType, p.DefinitionName)).ToArray();
    }

    // Lists of every size from empty to several slots: some fill their slot exactly.
    [Fact]
    public void MainModelNameKeepsEveryStoredParameterAtEveryListSize()
    {
        for (int count = 0; count <= 80; count++)
        {
            using var scratch = new CountedScratch();
            var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
            var resident = MakeElement(count);
            var stored = MakeElement(count);
            archive.Archive(stored);

            ElementBuilder.ApplyDerivedDesignOptionName(new RevitFileInfo { Elements = [resident] }, null);
            ElementBuilder.ApplyDerivedDesignOptionName(new RevitFileInfo { Elements = [stored] }, archive.Archive);

            Assert.Equal(count + 2, stored.ReadParameters.Count);
            Assert.Equal(resident.ReadParameters.Select(parameter => parameter.Value), stored.ReadParameters.Select(parameter => parameter.Value));
            Assert.Equal("Main Model", stored.ReadParameters[^1].Value);
        }

        static Element MakeElement(int count)
        {
            var element = new Element
            {
                Parameters = Enumerable.Range(1, count)
                    .Select(id => new Parameter { Id = id, StorageType = StorageType.Integer, Value = id }).ToList(),
            };
            element.Parameters.Add(new() { Id = -1013201, StorageType = StorageType.ElementId, Value = -1 });
            return element;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DesignOptionOfTheElementHeaderNamesItsSetAndOption(bool archived)
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var named = InOption(20);
        var unnamed = InOption(30);
        if (archived)
        {
            archive.Archive(named);
            archive.Archive(unnamed);
        }
        var info = new RevitFileInfo
        {
            Elements =
            [
                new Element { Id = 10, NativePrimaryDesignOptionId = 20, NativeDesignOptionName = "Balconies" },
                new Element { Id = 20, NativeDesignOptionSetId = 10, NativeDesignOptionName = "Steel" },
                named, unnamed,
            ],
        };

        ElementBuilder.ApplyDerivedDesignOptionName(info, archived ? archive.Archive : null);

        Assert.Equal("Balconies : Steel", named.ReadParameters[^1].Value);
        Assert.DoesNotContain(unnamed.ReadParameters, parameter => parameter.Id == -1013200);

        // DESIGN_OPTION_ID keeps the reader's default -1 although the header names an option.
        static Element InOption(int option) => new()
        {
            Id = option + 100,
            NativeHeaderDesignOptionId = option,
            Parameters = [new() { Id = -1013201, StorageType = StorageType.ElementId, Value = -1 }],
        };
    }

    [Fact]
    public void CategoryAndFamilyDefaultsPreserveTheOriginalRecordsWhenTheSlotGrows()
    {
        bool grew = false;
        for (int count = 0; count <= 80; count++)
        {
            using var scratch = new CountedScratch();
            var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
            var resident = MakeElement(count);
            var stored = MakeElement(count);
            archive.Archive(stored);
            long before = scratch.Length;

            ElementBuilder.AddCategoryAndFamilyParams(new RevitFileInfo { Elements = [resident] }, null);
            ElementBuilder.AddCategoryAndFamilyParams(new RevitFileInfo { Elements = [stored] }, archive.Archive);

            grew |= scratch.Length > before;
            Assert.Equal(Enumerable.Range(1, count).Concat([-1002108, -1001370, -1013201, -1012101, -1140362, -1140363]),
                stored.ReadParameters.Select(parameter => parameter.Id));
            Assert.Equal(resident.ReadParameters.Select(parameter => (parameter.Id, parameter.Value)),
                stored.ReadParameters.Select(parameter => (parameter.Id, parameter.Value)));
        }
        Assert.True(grew);

        static Element MakeElement(int count) => new()
        {
            Parameters = Enumerable.Range(1, count)
                .Select(id => new Parameter { Id = id, StorageType = StorageType.Integer, Value = id }).ToList(),
        };
    }

    [Fact]
    public void MainModelNameFitsBesideAFullSlotWithoutCopyingThePrefix()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var element = new Element
        {
            Parameters = Enumerable.Range(1, 20)
                .Select(id => new Parameter { Id = id, StorageType = StorageType.Integer, Value = id })
                .ToList(),
        };
        element.Parameters.Add(new() { Id = -1013201, StorageType = StorageType.ElementId, Value = -1 });
        archive.Archive(element);
        Assert.Equal(256, scratch.Length);

        ElementBuilder.ApplyDerivedDesignOptionName(new RevitFileInfo { Elements = [element] }, archive.Archive);

        Assert.Equal(256, scratch.Length);
        Assert.Equal(0, scratch.Reads);
        Assert.Equal(Enumerable.Range(1, 20).Select(id => (object)id).Append(-1).Append("Main Model"),
            element.ReadParameters.Select(parameter => parameter.Value));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(-2000011, false)]
    [InlineData(-2009645, true)]
    [InlineData(-987654, true)]
    public void CategoryAndFamilyDefaultsAppendWithoutReadingAndKeepTheSummaries(int? category, bool hasStoredDefaults)
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var resident = MakeElement();
        var stored = MakeElement();
        var residentInfo = new RevitFileInfo { Elements = [resident] };
        var storedInfo = new RevitFileInfo { Elements = [stored] };
        archive.Archive(stored);
        int writes = scratch.Writes;

        ElementBuilder.AddCategoryAndFamilyParams(residentInfo, null);
        ElementBuilder.AddCategoryAndFamilyParams(storedInfo, archive.Archive);
        ElementBuilder.AddCategoryAndFamilyParams(storedInfo, archive.Archive);

        Assert.Equal(0, scratch.Reads);
        Assert.Equal(1, scratch.Writes - writes);
        Assert.True(stored.TryGetArchivedPhases(out var created, out var demolished));
        Assert.Equal(19, created.ElementId);
        Assert.Equal(hasStoredDefaults ? 33 : -1, demolished.ElementId);
        Assert.Equal(2700, stored.FirstTypeVote);

        ElementBuilder.ApplyDerivedDesignOptionName(residentInfo, null);
        ElementBuilder.ApplyDerivedDesignOptionName(storedInfo, archive.Archive);
        Assert.Equal(0, scratch.Reads);
        Assert.Equal(Snapshot(resident), Snapshot(stored));
        Assert.Equal(2900, Assert.Single(stored.ReadParameters, parameter => parameter.Id == -1002051).Value);

        Element MakeElement()
        {
            var element = new Element
            {
                CategoryId = category,
                Parameters =
                [
                    new() { Id = -1002050, StorageType = StorageType.ElementId, Value = 2700 },
                    new() { Id = -1002050, StorageType = StorageType.ElementId, Value = 2900 },
                    new() { Id = -1002050, StorageType = StorageType.ElementId, Value = 1000 },
                    new() { Id = -1012100, StorageType = StorageType.ElementId, Value = 19 },
                ],
            };
            if (hasStoredDefaults)
            {
                element.Parameters.Add(new() { Id = -1012101, StorageType = StorageType.ElementId, Value = 33 });
                element.Parameters.Add(new() { Id = -1002108, StorageType = StorageType.ElementId, Value = 3100 });
                element.Parameters.Add(new() { Id = -1013200, StorageType = StorageType.String, Value = "Authored name" });
            }
            return element;
        }

        static (int, object?, StorageType, bool, string?)[] Snapshot(Element element) =>
            element.ReadParameters.Select(parameter =>
                (parameter.Id, parameter.Value, parameter.StorageType, parameter.HasNoRevitValue, parameter.DefinitionName)).ToArray();
    }

    [Fact]
    public void ArchivedInstancesSkipMissingOffsetsAndAppendNewHostsWithoutRestoringLists()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var hosted = new Element
        {
            Id = 1, NativeMasterSymbolId = 8, SerializedHostId = 42, IsCurtainMemberInstance = true,
            InstanceOriginZ = 6, Transform = new InstanceTransform { Origin = [0, 0, 9] },
            Parameters = [new() { Id = -1001370, StorageType = StorageType.Double, Value = 4.5 }],
        };
        var noHost = new Element
        {
            Id = 2, NativeMasterSymbolId = 8, Transform = new InstanceTransform { Origin = [0, 0, 9] },
            Parameters = [new() { Id = -1001360, StorageType = StorageType.Double, Value = 3.0 }],
        };
        var info = new RevitFileInfo { Elements = [hosted, noHost] };
        archive.Archive(hosted);
        archive.Archive(noHost);

        ElementBuilder.ApplyInstancePlacementParameters(info, null, archiveParameters: archive.Archive);

        Assert.Equal(0, scratch.Reads);
        Assert.Equal(new[] { -1001370, -1002108 }, hosted.ReadParameters.Select(p => p.Id));
        Assert.Equal(new object?[] { 4.5, 42 }, hosted.ReadParameters.Select(p => p.Value));
        Assert.Equal(3.0, Assert.Single(noHost.ReadParameters).Value);
        hosted.SerializedHostId = 43;
        ElementBuilder.ApplyInstancePlacementParameters(info, null, archiveParameters: archive.Archive);
        Assert.Equal(43, Assert.Single(hosted.ReadParameters, p => p.Id == -1002108).Value);
    }

    [Fact]
    public void ArchivedOffsetIsUpdatedWithoutAHostOrElevation()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var instance = new Element
        {
            Id = 1, NativeMasterSymbolId = 8, InstanceOriginZ = 6,
            Parameters = [new() { Id = -1001364, StorageType = StorageType.Double, Value = 0.0 }],
        };
        var info = new RevitFileInfo { Elements = [instance] };
        archive.Archive(instance);
        ElementBuilder.ApplyInstancePlacementParameters(info, null, archiveParameters: archive.Archive);
        var offset = Assert.Single(instance.ReadParameters);
        Assert.Equal(-1001364, offset.Id);
        Assert.Equal(6.0, offset.Value);
    }

    [Fact]
    public void AppendedFreeHostEnablesAnArchivedElevationEdit()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var free = new Element
        {
            Id = 1, NativeMasterSymbolId = 8, SerializedHostId = 42,
            Transform = new InstanceTransform { Origin = [0, 0, 9] },
            Parameters =
            [
                new() { Id = -1001352, StorageType = StorageType.ElementId, Value = 6 },
                new() { Id = -1001360, StorageType = StorageType.Double, Value = 0.0 },
            ],
        };
        var info = new RevitFileInfo
        {
            Elements = [free, new Element { Id = 8, SymbolFamilyId = 10 }, new Element { Id = 10, FamilyIsHostBased = false },
                new Element { Id = 6, Parameters = [new() { Id = -1007102, StorageType = StorageType.Double, Value = 2.0 }] }],
        };
        archive.Archive(free);
        ElementBuilder.ApplyInstancePlacementParameters(info, null, archiveParameters: archive.Archive);
        Assert.Equal(new object?[] { 6, 7.0, -1 }, free.ReadParameters.Select(p => p.Value));
    }

    [Fact]
    public void MissingCurveParametersAppendWithoutReadingAndKeepDeferredEditsAndSharedDefaults()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var element = new Element
        {
            Id = 7, CategoryId = -2000171, SerializedOwnerDbViewId = 12,
            BoundingBox = [0, 0, 0, 1, 1, 12], BoundingBoxDimensionParamIds = [-1004011],
            Parameters = [new() { Id = -1012100, StorageType = StorageType.ElementId, Value = 4 }],
        };
        var info = new RevitFileInfo { Elements = [element] };
        var state = new ParsingState { ArchiveSceneParameters = archive.Archive };
        state.CurveGeometry[7] = (32, 13, null, null);
        state.DetailCurveStyles[7] = 33;
        archive.Archive(element);
        Assert.True(element.TryReplaceArchivedPhase(created: true, 9));
        Assert.True(element.TryAppendArchivedWorkset(5));

        ElementBuilder.AddCurveLengths(info, archive.Archive);
        ElementBuilder.ApplyDetailCurveFlag(info, new Dictionary<uint, ushort> { [7] = 838 }, archive.Archive);
        ElementBuilder.AddCurtainQuantities(info, archive.Archive);
        ElementBuilder.ApplyCapturedCurveStyles(info, state);
        int writes = scratch.Writes;
        ElementBuilder.AddCurveLengths(info, archive.Archive);
        ElementBuilder.AddCurtainQuantities(info, archive.Archive);
        ElementBuilder.ApplyCapturedCurveStyles(info, state);

        Assert.Equal(0, scratch.Reads);
        Assert.Equal(writes, scratch.Writes);
        Assert.Empty(element.BoundingBoxDimensionParamIds!);
        Assert.False(element.CanSkipArchivedValueFinalization);
        Assert.Equal(new object?[] { 9, 5, 12.0, 1, 25.0, 12.0, 33, 33 }, element.ReadParameters.Select(p => p.Value));
        Assert.True(element.ReadParameters[2].IsApproximate);
        Assert.Equal(new[] { -1004005, -1004011, -1012805, -1012806, -1006210, -1006211 },
            element.ReadParameters.Skip(2).Select(p => p.Id));
    }

    [Fact]
    public void StoredCurveValuesWinExceptForTheFirstDetailFlagAndRemovedIdsCanBeAddedAgain()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var element = new Element
        {
            Id = 7, SerializedOwnerDbViewId = -1, Location = new LocationCurve { Length = 5 },
            Parameters =
            [
                new() { Id = -1004005, Value = 0.0, StorageType = StorageType.Double },
                new() { Id = -1004011, Value = "old", StorageType = StorageType.String, IsReadOnly = true },
                new() { Id = -1004011, Value = 2, StorageType = StorageType.Integer },
                new() { Id = -1006211, Value = 17, StorageType = StorageType.ElementId },
            ],
        };
        var info = new RevitFileInfo { Elements = [element] };
        var state = new ParsingState { ArchiveSceneParameters = archive.Archive };
        state.CurveGeometry[7] = (22, 6, null, null);
        archive.Archive(element);
        ElementBuilder.AddCurveLengths(info, archive.Archive);
        Assert.Equal(0, scratch.Reads);
        ElementBuilder.ApplyDetailCurveFlag(info, new Dictionary<uint, ushort> { [7] = 838 }, archive.Archive);
        Assert.Equal(0, element.ReadParameters[1].Value);
        Assert.True(element.ReadParameters[1].IsReadOnly);
        Assert.Equal(StorageType.Integer, element.ReadParameters[1].StorageType);
        ElementBuilder.ApplyCapturedCurveStyles(info, state);
        Assert.Equal(new object?[] { 0.0, 0, 2, 17, 22 }, element.ReadParameters.Select(p => p.Value));
        element.Parameters.RemoveAt(0);
        archive.Archive(element);
        ElementBuilder.AddCurveLengths(info, archive.Archive);
        Assert.Equal(5.0, element.ReadParameters[^1].Value);
    }

    [Fact]
    public void DeferredUnitsDoNotApplyToALaterCurveLength()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var element = new Element
        {
            Location = new LocationCurve { Length = 5 },
            Parameters = [new() { Id = 7, StorageType = StorageType.Double, Value = 4.0 }],
        };
        archive.Archive(element);
        Assert.True(ElementParameterArchive.TryDeferDisplayUnits(element, Parameter.ZeroReferenceKinds.None,
            _ => new Parameter.Metadata(Symbol: "cm")));
        ElementBuilder.AddCurveLengths(new RevitFileInfo { Elements = [element] }, archive.Archive);
        Assert.Equal("cm", element.ReadParameters[0].UnitSymbol);
        Assert.Equal(5.0, element.ReadParameters[1].Value);
        Assert.Null(element.ReadParameters[1].UnitSymbol);
    }

    [Theory]
    [InlineData(-2000279, false)]
    [InlineData(-2000045, false)]
    [InlineData(-2000045, true)]
    [InlineData(-2000530, false)]
    [InlineData(-2000261, false)]
    public void ArchivedDatumAndCurveDefaultsMatchResidentOrderAndRespectUnitScope(int category, bool deferUnits)
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var stored = Make();
        var resident = Make();
        archive.Archive(stored);
        if (deferUnits)
            Assert.True(ElementParameterArchive.TryDeferDisplayUnits(stored, Parameter.ZeroReferenceKinds.None,
                _ => new Parameter.Metadata(Symbol: "cm")));
        var info = new RevitFileInfo { Elements = [stored] };
        ElementBuilder.AddViewAndDatumDefaults(info, archive.Archive);
        ElementBuilder.AddViewAndDatumDefaults(info, archive.Archive);
        ElementBuilder.AddViewAndDatumDefaults(new RevitFileInfo { Elements = [resident] }, null);

        Assert.Equal(Snapshot(resident), Snapshot(stored));
        if (category == -2000279)
            Assert.Equal(19, Assert.Single(stored.ReadParameters, p => p.Id == -1012102).Value);
        Assert.Equal(deferUnits ? "cm" : null, stored.ReadParameters[0].UnitSymbol);
        Assert.All(stored.ReadParameters.Skip(1), parameter => Assert.Null(parameter.UnitSymbol));
        Assert.IsAssignableFrom<Element.IArchivedParameters>(stored.ReadParameters);

        Element Make() => new()
        {
            CategoryId = category,
            Parameters =
            [
                new() { Id = 7, StorageType = StorageType.Double, Value = 4.0 },
                new() { Id = -1012100, StorageType = StorageType.ElementId, Value = 19 },
                new() { Id = -1006009, StorageType = StorageType.ElementId, Value = 144 },
                new() { Id = -1006009, StorageType = StorageType.ElementId, Value = 145 },
            ],
        };

        static (int, object?, StorageType, string?)[] Snapshot(Element element) =>
            element.ReadParameters.Select(p => (p.Id, p.Value, p.StorageType, p.DefinitionName)).ToArray();
    }

    [Fact]
    public void ASharedTypePrefixDoesNotConsumeTheSpaceForDesignOptionAndEditor()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        // A different definition already owns each of these template slots. The new
        // type defaults must use the full encoding even though their values are empty.
        foreach (int id in new[] { -1010103, -1010104, -1010105, -1010106, -1010108, -1010109 })
        {
            var prior = new Parameter(new Parameter.DefinitionData(id, "Earlier", "Earlier"))
            {
                Id = id, StorageType = StorageType.String, Value = "", HasNoRevitValue = true,
            };
            archive.Archive(new Element { Parameters = [prior] });
        }

        var state = new ParsingState { ArchiveSceneParameters = archive.Archive };
        var e = new Element
        {
            Id = 10, CategoryId = -2000014, Parameters =
            [
                new() { Id = -1140362, Value = -2000014 },
                new() { Id = -1013201, Value = -1 },
            ],
        };
        archive.Archive(e);
        ElementBuilder.EnrichTypeLevelBips(new RevitFileInfo { Elements = [e] }, state, new());
        int writes = scratch.Writes;
        Assert.Equal("ALL_MODEL_DESCRIPTION", e.ReadParameters.Single(p => p.Id == -1010103).DefinitionName);
        Assert.True(e.TryApplyArchivedMainModelDesignOptionName());
        Assert.True(e.TryApplyArchivedEditedBy("Editor"));
        Assert.Equal(writes, scratch.Writes);
        Assert.Equal("Main Model", e.ReadParameters[^2].Value);
        Assert.Equal("Editor", e.ReadParameters[^1].Value);
        e.Parameters[0].Value = -2000011;
        archive.Archive(e);
        Assert.Equal("ALL_MODEL_DESCRIPTION", e.ReadParameters.Single(p => p.Id == -1010103).DefinitionName);
        Assert.Equal("Editor", e.ReadParameters[^1].Value);
    }

    [Fact]
    public void SharedDefaultsSurviveCacheHitsEditsAndFurtherAdditionsInOrder()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        Element Make()
        {
            var element = new Element { CategoryId = -2000011, Parameters =
            [
                new() { Id = 42, Value = 1 },
                new() { Id = -1140362, Value = -2000011 },
                new() { Id = -1013201, Value = -1 },
            ] };
            archive.Archive(element);
            return element;
        }

        var first = Make();
        var second = Make();
        int writes = scratch.Writes;
        foreach (var element in new[] { first, second })
        {
            Assert.Equal(1, element.ReadParameters[0].Value);
            Assert.True(element.TryApplyArchivedMainModelDesignOptionName());
            Assert.Equal("Main Model", element.ReadParameters[^1].Value);
            Assert.True(element.TryAppendArchivedWorkset(12));
            Assert.True(element.TryApplyArchivedEditedBy("Editor"));
            Assert.Equal(new object?[] { 1, -2000011, -1, "Main Model", 12, "Editor" },
                element.ReadParameters.Select(p => p.Value));
            var ids = new HashSet<int> { 42, 43 };
            element.RemovePresentPositiveParameterIds(ids);
            Assert.Equal(43, Assert.Single(ids));
        }

        _ = first.Parameters;
        archive.Archive(first);
        Assert.Equal(writes, scratch.Writes);
        first.Parameters[^1].Value = "Changed";
        archive.Archive(first);
        Assert.Equal("Changed", first.ReadParameters[^1].Value);
        Assert.Equal("Editor", second.ReadParameters[^1].Value);
        ElementBuilder.AddCategoryAndFamilyParams(new RevitFileInfo { Elements = [second] }, archive.Archive);
        Assert.Equal("Editor", second.ReadParameters[5].Value);
        Assert.Contains(second.ReadParameters.Skip(6), p => p.Id == -1012101);
        Assert.Single(second.ReadParameters, p => p.Id == -1013200);
    }

    [Fact]
    public void FullDefaultTableStillReusesExistingTailsAndWritesNewValuesToScratch()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        Element Make(int workset)
        {
            var element = new Element { Parameters = [new() { Id = 42, Value = 1 }] };
            archive.Archive(element);
            Assert.True(element.TryAppendArchivedWorkset(workset));
            return element;
        }

        for (int i = 0; i < 4096; i++) Make(i);
        int writes = scratch.Writes;
        var overflow = Make(4096);
        Assert.Equal(writes + 2, scratch.Writes);
        var previous = Make(0);
        Assert.Equal(writes + 3, scratch.Writes);
        Assert.Equal(4096, overflow.ReadParameters[^1].Value);
        Assert.Equal(0, previous.ReadParameters[^1].Value);
    }

    [Fact]
    public void LongEditorFlushesPreviousDefaultsBeforeTheNextAppend()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var element = new Element { Parameters =
        [
            new() { Id = -1140362, Value = -2000011 },
            new() { Id = -1013201, Value = -1 },
        ] };
        archive.Archive(element);
        int writes = scratch.Writes;
        string editor = new('e', 600);
        Assert.True(element.TryApplyArchivedMainModelDesignOptionName());
        Assert.True(element.TryApplyArchivedEditedBy(editor));
        Assert.True(scratch.Writes > writes);
        Assert.True(element.TryAppendArchivedWorkset(5));
        Assert.Equal(new object?[] { -2000011, -1, "Main Model", editor, 5 },
            element.ReadParameters.Select(p => p.Value));
    }

    [Theory]
    [InlineData(20, false)]
    [InlineData(21, true)]
    public void CategoryAndFamilyDefaultsPreserveTheOriginalRecordsAcrossTheSlotBoundary(int count, bool grows)
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var element = new Element
        {
            Parameters = Enumerable.Range(1, count)
                .Select(id => new Parameter { Id = id, StorageType = StorageType.Integer, Value = id }).ToList(),
        };
        archive.Archive(element);
        Assert.Equal(256, scratch.Length);

        ElementBuilder.AddCategoryAndFamilyParams(new RevitFileInfo { Elements = [element] }, archive.Archive);

        Assert.Equal(grows ? 1 : 0, scratch.Reads);
        Assert.Equal(grows, scratch.Length > 256);
        Assert.Equal(Enumerable.Range(1, count).Concat([-1002108, -1001370, -1013201, -1012101, -1140362, -1140363]),
            element.ReadParameters.Select(parameter => parameter.Id));
    }

    [Fact]
    public void NewSlotsWriteTheEncodedParametersAndZeroPaddingTogether()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var first = TextElement('a', 600);
        var second = TextElement('b', 520);

        archive.Archive(first);
        int firstSlotLength = checked((int)scratch.Length);
        int lastTextByte = scratch.GetBuffer().AsSpan(0, firstSlotLength).LastIndexOf((byte)'a');
        archive.Archive(second);

        Assert.Equal(2, scratch.Writes);
        Assert.True(lastTextByte >= 0);
        // This byte held text in the reused serialization buffer before the shorter write.
        Assert.True(scratch.Length > firstSlotLength + lastTextByte);
        Assert.Equal((byte)0, scratch.GetBuffer()[firstSlotLength + lastTextByte]);
        Assert.Equal(new string('a', 600), first.ReadParameters[0].Value);
        Assert.Equal(new string('b', 520), second.ReadParameters[0].Value);
    }

    [Theory]
    [InlineData('b', 600, 0, 1)]
    [InlineData('b', 1200, 1, 1)]
    [InlineData('a', 1200, 1, 0)]
    public void EditingAStoredSlotReadsItOnlyWhenTheEncodedLengthMatches(
        char character, int length, int expectedReads, int expectedWrites)
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var original = TextElement('a', 1200);
        archive.Archive(original);
        var update = new string(character, length);
        original.Parameters[0].Value = update;

        // Move the previous slot out of the backing store's read cache.
        for (var i = 0; i < 20; i++)
        {
            var other = TextElement('c', i + 1);
            archive.Archive(other);
            _ = other.ReadParameters[0];
        }
        int reads = scratch.Reads;
        int writes = scratch.Writes;

        archive.Archive(original);

        Assert.Equal(expectedReads, scratch.Reads - reads);
        Assert.Equal(expectedWrites, scratch.Writes - writes);
        Assert.Equal(update, original.ReadParameters[0].Value);
    }

    [Fact]
    public void LargeSlotsKeepTheirPaddingSparse()
    {
        using var scratch = new CountedScratch();
        var archive = new ElementParameterArchive(new PartitionChunks.Backing(scratch));
        var large = TextElement('a', 70_000);

        archive.Archive(large);

        Assert.Equal(1, scratch.Writes);
        Assert.InRange(scratch.Length, 70_000 * sizeof(char), 256 * 1024 - 1);
        Assert.Equal(new string('a', 70_000), large.ReadParameters[0].Value);
    }

    private static Element TextElement(char character, int length) =>
        new() { Parameters = [new Parameter { Id = 20, StorageType = StorageType.String, Value = new string(character, length) }] };

    private sealed class CountedScratch : MemoryStream
    {
        public int Reads { get; private set; }
        public int Writes { get; private set; }

        public override int Read(Span<byte> buffer)
        {
            Reads++;
            return base.Read(buffer);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Writes++;
            base.Write(buffer);
        }
    }
}
