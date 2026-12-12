using System.Collections;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using RvtIO.BuiltIns;
using RvtIO.Model;
using RvtIO.Parsing;

namespace RvtIO.Internal;

/// <summary>Keeps element parameters in scratch during model construction and export.</summary>
internal sealed class ElementParameterArchive(PartitionChunks.Backing storage)
{
    // A large model can hold several times 4 096 definitions. A definition past the limit writes its names into every
    // list that holds it and reads them back as new strings, so the limit stays well above that.
    private const int DefinitionLimit = 65536;
    private const int DefinitionSlotCount = 16384;

    private const int TextLimit = 4096;
    private const int TextLengthLimit = 512;
    private const int MetadataLimit = 2048;

    private enum ValueKind : byte { None, Integer, Double, Text, Boolean, SharedText }

    [Flags]
    private enum ParameterFlags : byte
    {
        ReadOnly = 1, Approximate = 2, Missing = 4, ResolvedZero = 8, Native = 16, Metadata = 32, SharedMetadata = 64,
    }

    private enum DimensionValue : byte { Absent, Other, Double }

    [Flags]
    private enum PhaseFields : byte { None = 0, Created = 1, Demolished = 2 }

    private const Element.LocalParameterRules ForgeRules =
        Element.LocalParameterRules.MissingForgeId | Element.LocalParameterRules.ForgePlaceholder;

    private struct TypeParameterReferences
    {
        private Element.TypeParameterReference type;
        private Element.TypeParameterReference symbol;
        private Element.TypeParameterReference familyAndType;

        internal void Observe(Parameter parameter, int index)
        {
            switch ((BuiltInParameter)parameter.Id)
            {
                case BuiltInParameter.ELEM_TYPE_PARAM when !type.IsPresent:
                    type = Element.TypeParameterReference.Read(parameter, index);
                    break;
                case BuiltInParameter.SYMBOL_ID_PARAM when !symbol.IsPresent:
                    symbol = Element.TypeParameterReference.Read(parameter, index);
                    break;
                case BuiltInParameter.ELEM_FAMILY_AND_TYPE_PARAM when !familyAndType.IsPresent:
                    familyAndType = Element.TypeParameterReference.Read(parameter, index);
                    break;
            }
        }

        internal readonly Element.TypeParameterReference Find(BuiltInParameter id) => id switch
        {
            BuiltInParameter.ELEM_TYPE_PARAM => type,
            BuiltInParameter.SYMBOL_ID_PARAM => symbol,
            BuiltInParameter.ELEM_FAMILY_AND_TYPE_PARAM => familyAndType,
            _ => default,
        };
    }

    private readonly MemoryStream output = new(64 * 1024);
    private BinaryWriter? outputWriter;
    private readonly PartitionChunks.Backing backing = storage;
    private readonly object readLock = new();
    private readonly Dictionary<int, Stack<long>> freeSlots = new();
    private readonly Dictionary<string, int> textIds = new(StringComparer.Ordinal);
    private readonly List<string> texts = new();
    private readonly Dictionary<Parameter.Metadata, int> metadataIds = new(ReferenceEqualityComparer.Instance);
    private readonly List<Parameter.Metadata> sharedMetadata = new();
    internal long ReusedCapacity { get; private set; }
    internal long SavedTextBytes { get; private set; }
    private readonly Dictionary<(int Id, string? Name, string? BuiltIn), int> definitionIds = new();
    private readonly List<Parameter.DefinitionData> definitions = new();
    private readonly int[] definitionSlots = new int[DefinitionSlotCount];
    private PartitionChunks.Chunk? cached;
    private Parameter[]? cachedParameters;

    internal void Archive(Element element) => element.ArchiveParameters(Store);

    private PartitionChunks.Chunk Allocate(ReadOnlySpan<byte> data, int capacity)
    {
        if (!freeSlots.TryGetValue(capacity, out var slots) || !slots.TryPop(out long offset))
        {
            int padding = capacity - data.Length;
            if (padding > 0 && padding <= PartitionChunks.Backing.SmallPaddingBytes
                && capacity <= output.Capacity)
            {
                var slot = output.GetBuffer().AsSpan(0, capacity);
                // The encoded data already occupies the start of this buffer.
                slot[data.Length..].Clear();
                return backing.AddPadded(slot, data.Length);
            }
            return backing.Add(data, capacity);
        }
        var chunk = backing.Overwrite(offset, data, capacity);
        ReusedCapacity += capacity;
        return chunk;
    }

