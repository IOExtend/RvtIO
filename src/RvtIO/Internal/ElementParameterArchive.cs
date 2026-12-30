using System.Collections;
using System.Numerics;
using System.Runtime.InteropServices;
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

    // The high bit of the first byte selects a two-byte reference. A slot is assigned once:
    // older lists can still refer to it after a collision or a later edit of the same built-in.
    private const int TemplateFlag = 0x80;
    private readonly Parameter.ArchiveTemplate?[] templates = new Parameter.ArchiveTemplate[1 << 15];

    private enum ValueKind : byte { None, Integer, Double, Text, Boolean, SharedText }

    [Flags]
    private enum ParameterFlags : byte
    {
        ReadOnly = 1, Approximate = 2, Missing = 4, ResolvedZero = 8, Native = 16, Metadata = 32, SharedMetadata = 64,
    }

    // The flag byte is full (its high bit marks a template) and most parameters have no extra byte, so this one is stored with
    // the storage type, which needs three bits.
    private const int MeasuredStorageFlag = 8;

    // A header with SharedMetadata and without Metadata marks the flags that need the extra byte. When the two are
    // set, Metadata is followed by SharedMetadata as before.
    [Flags]
    private enum ExtendedFlags : byte
    {
        NativeValue = 1, ReplacedNativeValue = 2, Metadata = 4, SharedMetadata = 8,
    }

    private static bool IsExtended(ParameterFlags flags) =>
        (flags & ParameterFlags.SharedMetadata) != 0 && (flags & ParameterFlags.Metadata) == 0;

    private readonly record struct FamilyLevel(int Index, int Id, bool Edited = false);

    private enum DimensionValue : byte { Absent, Other, Double }

    [Flags]
    private enum PhaseFields : byte { None = 0, Created = 1, Demolished = 2 }

    private const Element.LocalParameterRules ForgeRules =
        Element.LocalParameterRules.MissingForgeId | Element.LocalParameterRules.ForgePlaceholder;

    private record struct TypeParameterReferences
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

    // What a list keeps about its encoded parameters apart from the encoding itself. The values are those the parameters give, so
    // the lists of elements of one kind hold equal values; they share one SharedFacts. The equality of this struct is the
    // compiler's, over every field: a field added here is compared without further change.
    private record struct FactValues
    {
        internal bool NeedsMainModelName;
        internal ElementBuilder.CategoryFamilyParameterState CategoryFamily;
        internal Element.ParameterNameFacts NameFacts;
        internal TypeParameterReferences TypeParameters;
        internal PhaseFields EditablePhases;
        // Keep updates separate from the encoded page until a full list edit writes it back.
        internal PhaseFields PhaseEdits;
        internal FamilyLevel Level;
        internal int FamilyTypeId;
        internal int FamilyAndTypeReferenceId;
        internal int? FirstBuiltInTypeParameterValue;
        internal int FirstTypeVote;
        internal Parameter.ZeroReferenceKinds ZeroReferences;
        internal int FirstPositiveCreatedPhase;
        internal Element.ArchivedPhaseParameter CreatedPhase;
        internal Element.ArchivedPhaseParameter DemolishedPhase;
        internal Element.WorksetParameter Workset;
        internal bool HasHostQuantityPlaceholder;
        internal bool HasFreeHostParameter;
        internal bool NeedsValueFinalization;
        internal Element.LocalParameterRules LocalRules;
        internal Element.ProductParameterValues ProductParameters;
    }

    // Equal values held once, with the number of lists that hold them. A list that changes a value takes the shared object of the
    // new value and gives up the old one; the object nobody holds leaves the table.
    private sealed class SharedFacts
    {
        internal static readonly SharedFacts Empty = new();
        // Only the probe changes its values. Entries keep their hash through insertion and removal.
        internal FactValues Values;
        internal int Hash;
        internal int Users;
    }

    private sealed class SharedFactsComparer : IEqualityComparer<SharedFacts>
    {
        public bool Equals(SharedFacts? x, SharedFacts? y) => x!.Values.Equals(y!.Values);
        public int GetHashCode(SharedFacts facts) => facts.Hash;
    }

    private readonly HashSet<SharedFacts> sharedFacts = new(new SharedFactsComparer());
    // Looks up values without a new object; used only under factsLock.
    private readonly SharedFacts factsProbe = new();
    private readonly object factsLock = new();

    private SharedFacts Share(SharedFacts previous, FactValues values)
    {
        int hash = values.GetHashCode();
        lock (factsLock)
        {
            factsProbe.Values = values;
            factsProbe.Hash = hash;
            if (!sharedFacts.TryGetValue(factsProbe, out var shared))
            {
                shared = new SharedFacts { Values = values, Hash = hash };
                sharedFacts.Add(shared);
            }
            shared.Users++;
            if (!ReferenceEquals(previous, SharedFacts.Empty) && --previous.Users == 0) sharedFacts.Remove(previous);
            return shared;
        }
    }

    // The design option, editor and workset passes add the same few built-ins to many lists.
    // Keep short, identical tails once instead of extending a scratch slot for each addition.
    private sealed class DefaultTail(int count, byte[] bytes, int typeBytes)
    {
        internal readonly int Count = count;
        internal readonly byte[] Bytes = bytes;
        internal readonly int TypeBytes = typeBytes;
    }
    private readonly Dictionary<(DefaultTail? Previous, int Id, object? Value), DefaultTail> defaultTails = new();

    private DefaultTail? ShareDefaults(DefaultTail? previous, Parameter parameter, ReadOnlySpan<byte> bytes)
    {
        // The fixed type prefix is already shared. Apply the existing limit only
        // to the short design option, workset and editor fields following it.
        int typeBytes = previous?.TypeBytes ?? 0;
        if (parameter.Id >= 0 || bytes.Length - typeBytes > 64) return null;
        var key = (previous, parameter.Id, parameter.Value);
        if (defaultTails.TryGetValue(key, out var tail))
            return bytes.SequenceEqual(tail.Bytes) ? tail : null;
        if (defaultTails.Count >= 4096) return null;
        tail = new DefaultTail((previous?.Count ?? 0) + 1, bytes.ToArray(), typeBytes);
        defaultTails.Add(key, tail);
        return tail;
    }

    // A mask selects an ordered subset of the fixed common defaults. Its encoded bytes
    // can only be reused in this archive, which owns the template and definition tables.
    private readonly Dictionary<uint, DefaultTail> typeDefaults = new();

    private DefaultTail? ShareTypeDefaults(uint mask, ReadOnlySpan<Parameter> additions)
    {
        if (typeDefaults.TryGetValue(mask, out var tail)) return tail;
        if (typeDefaults.Count >= 4096) return null;
        int count = BitOperations.PopCount(mask);
        foreach (var parameter in additions[^count..]) WriteParameter(output, parameter);
        tail = new DefaultTail(count, output.Written.ToArray(), output.Length);
        output.Reset();
        typeDefaults.Add(mask, tail);
        return tail;
    }

    private readonly ParameterArchiveWriter output = new();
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

    private Func<List<Parameter>, IReadOnlyList<Parameter>?, IReadOnlyList<Parameter>?>? storeParameters;

    internal void Archive(Element element) => element.ArchiveParameters(storeParameters ??= Store);

    private PartitionChunks.Chunk Allocate(ReadOnlySpan<byte> data, int capacity)
    {
        if (!freeSlots.TryGetValue(capacity, out var slots) || !slots.TryPop(out long offset))
        {
            int padding = capacity - data.Length;
            if (padding > 0 && padding <= PartitionChunks.Backing.SmallPaddingBytes
                && capacity <= output.Capacity)
            {
                var slot = output.Buffer[..capacity];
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

        var zeroReferences = Parameter.ZeroReferenceKinds.None;
        int firstPhase = -1;
        Element.ArchivedPhaseParameter createdPhase = new(-1, null), demolishedPhase = new(-1, null);
        var editablePhases = PhaseFields.None;
        var level = new FamilyLevel(-1, 0);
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
                case BuiltInParameter.FAMILY_LEVEL_PARAM when level.Index < 0:
                    // Only the first occurrence counts. Restrict edits to references whose replacement
                    // cannot change any zero, unit, Forge placeholder or definition-name facts.
                    bool editable = parameter.StorageType == StorageType.ElementId && !parameter.HasResolvedZeroElementId
                        && string.IsNullOrEmpty(parameter.ForgeId) && parameter.DefinitionName == "FAMILY_LEVEL_PARAM";
                    level = new(index, editable && parameter.Value is int id ? id : 0);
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
            needsFinalization |= NeedsFinalization(parameter);
            WriteParameter(output, parameter);
        }
        var encoded = output.Written;
        var archived = previous is ParameterList prior && ReferenceEquals(prior.Owner, this)
            ? prior : new ParameterList(this);
        if (hasWallStructuralSignal && hasWallStructuralUsage) localRules |= Element.LocalParameterRules.WallStructuralUsage;
        if (hasPositiveLevel && !validWallBase) localRules |= Element.LocalParameterRules.WallBaseConstraint;
        if (hasScheduleLevelSource && !hasScheduleLevel) localRules |= Element.LocalParameterRules.ScheduleLevel;
        if (NeedsOtherDimension(height, panelHeight) || NeedsOtherDimension(width, panelWidth))
            localRules |= Element.LocalParameterRules.PanelDimensions;
        archived.Save(encoded, parameters, zeroReferences, firstPhase, createdPhase, demolishedPhase, editablePhases, workset,
            quantityPlaceholder, hasFreeHost, needsFinalization, localRules, firstBuiltInTypeParameterValue,
            level, typeParameters, firstTypeVote, familyTypeId, familyAndTypeReferenceId,
            new(productPhase, exportToIfc, exportTypeToIfc), isMainModel && !hasDesignOptionName, categoryFamily, nameFacts);
        output.Reset();
        return archived;
    }

    private static bool NeedsFinalization(Parameter parameter) =>
        parameter.StorageType == StorageType.Double || parameter.HasResolvedZeroElementId
        || (parameter.StorageType == StorageType.ElementId && parameter.Value is 0);

    private void WriteParameter(ParameterArchiveWriter writer, Parameter parameter)
    {
        if (parameter.Id < 0)
        {
            int slot = parameter.Id & (templates.Length - 1);
            var template = templates[slot] ??= Parameter.ArchiveTemplate.Capture(parameter);
            if (template != null && template.Matches(parameter))
            {
                writer.Write((byte)(TemplateFlag | (slot >> 8)));
                writer.Write((byte)slot);
                return;
            }
        }

        var metadata = parameter.SupplementalMetadata;
        int metadataIndex = metadata == null ? -1 : SharedMetadataIndex(metadata);
        ParameterFlags flags = 0;
        if (parameter.IsReadOnly) flags |= ParameterFlags.ReadOnly;
        if (parameter.IsApproximate) flags |= ParameterFlags.Approximate;
        if (parameter.HasNoRevitValue) flags |= ParameterFlags.Missing;
        if (parameter.HasResolvedZeroElementId) flags |= ParameterFlags.ResolvedZero;
        if (parameter.FromNativeFields) flags |= ParameterFlags.Native;
        bool extended = parameter.EqualsNativeFields || parameter.ReplacesNativeFields;
        if (extended)
        {
            // The extra byte carries the new flags and the metadata state the header cannot hold.
            flags |= ParameterFlags.SharedMetadata;
            writer.Write((byte)flags);
            ExtendedFlags extra = 0;
            if (parameter.EqualsNativeFields) extra |= ExtendedFlags.NativeValue;
            if (parameter.ReplacesNativeFields) extra |= ExtendedFlags.ReplacedNativeValue;
            if (metadata != null) extra |= ExtendedFlags.Metadata;
            if (metadataIndex >= 0) extra |= ExtendedFlags.SharedMetadata;
            writer.Write((byte)extra);
        }
        else
        {
            if (metadata != null) flags |= ParameterFlags.Metadata;
            if (metadataIndex >= 0) flags |= ParameterFlags.SharedMetadata;
            writer.Write((byte)flags);
        }
        writer.Write(parameter.Id);
        writer.Write7BitEncodedInt((int)parameter.StorageType | (parameter.IsMeasuredOnSolids ? MeasuredStorageFlag : 0));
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

    internal static bool TryDeferDisplayUnits(Element element, Parameter.ZeroReferenceKinds relevant,
        Func<Parameter, Parameter.Metadata?> unitChange)
    {
        if (element.ReadParameters is not ParameterList list || (list.ZeroReferences & relevant) != 0) return false;
        list.DeferDisplayUnits(unitChange);
        return true;
    }

    private Parameter.ArchiveTemplate ReadTemplate(byte header, ref ParameterArchiveReader reader)
    {
        int slot = ((header & (TemplateFlag - 1)) << 8) | reader.ReadByte();
        return templates[slot] ?? throw new InvalidDataException("Unknown archived parameter template.");
    }

    private Parameter[] Read(PartitionChunks.Chunk block, ParameterList list)
    {
        lock (readLock)
        {
            if (ReferenceEquals(cached, block)) return cachedParameters!;
            var reader = new ParameterArchiveReader(backing.ReadTemporarily(block));
            var parameters = new Parameter[list.Count];
            int storedCount = list.StoredCount;
            for (int i = 0; i < parameters.Length; i++)
            {
                if (i == storedCount) reader = new ParameterArchiveReader(list.Tail!.Bytes);
                byte header = reader.ReadByte();
                if ((header & TemplateFlag) != 0)
                {
                    var restored = ReadTemplate(header, ref reader).Create();
                    if (restored.StorageType == StorageType.Double && list.UnitChange?.Invoke(restored) is { } display)
                        restored.SetDisplayUnits(display);
                    parameters[i] = restored;
                    continue;
                }
                var flags = (ParameterFlags)header;
                bool equalsNative = false, replacesNative = false;
                if (IsExtended(flags))
                {
                    var extra = (ExtendedFlags)reader.ReadByte();
                    flags &= ~ParameterFlags.SharedMetadata;
                    if ((extra & ExtendedFlags.Metadata) != 0) flags |= ParameterFlags.Metadata;
                    if ((extra & ExtendedFlags.SharedMetadata) != 0) flags |= ParameterFlags.SharedMetadata;
                    equalsNative = (extra & ExtendedFlags.NativeValue) != 0;
                    replacesNative = (extra & ExtendedFlags.ReplacedNativeValue) != 0;
                }
                int id = reader.ReadInt32();
                int storage = reader.Read7BitEncodedInt();
                var storageType = (StorageType)(storage & ~MeasuredStorageFlag);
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
                parameter.IsMeasuredOnSolids = (storage & MeasuredStorageFlag) != 0;
                parameter.EqualsNativeFields = equalsNative;
                parameter.ReplacesNativeFields = replacesNative;
                parameters[i] = parameter;
                if ((flags & ParameterFlags.Metadata) != 0)
                    parameter.RestoreSupplementalMetadata((flags & ParameterFlags.SharedMetadata) != 0
                        ? sharedMetadata[reader.Read7BitEncodedInt()] : ReadMetadata(ref reader));
                if (storageType == StorageType.Double && list.UnitChange?.Invoke(parameter) is { } units)
                    parameter.SetDisplayUnits(units);
            }
            list.ApplyDeferredEdits(parameters);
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

    private void ScanIds(ReadOnlySpan<byte> data, int count, HashSet<int>? missing,
        Dictionary<int, int>? builtIns = null, int start = 0)
    {
        var reader = new ParameterArchiveReader(data);
        for (int index = 0; index < count; index++)
        {
            byte header = reader.ReadByte();
            if ((header & TemplateFlag) != 0)
            {
                var template = ReadTemplate(header, ref reader);
                builtIns?.TryAdd(template.Id, start + index);
                continue;
            }
            var flags = (ParameterFlags)header;
            if (IsExtended(flags))
            {
                var extra = (ExtendedFlags)reader.ReadByte();
                flags &= ~ParameterFlags.SharedMetadata;
                if ((extra & ExtendedFlags.Metadata) != 0) flags |= ParameterFlags.Metadata;
                if ((extra & ExtendedFlags.SharedMetadata) != 0) flags |= ParameterFlags.SharedMetadata;
            }
            int id = reader.ReadInt32();
            if (id < 0) builtIns?.TryAdd(id, start + index);
            else if (id > 0 && missing != null && missing.Remove(id) && missing.Count == 0) return;
            reader.Read7BitEncodedInt();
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

    private void WriteDefinition(ParameterArchiveWriter writer, (int Id, string? Name, string? BuiltIn)? fields)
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
        internal DefaultTail? Tail { get; private set; }
        internal int StoredCount => Count - (Tail?.Count ?? 0);
        private SharedFacts facts = SharedFacts.Empty;
        internal Func<Parameter, Parameter.Metadata?>? UnitChange { get; private set; }

        internal void DeferDisplayUnits(Func<Parameter, Parameter.Metadata?> unitChange)
        {
            lock (store.readLock)
            {
                UnitChange = unitChange;
                InvalidateCache();
            }
        }

        private void InvalidateCache()
        {
            if (!ReferenceEquals(store.cached, block)) return;
            store.cached = null;
            store.cachedParameters = null;
        }

        internal ElementParameterArchive Owner => store;
        public int Count { get; private set; }
        public int FamilyNameReferenceId => facts.Values.CategoryFamily.FamilyNameReferenceId;
        public bool HasFamilyParameter => facts.Values.CategoryFamily.HasFamilyParameter;
        public Element.ParameterNameFacts NameFacts => facts.Values.NameFacts;
        public int FamilyTypeId => facts.Values.FamilyTypeId;
        public int FamilyAndTypeReferenceId => facts.Values.FamilyAndTypeReferenceId;
        public int? FirstBuiltInTypeParameterValue => facts.Values.FirstBuiltInTypeParameterValue;
        public Element.TypeParameterReference ReadTypeParameterReference(BuiltInParameter id) => facts.Values.TypeParameters.Find(id);
        public int FirstTypeVote => facts.Values.FirstTypeVote;
        public Parameter.ZeroReferenceKinds ZeroReferences => facts.Values.ZeroReferences;
        public int FirstPositiveCreatedPhase => facts.Values.FirstPositiveCreatedPhase;
        public Element.ArchivedPhaseParameter CreatedPhase => facts.Values.CreatedPhase;
        public Element.ArchivedPhaseParameter DemolishedPhase => facts.Values.DemolishedPhase;
        public Element.WorksetParameter Workset => facts.Values.Workset;
        public bool HasHostQuantityPlaceholder => facts.Values.HasHostQuantityPlaceholder;
        public bool HasFreeHostParameter => facts.Values.HasFreeHostParameter;
        public bool NeedsValueFinalization => facts.Values.NeedsValueFinalization;
        public Element.LocalParameterRules LocalRules => facts.Values.LocalRules;
        public Element.ProductParameterValues ProductParameters => facts.Values.ProductParameters;
        // Only negative built-ins can be kept in the shared tail.
        public void RemovePresentPositiveParameterIds(HashSet<int> ids) =>
            store.ScanIds(store.backing.ReadTemporarily(block!), StoredCount, ids);

        public bool TryIndexBuiltIns(Dictionary<int, int> firstIndex)
        {
            // A deferred unit conversion covers the original parameters only.
            if (UnitChange != null) return false;
            int count = StoredCount;
            store.ScanIds(store.backing.ReadTemporarily(block!), count, null, firstIndex);
            if (Tail != null) store.ScanIds(Tail.Bytes, Tail.Count, null, firstIndex, count);
            return true;
        }

        public Parameter this[int index] => store.Read(block!, this)[index];
        public IEnumerator<Parameter> GetEnumerator() => ((IEnumerable<Parameter>)store.Read(block!, this)).GetEnumerator();
        public List<Parameter> CopyToList() => new(store.Read(block!, this));
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public int? EditableFamilyLevel => UnitChange == null && facts.Values.Level.Id != 0 ? facts.Values.Level.Id : null;

        public void ReplaceFamilyLevel(int value)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            lock (store.readLock)
            {
                if (EditableFamilyLevel == null) throw new InvalidOperationException("No editable family level.");
                var values = facts.Values;
                values.Level = values.Level with { Id = value, Edited = true };
                facts = store.Share(facts, values);
                if (ReferenceEquals(store.cached, block))
                    store.cachedParameters![values.Level.Index].Value = Parameter.BoxParsedValue(value);
            }
        }

        public bool TryReplacePhase(bool created, int value)
        {
            var field = created ? PhaseFields.Created : PhaseFields.Demolished;
            if ((facts.Values.EditablePhases & field) == 0) return false;
            lock (store.readLock)
            {
                var values = facts.Values;
                var phase = created ? values.CreatedPhase : values.DemolishedPhase;
                if (phase.ElementId == value) return true;
                phase = phase with { ElementId = value };
                if (created)
                {
                    values.CreatedPhase = phase;
                    values.ProductParameters = values.ProductParameters with { PhaseCreated = value };
                    values.FirstPositiveCreatedPhase = value > 0 ? value : -1;
                    if (value < 0) values.LocalRules |= Element.LocalParameterRules.UnresolvedCreatedPhase;
                    else values.LocalRules &= ~Element.LocalParameterRules.UnresolvedCreatedPhase;
                }
                else values.DemolishedPhase = phase;
                values.PhaseEdits |= field;
                if (value is 0 or -1) values.LocalRules |= Element.LocalParameterRules.ForgePlaceholder;
                if (value == 0)
                {
                    values.ZeroReferences |= Parameter.ZeroReferenceKinds.Phase;
                    values.NeedsValueFinalization = true;
                    // Removing zero would need to recount any other contributions to those summaries.
                    values.EditablePhases &= ~field;
                }
                facts = store.Share(facts, values);
                if (ReferenceEquals(store.cached, block))
                    SetPhase(store.cachedParameters![phase.Index], value);
                return true;
            }
        }

        internal void ApplyDeferredEdits(Parameter[] parameters)
        {
            var values = facts.Values;
            if (values.Level.Edited) parameters[values.Level.Index].Value = Parameter.BoxParsedValue(values.Level.Id);
            if ((values.PhaseEdits & PhaseFields.Created) != 0)
                SetPhase(parameters[values.CreatedPhase.Index], values.CreatedPhase.ElementId!.Value);
            if ((values.PhaseEdits & PhaseFields.Demolished) != 0)
                SetPhase(parameters[values.DemolishedPhase.Index], values.DemolishedPhase.ElementId!.Value);
        }

        private static void SetPhase(Parameter parameter, int value)
        {
            parameter.Value = Parameter.BoxParsedValue(value);
            parameter.StorageType = StorageType.ElementId;
        }

        public void ApplyMainModelDesignOptionName()
        {
            if (facts.Values.NeedsMainModelName)
                AppendParameter(ElementBuilder.MainModelDesignOptionName());
        }

        public void ApplyEditedByDefault(string user)
        {
            if (facts.Values.CategoryFamily.MissingEditedBy(user) is { } value)
                AppendParameter(BipHelpers.MakeBipParam(-1002067, "EDITED_BY", StorageType.String, value));
        }

        public void AppendWorkset(int value) => AppendParameter(ElementBuilder.WorksetParameter(value));

        private void AppendParameter(Parameter parameter)
        {
            try
            {
                if (Tail != null) store.output.Write(Tail.Bytes);
                store.WriteParameter(store.output, parameter);
                if (store.ShareDefaults(Tail, parameter, store.output.Written) is { } tail)
                {
                    Tail = tail;
                    InvalidateCache();
                }
                else
                {
                    AppendEncoded();
                    Tail = null;
                }
                var values = facts.Values;
                values.CategoryFamily.Observe(parameter);
                values.NameFacts.Observe(parameter);
                values.LocalRules |= ForgeRule(parameter);
                if (parameter.Id == (int)BuiltInParameter.DESIGN_OPTION_PARAM)
                    values.NeedsMainModelName = false;
                else if (parameter.Id == (int)BuiltInParameter.ELEM_PARTITION_PARAM)
                    values.Workset = Element.WorksetParameter.Read(parameter, Count);
                facts = store.Share(facts, values);
                Count++;
            }
            finally
            {
                store.output.Reset();
            }
        }

        public void ApplyCategoryAndFamilyDefaults(int? category, List<Parameter> additions)
        {
            facts.Values.CategoryFamily.AddMissing(category, additions);
            AppendDefaults(CollectionsMarshal.AsSpan(additions));
        }

        public bool? HasGeometryParameter(int id) =>
            UnitChange == null ? facts.Values.CategoryFamily.HasGeometryParameter(id) : null;

        public void AppendDefaults(ReadOnlySpan<Parameter> all, uint commonDefaults = 0)
        {
            if (all.IsEmpty) return;

            try
            {
                var shared = commonDefaults == 0 ? null : store.ShareTypeDefaults(commonDefaults, all);
                if (Tail != null) store.output.Write(Tail.Bytes);
                foreach (var parameter in all[..(all.Length - (shared?.Count ?? 0))])
                    store.WriteParameter(store.output, parameter);
                if (store.output.Length != 0) AppendEncoded();
                else InvalidateCache();
                Tail = shared;

                // These passes append only missing IDs. Named references may already
                // exist under a different ID and retain their original precedence.
                var values = facts.Values;
                foreach (var parameter in all)
                {
                    values.ZeroReferences |= parameter.ClassifyZeroReference();
                    values.NeedsValueFinalization |= NeedsFinalization(parameter);
                    if (parameter.Id == (int)BuiltInParameter.INSTANCE_FREE_HOST_PARAM)
                        values.HasFreeHostParameter = true;
                    if (parameter.Id == (int)BuiltInParameter.SCHEDULE_LEVEL_PARAM)
                        values.LocalRules &= ~Element.LocalParameterRules.ScheduleLevel;
                    if (parameter.Id == (int)BuiltInParameter.PHASE_CREATED)
                    {
                        values.CreatedPhase = ReadPhase(parameter, Count);
                        if (CanDeferPhaseEdit(parameter)) values.EditablePhases |= PhaseFields.Created;
                        values.ProductParameters = values.ProductParameters with { PhaseCreated = parameter.Value as int? };
                        if (parameter.Value is int phase)
                        {
                            if (phase < 0) values.LocalRules |= Element.LocalParameterRules.UnresolvedCreatedPhase;
                            else if (phase > 0) values.FirstPositiveCreatedPhase = phase;
                        }
                    }
                    if (parameter.Id == (int)BuiltInParameter.PHASE_DEMOLISHED)
                    {
                        values.DemolishedPhase = ReadPhase(parameter, Count);
                        if (CanDeferPhaseEdit(parameter)) values.EditablePhases |= PhaseFields.Demolished;
                    }
                    if (parameter.Id == (int)BuiltInParameter.DESIGN_OPTION_ID)
                        values.NeedsMainModelName = !values.CategoryFamily.HasDesignOptionName;
                    values.CategoryFamily.Observe(parameter);
                    values.NameFacts.Observe(parameter);
                    values.LocalRules |= ForgeRule(parameter);
                    values.TypeParameters.Observe(parameter, Count);
                    if (parameter.Id is -1002050 or -1002052 or -1002000 && parameter.Value is int typeId && typeId > 0)
                    {
                        if (parameter.Id == -1002050)
                        {
                            values.FirstBuiltInTypeParameterValue = typeId;
                            if (values.FamilyTypeId < 0) values.FamilyTypeId = typeId;
                        }
                        if (parameter.Id != -1002000 && values.FamilyAndTypeReferenceId < 0)
                            values.FamilyAndTypeReferenceId = typeId;
                        if (values.FirstTypeVote < 0 && typeId > 1000) values.FirstTypeVote = typeId;
                    }
                    Count++;
                }
                facts = store.Share(facts, values);
            }
            finally
            {
                store.output.Reset();
            }
        }

        private void AppendEncoded()
        {
            var previous = block!;
            int suffixLength = store.output.Length;
            int length = checked(previous.Length + suffixLength);
            if (length <= capacity)
            {
                block = store.backing.Extend(previous, store.output.Written, capacity);
                return;
            }

            // A growing slot copies the original encoded prefix without decoding its parameters.
            store.output.Reserve(previous.Length);
            var combined = store.output.Written;
            combined[..suffixLength].CopyTo(combined[previous.Length..]);
            store.backing.ReadTemporarily(previous).CopyTo(combined);
            ReplaceBlock(combined);
        }

        internal void Save(ReadOnlySpan<byte> data, List<Parameter> parameters, Parameter.ZeroReferenceKinds zeroReferences,
            int firstPhase, Element.ArchivedPhaseParameter createdPhase, Element.ArchivedPhaseParameter demolishedPhase, PhaseFields editablePhases,
            Element.WorksetParameter workset, bool quantityPlaceholder, bool hasFreeHost, bool needsFinalization,
            Element.LocalParameterRules localRules, int? firstBuiltInTypeParameterValue,
            FamilyLevel level, TypeParameterReferences typeParameters, int firstTypeVote, int familyTypeId, int familyAndTypeReferenceId,
            Element.ProductParameterValues productParameters, bool needsMainModelName,
            ElementBuilder.CategoryFamilyParameterState categoryFamily, Element.ParameterNameFacts nameFacts)
        {
            // An unchanged edit keeps its previous block and decoded cache entry.
            if (UnitChange == null && !facts.Values.Level.Edited && facts.Values.PhaseEdits == PhaseFields.None && block != null
                && Count == parameters.Count && data.Length - (Tail?.Bytes.Length ?? 0) == block.Length
                && (Tail == null || data[block.Length..].SequenceEqual(Tail.Bytes))
                && data[..block.Length].SequenceEqual(store.backing.ReadTemporarily(block))) return;
            ReplaceBlock(data);
            Tail = null;
            UnitChange = null;
            Count = parameters.Count;
            facts = store.Share(facts, new FactValues
            {
                NeedsMainModelName = needsMainModelName,
                CategoryFamily = categoryFamily,
                NameFacts = nameFacts,
                TypeParameters = typeParameters,
                EditablePhases = editablePhases,
                PhaseEdits = PhaseFields.None,
                Level = level,
                FamilyTypeId = familyTypeId,
                FamilyAndTypeReferenceId = familyAndTypeReferenceId,
                FirstBuiltInTypeParameterValue = firstBuiltInTypeParameterValue,
                FirstTypeVote = firstTypeVote,
                ZeroReferences = zeroReferences,
                FirstPositiveCreatedPhase = firstPhase,
                CreatedPhase = createdPhase,
                DemolishedPhase = demolishedPhase,
                Workset = workset,
                HasHostQuantityPlaceholder = quantityPlaceholder,
                HasFreeHostParameter = hasFreeHost,
                NeedsValueFinalization = needsFinalization,
                LocalRules = localRules,
                ProductParameters = productParameters,
            });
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

    private void WriteValue(ParameterArchiveWriter writer, object? value)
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

    private void WriteParameterText(ParameterArchiveWriter writer, string value)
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

    private static void WriteText(ParameterArchiveWriter writer, string? value)
    {
        writer.Write(value?.Length ?? -1);
        if (value != null) writer.Write(MemoryMarshal.AsBytes(value.AsSpan()));
    }

}