    private void Release(long offset, int capacity)
    {
        if (!freeSlots.TryGetValue(capacity, out var slots)) freeSlots.Add(capacity, slots = new());
        slots.Push(offset);
    }

    private IReadOnlyList<Parameter>? Store(List<Parameter> parameters, IReadOnlyList<Parameter>? previous)
    {
        if (parameters.Any(parameter => parameter.Value is not (null or int or double or string or bool)))
            return null;

        var writer = outputWriter ??= new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        var zeroReferences = Parameter.ZeroReferenceKinds.None;
        int firstPhase = -1;
        Element.ArchivedPhaseParameter createdPhase = new(-1, null), demolishedPhase = new(-1, null);
        var editablePhases = PhaseFields.None;
        var workset = Element.WorksetParameter.Absent;
        bool quantityPlaceholder = false;
        bool hasFreeHost = false;
        bool needsFinalization = false;
        var localRules = Element.LocalParameterRules.None;
        bool hasWallStructuralSignal = false;
        bool hasWallStructuralUsage = false;
        bool hasPositiveLevel = false;
        bool validWallBase = false;
        bool hasScheduleLevel = false, hasScheduleLevelSource = false, seenTypeParameter = false;
        bool seenSymbolParameter = false;
        bool seenDesignOption = false, hasDesignOptionName = false, isMainModel = false;
        int? firstBuiltInTypeParameterValue = null;
        var typeParameters = new TypeParameterReferences();
        int familyTypeId = -1, familyAndTypeReferenceId = -1;
        int firstTypeVote = -1;
        int? productPhase = null, exportToIfc = null, exportTypeToIfc = null;
        bool seenExportToIfc = false, seenExportTypeToIfc = false;
        DimensionValue height = default, panelHeight = default, width = default, panelWidth = default;
        var categoryFamily = new ElementBuilder.CategoryFamilyParameterState();
        var nameFacts = new Element.ParameterNameFacts();
        for (int index = 0; index < parameters.Count; index++)
        {
            var parameter = parameters[index];
            categoryFamily.Observe(parameter);
            nameFacts.Observe(parameter);
            if ((localRules & ForgeRules) != ForgeRules) localRules |= ForgeRule(parameter);
            // The public type reference uses definition names and skips nonpositive values.
            if (familyTypeId < 0 && parameter.Value is int referenceId && referenceId > 0)
            {
                switch (parameter.DefinitionName)
                {
                    case "ELEM_TYPE_PARAM":
                        familyTypeId = referenceId;
                        if (familyAndTypeReferenceId < 0) familyAndTypeReferenceId = referenceId;
                        break;
                    case "ELEM_FAMILY_AND_TYPE_PARAM" when familyAndTypeReferenceId < 0:
                        familyAndTypeReferenceId = referenceId;
                        break;
                }
            }
            zeroReferences |= parameter.ClassifyZeroReference();
            switch ((BuiltInParameter)parameter.Id)
            {
                case BuiltInParameter.PHASE_CREATED:
                    if (!createdPhase.IsPresent)
                    {
                        createdPhase = ReadPhase(parameter, index);
                        productPhase = parameter.Value as int?;
                        if (CanDeferPhaseEdit(parameter)) editablePhases |= PhaseFields.Created;
                    }
                    else editablePhases &= ~PhaseFields.Created;
                    if (parameter.Value is int phase)
                    {
                        if (phase < 0) localRules |= Element.LocalParameterRules.UnresolvedCreatedPhase;
                        else if (phase > 0 && firstPhase < 0) firstPhase = phase;
                    }
                    break;
                case BuiltInParameter.PHASE_DEMOLISHED:
                    if (!demolishedPhase.IsPresent)
                    {
                        demolishedPhase = ReadPhase(parameter, index);
                        if (CanDeferPhaseEdit(parameter)) editablePhases |= PhaseFields.Demolished;
                    }
                    break;
                case BuiltInParameter.IFC_EXPORT_ELEMENT when !seenExportToIfc:
                    seenExportToIfc = true;
                    exportToIfc = parameter.Value as int?;
                    break;
                case BuiltInParameter.IFC_EXPORT_ELEMENT_TYPE when !seenExportTypeToIfc:
                    seenExportTypeToIfc = true;
                    exportTypeToIfc = parameter.Value as int?;
                    break;
                case BuiltInParameter.ELEM_PARTITION_PARAM:
                    if (workset.Index < 0) workset = Element.WorksetParameter.Read(parameter, index);
                    break;
                case BuiltInParameter.LEVEL_PARAM:
                    hasScheduleLevelSource = parameter.Value is int and > 0;
                    hasPositiveLevel |= hasScheduleLevelSource;
                    break;
                case BuiltInParameter.SCHEDULE_LEVEL_PARAM:
                    hasScheduleLevel = true;
                    break;
                case BuiltInParameter.ELEM_TYPE_PARAM:
                case BuiltInParameter.ELEM_FAMILY_AND_TYPE_PARAM:
                case BuiltInParameter.SYMBOL_ID_PARAM:
                    typeParameters.Observe(parameter, index);
                    if (firstTypeVote < 0 && parameter.Value is int candidate && candidate > 1000)
                        firstTypeVote = candidate;
                    if (parameter.Id == (int)BuiltInParameter.ELEM_TYPE_PARAM && !seenTypeParameter)
                    {
                        seenTypeParameter = true;
                        firstBuiltInTypeParameterValue = parameter.Value as int?;
                    }
                    if (parameter.Id == (int)BuiltInParameter.SYMBOL_ID_PARAM && !seenSymbolParameter)
                    {
                        seenSymbolParameter = true;
                        if (parameter.Value is int and <= 0) localRules |= Element.LocalParameterRules.UnresolvedSymbolId;
                    }
                    break;
                case BuiltInParameter.DESIGN_OPTION_ID when !seenDesignOption:
                    seenDesignOption = true;
                    isMainModel = parameter.Value is -1 or -4;
                    break;
                case BuiltInParameter.DESIGN_OPTION_PARAM:
                    hasDesignOptionName = true;
                    break;
                case BuiltInParameter.GENERIC_HEIGHT: height = GetDimensionValue(parameter); break;
                case BuiltInParameter.CURTAIN_WALL_PANELS_HEIGHT: panelHeight = GetDimensionValue(parameter); break;
                case BuiltInParameter.GENERIC_WIDTH: width = GetDimensionValue(parameter); break;
                case BuiltInParameter.CURTAIN_WALL_PANELS_WIDTH: panelWidth = GetDimensionValue(parameter); break;
                case BuiltInParameter.WALL_BASE_CONSTRAINT:
                    validWallBase = parameter.Value is int and > 0;
                    break;
                case BuiltInParameter.WALL_STRUCTURAL_SIGNIFICANT:
                    hasWallStructuralSignal |= parameter.Value is 0 or 1;
                    break;
                case BuiltInParameter.WALL_STRUCTURAL_USAGE_PARAM:
                    hasWallStructuralUsage = true;
                    break;
            }
            quantityPlaceholder |= Parameter.IsHostQuantityPlaceholder(parameter);
            hasFreeHost |= parameter.Id == (int)BuiltInParameter.INSTANCE_FREE_HOST_PARAM;
            needsFinalization |= parameter.StorageType == StorageType.Double || parameter.HasResolvedZeroElementId
                || (parameter.StorageType == StorageType.ElementId && parameter.Value is 0);
            WriteParameter(writer, parameter);
        }
        var encoded = output.GetBuffer().AsSpan(0, checked((int)output.Length));
        var archived = previous is ParameterList prior && ReferenceEquals(prior.Owner, this)
            ? prior : new ParameterList(this);
        if (hasWallStructuralSignal && hasWallStructuralUsage) localRules |= Element.LocalParameterRules.WallStructuralUsage;
        if (hasPositiveLevel && !validWallBase) localRules |= Element.LocalParameterRules.WallBaseConstraint;
        if (hasScheduleLevelSource && !hasScheduleLevel) localRules |= Element.LocalParameterRules.ScheduleLevel;
        if (NeedsOtherDimension(height, panelHeight) || NeedsOtherDimension(width, panelWidth))
            localRules |= Element.LocalParameterRules.PanelDimensions;
        archived.Save(encoded, parameters, zeroReferences, firstPhase, createdPhase, demolishedPhase, editablePhases, workset,
            quantityPlaceholder, hasFreeHost, needsFinalization, localRules, firstBuiltInTypeParameterValue,
            typeParameters, firstTypeVote, familyTypeId, familyAndTypeReferenceId,
            new(productPhase, exportToIfc, exportTypeToIfc), isMainModel && !hasDesignOptionName, categoryFamily, nameFacts);
        ClearOutput();
        return archived;
    }

    private void ClearOutput()
    {
        output.SetLength(0);
        if (output.Capacity > 128 * 1024) output.Capacity = 64 * 1024;
    }

    private void WriteParameter(BinaryWriter writer, Parameter parameter)
    {
        writer.Write(parameter.Id);
        writer.Write7BitEncodedInt((int)parameter.StorageType);
        var metadata = parameter.SupplementalMetadata;
        int metadataIndex = metadata == null ? -1 : SharedMetadataIndex(metadata);
        ParameterFlags flags = 0;
        if (parameter.IsReadOnly) flags |= ParameterFlags.ReadOnly;
        if (parameter.IsApproximate) flags |= ParameterFlags.Approximate;
        if (parameter.HasNoRevitValue) flags |= ParameterFlags.Missing;
        if (parameter.HasResolvedZeroElementId) flags |= ParameterFlags.ResolvedZero;
        if (parameter.FromNativeFields) flags |= ParameterFlags.Native;
        if (metadata != null) flags |= ParameterFlags.Metadata;
        if (metadataIndex >= 0) flags |= ParameterFlags.SharedMetadata;
        writer.Write((byte)flags);
        WriteValue(writer, parameter.Value);
        WriteDefinition(writer, parameter.DefinitionFields);
        if (metadata == null) return;
        if (metadataIndex >= 0)
        {
            writer.Write7BitEncodedInt(metadataIndex);
            return;
        }
        writer.Write(metadata.Guid.HasValue);
        if (metadata.Guid is Guid guid)
        {
            Span<byte> guidBytes = stackalloc byte[16];
            guid.TryWriteBytes(guidBytes);
            writer.Write(guidBytes);
        }
        WriteText(writer, metadata.ForgeId);
        WriteText(writer, metadata.SpecType);
        WriteText(writer, metadata.Symbol);
        writer.Write(metadata.Factor.HasValue);
        if (metadata.Factor is double factor) writer.Write(factor);
        writer.Write(metadata.SourceElementId.HasValue);
        if (metadata.SourceElementId is long id) writer.Write(id);
    }

    private int SharedMetadataIndex(Parameter.Metadata metadata)
    {
        if (metadataIds.TryGetValue(metadata, out int index)) return index;
        // Share only existing immutable records and bound the memory retained by the table.
        if (sharedMetadata.Count == MetadataLimit
            || (long)(metadata.ForgeId?.Length ?? 0) + (metadata.SpecType?.Length ?? 0)
                + (metadata.Symbol?.Length ?? 0) > TextLengthLimit) return -1;
        index = sharedMetadata.Count;
        sharedMetadata.Add(metadata);
        metadataIds.Add(metadata, index);
        return index;
    }

    private static DimensionValue GetDimensionValue(Parameter parameter) =>
        parameter.Value is double ? DimensionValue.Double : DimensionValue.Other;

    private static Element.LocalParameterRules ForgeRule(Parameter parameter)
    {
        if (string.IsNullOrEmpty(parameter.ForgeId))
            return parameter.Id > 0 ? Element.LocalParameterRules.MissingForgeId : Element.LocalParameterRules.None;
        return ElementBuilder.IsForgePlaceholder(parameter.Value)
            ? Element.LocalParameterRules.ForgePlaceholder : Element.LocalParameterRules.None;
    }

    private static bool NeedsOtherDimension(DimensionValue generic, DimensionValue panel) =>
        (generic, panel) is (DimensionValue.Double, DimensionValue.Absent) or (DimensionValue.Absent, DimensionValue.Double);

    private static Element.ArchivedPhaseParameter ReadPhase(Parameter parameter, int index)
        => new(index, parameter.StorageType == StorageType.ElementId && !parameter.HasNoRevitValue
            && !parameter.HasResolvedZeroElementId && parameter.Value is int id ? id : null);

    private static bool CanDeferPhaseEdit(Parameter parameter) =>
        parameter.StorageType != StorageType.Double && !parameter.HasResolvedZeroElementId
        && !(parameter.StorageType == StorageType.ElementId && parameter.Value is 0)
        && parameter.DefinitionName is not ("ELEM_TYPE_PARAM" or "ELEM_FAMILY_AND_TYPE_PARAM");

    private Parameter[] Read(PartitionChunks.Chunk block, ParameterList list)
    {
        lock (readLock)
        {
            if (ReferenceEquals(cached, block)) return cachedParameters!;
            var reader = new ParameterArchiveReader(backing.ReadTemporarily(block));
            var parameters = new Parameter[list.Count];
            for (int i = 0; i < parameters.Length; i++)
            {
                int id = reader.ReadInt32();
                StorageType storageType = (StorageType)reader.Read7BitEncodedInt();
                var flags = (ParameterFlags)reader.ReadByte();
                object? value = ReadValue(ref reader);
                var parameter = ReadParameter(ref reader);
                parameter.Id = id;
                parameter.StorageType = storageType;
                parameter.IsReadOnly = (flags & ParameterFlags.ReadOnly) != 0;
                parameter.IsApproximate = (flags & ParameterFlags.Approximate) != 0;
                parameter.Value = value;
                parameter.HasNoRevitValue = (flags & ParameterFlags.Missing) != 0;
                parameter.HasResolvedZeroElementId = (flags & ParameterFlags.ResolvedZero) != 0;
                parameter.FromNativeFields = (flags & ParameterFlags.Native) != 0;
                parameters[i] = parameter;
                if ((flags & ParameterFlags.Metadata) == 0) continue;
                parameter.RestoreSupplementalMetadata((flags & ParameterFlags.SharedMetadata) != 0
                    ? sharedMetadata[reader.Read7BitEncodedInt()] : ReadMetadata(ref reader));
            }
            list.ApplyPhaseEdits(parameters);
            cached = block;
            return cachedParameters = parameters;
        }
    }

    private static Parameter.Metadata ReadMetadata(ref ParameterArchiveReader reader)
    {
        Guid? guid = reader.ReadBoolean() ? new Guid(reader.Take(16)) : null;
        string? forgeId = reader.ReadText();
        string? spec = reader.ReadText();
        string? symbol = reader.ReadText();
        double? factor = reader.ReadBoolean() ? reader.ReadDouble() : null;
        long? sourceId = reader.ReadBoolean() ? reader.ReadInt64() : null;
        return new(forgeId, guid, sourceId, spec, symbol, factor);
    }

    private void RemovePresentPositiveParameterIds(PartitionChunks.Chunk block, int count, HashSet<int> ids)
    {
        var reader = new ParameterArchiveReader(backing.ReadTemporarily(block));
        for (int index = 0; index < count; index++)
        {
            int id = reader.ReadInt32();
            if (id > 0 && ids.Remove(id) && ids.Count == 0) return;
            reader.Read7BitEncodedInt();
            var flags = (ParameterFlags)reader.ReadByte();
            SkipValue(ref reader);
            if (reader.Read7BitEncodedInt() == 1)
            {
                reader.ReadInt32();
                reader.SkipText();
                reader.SkipText();
            }
            if ((flags & ParameterFlags.Metadata) == 0) continue;
            if ((flags & ParameterFlags.SharedMetadata) != 0)
            {
                reader.Read7BitEncodedInt();
                continue;
            }
            if (reader.ReadBoolean()) reader.Take(16);
            reader.SkipText();
            reader.SkipText();
            reader.SkipText();
            if (reader.ReadBoolean()) reader.Take(sizeof(double));
            if (reader.ReadBoolean()) reader.Take(sizeof(long));
        }
    }

    private static void SkipValue(ref ParameterArchiveReader reader)
    {
        switch ((ValueKind)reader.ReadByte())
        {
            case ValueKind.None: break;
            case ValueKind.Integer: reader.Take(sizeof(int)); break;
            case ValueKind.Double: reader.Take(sizeof(double)); break;
            case ValueKind.Text: reader.SkipText(); break;
            case ValueKind.SharedText: reader.Read7BitEncodedInt(); break;
            case ValueKind.Boolean: reader.ReadBoolean(); break;
            default: throw new InvalidDataException("Unknown archived parameter value.");
        }
    }

    private void WriteDefinition(BinaryWriter writer, (int Id, string? Name, string? BuiltIn)? fields)
    {
        if (fields is not { } definition)
        {
            writer.Write7BitEncodedInt(0);
            return;
        }
        int slot = definition.Id & (definitionSlots.Length - 1);
        int entry = definitionSlots[slot];
        if (entry != 0)
        {
            var previous = definitions[entry - 1];
            // Shared definitions can skip string hashing. Equal strings with different references use the dictionary.
            if (previous.Id == definition.Id && ReferenceEquals(previous.Name, definition.Name)
                && ReferenceEquals(previous.BuiltInParameter, definition.BuiltIn))
            {
                writer.Write7BitEncodedInt(entry + 1);
                return;
            }
        }
        if (definitionIds.TryGetValue(definition, out int index))
        {
            definitionSlots[slot] = index + 1;
            writer.Write7BitEncodedInt(index + 2);
            return;
        }
        if (definitions.Count < DefinitionLimit
            && (definition.Name?.Length ?? 0) + (definition.BuiltIn?.Length ?? 0) <= 512)
        {
            writer.Write7BitEncodedInt(definitions.Count + 2);
            definitionIds.Add(definition, definitions.Count);
            definitions.Add(new Parameter.DefinitionData(definition.Id, definition.Name, definition.BuiltIn));
            definitionSlots[slot] = definitions.Count;
            return;
        }
        writer.Write7BitEncodedInt(1);
        writer.Write(definition.Id);
        WriteText(writer, definition.Name);
        WriteText(writer, definition.BuiltIn);
    }

    private Parameter ReadParameter(ref ParameterArchiveReader reader)
    {
        int tag = reader.Read7BitEncodedInt();
        return tag switch
        {
            0 => new Parameter((Parameter.DefinitionData?)null),
            1 => new Parameter(new Definition { Id = reader.ReadInt32(), Name = reader.ReadText(), BuiltInParameter = reader.ReadText() }),
            _ => new Parameter(definitions[tag - 2]),
        };
    }

    private sealed class ParameterList(ElementParameterArchive store) : Element.IArchivedParameters
    {
        private PartitionChunks.Chunk? block;
        private int capacity;
        private bool needsMainModelName;
        private ElementBuilder.CategoryFamilyParameterState categoryFamily;
        private Element.ParameterNameFacts nameFacts;
        private TypeParameterReferences typeParameters;
        private PhaseFields editablePhases;
        // Keep updates separate from the encoded page until a full list edit writes it back.
        private PhaseFields phaseEdits;
        internal ElementParameterArchive Owner => store;
        public int Count { get; private set; }
        public int FamilyNameReferenceId => categoryFamily.FamilyNameReferenceId;
        public Element.ParameterNameFacts NameFacts => nameFacts;
        public int FamilyTypeId { get; private set; }
        public int FamilyAndTypeReferenceId { get; private set; }
        public int? FirstBuiltInTypeParameterValue { get; private set; }
        public Element.TypeParameterReference ReadTypeParameterReference(BuiltInParameter id) => typeParameters.Find(id);
        public int FirstTypeVote { get; private set; }
        public Parameter.ZeroReferenceKinds ZeroReferences { get; private set; }
        public int FirstPositiveCreatedPhase { get; private set; }
        public Element.ArchivedPhaseParameter CreatedPhase { get; private set; }
        public Element.ArchivedPhaseParameter DemolishedPhase { get; private set; }
        public Element.WorksetParameter Workset { get; private set; }
        public bool HasHostQuantityPlaceholder { get; private set; }
        public bool HasFreeHostParameter { get; private set; }
        public bool NeedsValueFinalization { get; private set; }
        public Element.LocalParameterRules LocalRules { get; private set; }
        public Element.ProductParameterValues ProductParameters { get; private set; }
        public void RemovePresentPositiveParameterIds(HashSet<int> ids) => store.RemovePresentPositiveParameterIds(block!, Count, ids);
        public Parameter this[int index] => store.Read(block!, this)[index];
        public IEnumerator<Parameter> GetEnumerator() => ((IEnumerable<Parameter>)store.Read(block!, this)).GetEnumerator();
        public List<Parameter> CopyToList() => new(store.Read(block!, this));
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public bool TryReplacePhase(bool created, int value)
        {
            var field = created ? PhaseFields.Created : PhaseFields.Demolished;
            if ((editablePhases & field) == 0) return false;
            lock (store.readLock)
            {
                var phase = created ? CreatedPhase : DemolishedPhase;
                if (phase.ElementId == value) return true;
                phase = phase with { ElementId = value };
                if (created)
                {
                    CreatedPhase = phase;
                    ProductParameters = ProductParameters with { PhaseCreated = value };
                    FirstPositiveCreatedPhase = value > 0 ? value : -1;
                    if (value < 0) LocalRules |= Element.LocalParameterRules.UnresolvedCreatedPhase;
                    else LocalRules &= ~Element.LocalParameterRules.UnresolvedCreatedPhase;
                }
                else DemolishedPhase = phase;
                phaseEdits |= field;
                if (value is 0 or -1) LocalRules |= Element.LocalParameterRules.ForgePlaceholder;
                if (value == 0)
                {
                    ZeroReferences |= Parameter.ZeroReferenceKinds.Phase;
                    NeedsValueFinalization = true;
                    // Removing zero would need to recount any other contributions to those summaries.
                    editablePhases &= ~field;
                }
                if (ReferenceEquals(store.cached, block))
                    SetPhase(store.cachedParameters![phase.Index], value);
                return true;
            }
        }

        internal void ApplyPhaseEdits(Parameter[] parameters)
        {
            if ((phaseEdits & PhaseFields.Created) != 0)
                SetPhase(parameters[CreatedPhase.Index], CreatedPhase.ElementId!.Value);
            if ((phaseEdits & PhaseFields.Demolished) != 0)
                SetPhase(parameters[DemolishedPhase.Index], DemolishedPhase.ElementId!.Value);
        }

        private static void SetPhase(Parameter parameter, int value)
        {
            parameter.Value = Parameter.BoxParsedValue(value);
            parameter.StorageType = StorageType.ElementId;
        }

        public void ApplyMainModelDesignOptionName()
        {
            if (!needsMainModelName) return;
            AppendParameter(ElementBuilder.MainModelDesignOptionName());
            needsMainModelName = false;
        }

        public void ApplyEditedByDefault(string user)
        {
            if (categoryFamily.MissingEditedBy(user) is { } value)
                AppendParameter(BipHelpers.MakeBipParam(-1002067, "EDITED_BY", StorageType.String, value));
        }

        public void AppendWorkset(int value)
        {
            var parameter = ElementBuilder.WorksetParameter(value);
            AppendParameter(parameter);
            Workset = Element.WorksetParameter.Read(parameter, Count - 1);
        }

        private void AppendParameter(Parameter parameter)
        {
            try
            {
                var writer = store.outputWriter ??= new BinaryWriter(store.output, Encoding.UTF8, leaveOpen: true);
                store.WriteParameter(writer, parameter);
                AppendEncoded();
                categoryFamily.Observe(parameter);
                nameFacts.Observe(parameter);
                LocalRules |= ForgeRule(parameter);
                Count++;
            }
            finally
            {
                store.ClearOutput();
            }
        }

        public void ApplyCategoryAndFamilyDefaults(int? category, List<Parameter> additions)
        {
            categoryFamily.AddMissing(category, additions);
            if (additions.Count == 0) return;

            try
            {
                var writer = store.outputWriter ??= new BinaryWriter(store.output, Encoding.UTF8, leaveOpen: true);
                foreach (var parameter in additions) store.WriteParameter(writer, parameter);
                AppendEncoded();

                // These defaults leave the other summaries alone. Only a new option ID
                // and a new demolished phase affect values used by later archive passes.
                foreach (var parameter in additions)
                {
                    if (parameter.Id == (int)BuiltInParameter.PHASE_DEMOLISHED)
                    {
                        DemolishedPhase = ReadPhase(parameter, Count);
                        if (CanDeferPhaseEdit(parameter)) editablePhases |= PhaseFields.Demolished;
                    }
                    if (parameter.Id == (int)BuiltInParameter.DESIGN_OPTION_ID)
                        needsMainModelName = !categoryFamily.HasDesignOptionName;
                    categoryFamily.Observe(parameter);
                    nameFacts.Observe(parameter);
                    LocalRules |= ForgeRule(parameter);
                    typeParameters.Observe(parameter, Count);
                    Count++;
                }
            }
            finally
            {
                store.ClearOutput();
            }
        }

        private void AppendEncoded()
        {
            var previous = block!;
            int suffixLength = checked((int)store.output.Length);
            int length = checked(previous.Length + suffixLength);
            if (length <= capacity)
            {
                block = store.backing.Extend(previous, store.output.GetBuffer().AsSpan(0, suffixLength), capacity);
                return;
            }

            // A growing slot copies the original encoded prefix without decoding its parameters.
            store.output.SetLength(length);
            var combined = store.output.GetBuffer().AsSpan(0, length);
            combined[..suffixLength].CopyTo(combined[previous.Length..]);
            store.backing.ReadTemporarily(previous).CopyTo(combined);
            ReplaceBlock(combined);
        }

        internal void Save(ReadOnlySpan<byte> data, List<Parameter> parameters, Parameter.ZeroReferenceKinds zeroReferences,
            int firstPhase, Element.ArchivedPhaseParameter createdPhase, Element.ArchivedPhaseParameter demolishedPhase, PhaseFields editablePhases,
            Element.WorksetParameter workset, bool quantityPlaceholder, bool hasFreeHost, bool needsFinalization,
            Element.LocalParameterRules localRules, int? firstBuiltInTypeParameterValue,
            TypeParameterReferences typeParameters, int firstTypeVote, int familyTypeId, int familyAndTypeReferenceId,
            Element.ProductParameterValues productParameters, bool needsMainModelName,
            ElementBuilder.CategoryFamilyParameterState categoryFamily, Element.ParameterNameFacts nameFacts)
        {
            // An unchanged edit keeps its previous block and decoded cache entry.
            if (phaseEdits == PhaseFields.None && block != null && Count == parameters.Count && data.Length == block.Length
                && data.SequenceEqual(store.backing.ReadTemporarily(block))) return;
            ReplaceBlock(data);
            Count = parameters.Count;
            this.needsMainModelName = needsMainModelName;
            this.categoryFamily = categoryFamily;
            this.nameFacts = nameFacts;
            FamilyTypeId = familyTypeId;
            FamilyAndTypeReferenceId = familyAndTypeReferenceId;
            FirstBuiltInTypeParameterValue = firstBuiltInTypeParameterValue;
            this.typeParameters = typeParameters;
            FirstTypeVote = firstTypeVote;
            ZeroReferences = zeroReferences;
            FirstPositiveCreatedPhase = firstPhase;
            CreatedPhase = createdPhase;
            DemolishedPhase = demolishedPhase;
            this.editablePhases = editablePhases;
            phaseEdits = PhaseFields.None;
            Workset = workset;
            HasHostQuantityPlaceholder = quantityPlaceholder;
            HasFreeHostParameter = hasFreeHost;
            NeedsValueFinalization = needsFinalization;
            LocalRules = localRules;
            ProductParameters = productParameters;
        }

        private void ReplaceBlock(ReadOnlySpan<byte> data)
        {
            if (block != null && data.Length <= capacity)
            {
                block = store.backing.Overwrite(block.Offset, data, capacity);
                return;
            }

            // Grow geometrically so repeated edits keep one slot while they fit.
            int nextCapacity = (int)Math.Min((uint)int.MaxValue, BitOperations.RoundUpToPowerOf2((uint)Math.Max(256, data.Length)));
            var previous = block;
            block = store.Allocate(data, nextCapacity);
            if (previous != null) store.Release(previous.Offset, capacity);
            capacity = nextCapacity;
        }
    }

    private void WriteValue(BinaryWriter writer, object? value)
    {
        switch (value)
        {
            case null: writer.Write((byte)ValueKind.None); break;
            case int number: writer.Write((byte)ValueKind.Integer); writer.Write(number); break;
            case double number: writer.Write((byte)ValueKind.Double); writer.Write(number); break;
            case string text: WriteParameterText(writer, text); break;
            case bool flag: writer.Write((byte)ValueKind.Boolean); writer.Write(flag); break;
            default: throw new InvalidDataException("Unsupported archived parameter value.");
        }
    }

    private void WriteParameterText(BinaryWriter writer, string value)
    {
        if (!textIds.TryGetValue(value, out int index))
        {
            if (value.Length > TextLengthLimit || texts.Count == TextLimit)
            {
                writer.Write((byte)ValueKind.Text);
                WriteText(writer, value);
                return;
            }

            index = texts.Count;
            texts.Add(value);
            textIds.Add(value, index);
        }

        writer.Write((byte)ValueKind.SharedText);
        writer.Write7BitEncodedInt(index);
        SavedTextBytes += sizeof(int) + value.Length * sizeof(char) - (index < 128 ? 1 : 2);
    }

    private object? ReadValue(ref ParameterArchiveReader reader) => (ValueKind)reader.ReadByte() switch
    {
        ValueKind.None => null,
        ValueKind.Integer => Parameter.BoxParsedValue(reader.ReadInt32()),
        ValueKind.Double => Parameter.BoxParsedValue(reader.ReadDouble()),
        ValueKind.Text => reader.ReadText(),
        ValueKind.SharedText => texts[reader.Read7BitEncodedInt()],
        ValueKind.Boolean => reader.ReadBoolean(),
        _ => throw new InvalidDataException("Unknown archived parameter value."),
    };

    private static void WriteText(BinaryWriter writer, string? value)
    {
        writer.Write(value?.Length ?? -1);
        if (value != null) writer.Write(MemoryMarshal.AsBytes(value.AsSpan()));
    }

}
