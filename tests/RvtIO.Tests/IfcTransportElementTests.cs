using System.Text.RegularExpressions;
using RvtIO.Geometry;
using RvtIO.Ifc;
using RvtIO.Model;
using Xunit;

namespace RvtIO.Tests;

public class IfcTransportElementTests
{
    private const int PhaseId = 7;
    private const int VerticalCirculationCategoryId = -2001052;

    private static GeometryData BoxGeo()
    {
        double[][] pts = [[0, 0, 0], [4, 0, 0], [4, 3, 0], [0, 3, 0], [0, 0, 8], [4, 0, 8], [4, 3, 8], [0, 3, 8]];
        int[][] faces = [[0, 3, 2, 1], [4, 5, 6, 7], [0, 1, 5, 4], [1, 2, 6, 5], [2, 3, 7, 6], [3, 0, 4, 7]];
        return new GeometryData
        {
            BoundingBox = [0, 0, 0, 4, 3, 8],
            Faces = faces.Select(idx => new GeoFace { OuterVertices = idx.Select(k => pts[k]).ToList() }).ToList(),
            BrepSolids = [new GeoBrepSolid { IsClosed = true, FaceIndices = [0, 1, 2, 3, 4, 5] }],
        };
    }

    private static RevitFileInfo Document(params Element[] extra)
    {
        var info = new RevitFileInfo { SerializedProjectPhaseIds = [PhaseId] };
        info.Elements.Add(new Element { Id = PhaseId, CategoryId = -2000112, Name = "New Construction", NativeRootClassName = "ProjectPhase" });
        info.Elements.Add(new Element
        {
            Id = 10, Name = "Level 1", IsNativeLevel = true,
            SerializedFamilyId = -1, SerializedUnplacedOwnerId = -1, SerializedOwnerDbViewId = -1,
            Parameters =
            [
                new Parameter { Id = -1007102, StorageType = StorageType.Double, Value = 0.0 },
                new Parameter { Id = -1007111, StorageType = StorageType.Integer, Value = 1 },
            ],
        });
        info.Elements.AddRange(extra);
        return info;
    }

    private static Element TypeSymbol(int id, string name, string familyName, Guid? exportId = null) => new()
    {
        Id = id,
        TypeId = -1,
        CategoryId = VerticalCirculationCategoryId,
        Category = "OST_VerticalCirculation",
        Name = name,
        FamilyName = familyName,
        SerializedExportId = exportId,
    };

    private static Element TransportInstance(int id, int typeId, string name, string familyName, Guid? exportId = null,
        int categoryId = VerticalCirculationCategoryId) => new()
    {
        Id = id,
        TypeId = typeId,
        CategoryId = categoryId,
        Category = ((RvtIO.BuiltIns.BuiltInCategory)categoryId).ToString(),
        Name = name,
        FamilyName = familyName,
        SerializedExportId = exportId,
        SerializedCreatedPhaseId = PhaseId,
        SerializedDemolishedPhaseId = -1,
        References = [PhaseId],
        Parameters =
        [
            new Parameter { Id = -1002050, Value = typeId, StorageType = StorageType.ElementId, Definition = new Definition { Id = -1002050, Name = "ELEM_TYPE_PARAM" } },
            new Parameter { Id = -1012100, Value = PhaseId, StorageType = StorageType.ElementId },
        ],
        BoundingBox = [0, 0, 0, 4, 3, 8],
        Geometry = BoxGeo(),
    };

    private static string Export(RevitFileInfo info, IfcExporter? exporter = null)
    {
        string path = Path.Combine(Path.GetTempPath(), $"rvtio-transport-{Guid.NewGuid():N}.ifc");
        try
        {
            (exporter ?? new IfcExporter { Profile = IfcProfile.Current }).Export(info, path);
            return File.ReadAllText(path).Replace("\r\n", "\n");
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void VerticalCirculation_ExportsAsIfcTransportElementAndTypeWithCommonPsetInCurrent()
    {
        var typeGuid = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var inst1Guid = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var inst2Guid = Guid.Parse("bbbbbbbb-cccc-dddd-eeee-ffffffffffff");
        var doc = Document(
            TypeSymbol(200, "Passenger Lift", "Lift Family", typeGuid),
            TransportInstance(101, 200, "Passenger Lift", "Lift Family", inst1Guid),
            TransportInstance(102, 200, "Passenger Lift", "Lift Family", inst2Guid));

        string ifc = Export(doc);

        Assert.DoesNotContain("=IFCBUILDINGELEMENTPROXY(", ifc);
        Assert.DoesNotContain("=IFCBUILDINGELEMENTPROXYTYPE(", ifc);
        Assert.DoesNotContain("Pset_BuildingElementProxyCommon", ifc);

        var elements = Regex.Matches(ifc, @"^#(\d+)=IFCTRANSPORTELEMENT\(([^\r\n]*)\);$", RegexOptions.Multiline);
        Assert.Equal(2, elements.Count);
        foreach (Match match in elements)
            Assert.Matches(@",'10[12]',\.ELEVATOR\.,\$,\$$", match.Groups[2].Value);

        Assert.Contains($"'{IfcGuid.ToIfcGuid(inst1Guid)}'", elements[0].Groups[2].Value);
        Assert.Contains($"'{IfcGuid.ToIfcGuid(inst2Guid)}'", elements[1].Groups[2].Value);

        var typeMatch = Assert.Single(Regex.Matches(ifc, @"^#(\d+)=IFCTRANSPORTELEMENTTYPE\(([^\r\n]*)\);$", RegexOptions.Multiline));
        string typeEntityId = typeMatch.Groups[1].Value;
        string[] typeArgs = IfcExporter.SplitStepArguments(typeMatch.Groups[2].Value);
        Assert.Equal("'200'", typeArgs[7]);
        Assert.Equal("$", typeArgs[8]);
        Assert.Equal(".ELEVATOR.", typeArgs[9]);

        Assert.Single(Regex.Matches(ifc, $@"^#\d+=IFCRELDEFINESBYTYPE\([^\r\n]*,\(#{elements[0].Groups[1].Value},#{elements[1].Groups[1].Value}\),#{typeEntityId}\);$", RegexOptions.Multiline));

        // Type carries QTO then Pset_TransportElementCommon; both occurrences carry both sets too.
        var psetNames = Regex.Matches(ifc, @"^#(\d+)=IFCPROPERTYSET\([^,]+,[^,]+,'([^']+)',", RegexOptions.Multiline)
            .Cast<Match>()
            .ToDictionary(m => "#" + m.Groups[1].Value, m => m.Groups[2].Value);
        string[] typePsetIds = typeArgs[5].Trim('(', ')').Split(',');
        Assert.Equal(["Pset_QuantityTakeOff", "Pset_TransportElementCommon"], typePsetIds.Select(id => psetNames[id]));

        int occTransportPsets = Regex.Matches(ifc, $@"IFCRELDEFINESBYPROPERTIES\([^\r\n]*,\(#(?:{elements[0].Groups[1].Value}|{elements[1].Groups[1].Value})\),(#\d+)\);", RegexOptions.Multiline)
            .Cast<Match>()
            .Count(m => psetNames[m.Groups[1].Value] == "Pset_TransportElementCommon");
        Assert.Equal(2, occTransportPsets);
    }

    [Fact]
    public void VerticalCirculation_KeepsTheFireRatingTheProxyCarried()
    {
        var type = TypeSymbol(200, "Passenger Lift", "Lift Family");
        type.Parameters = [TextParameter(-1001206, "FIRE_RATING", "EI90")];

        string ifc = Export(Document(type, TransportInstance(101, 200, "Passenger Lift", "Lift Family")));

        string property = Assert.Single(Regex.Matches(ifc, @"^(#\d+)=IFCPROPERTYSINGLEVALUE\('FireRating',[^,]*,IFCLABEL\('EI90'\),\$\);$", RegexOptions.Multiline)).Groups[1].Value;
        var concrete = Regex.Matches(ifc, $@"^(#\d+)=IFCPROPERTYSET\([^,]+,[^,]+,'Pset_ConcreteElementGeneral',[^,]*,\({property}\)\);$", RegexOptions.Multiline)
            .Select(match => match.Groups[1].Value).ToList();
        Assert.Equal(2, concrete.Count);
        // one for the occurrence, one for the type
        string occurrence = Assert.Single(Regex.Matches(ifc, @"^(#\d+)=IFCTRANSPORTELEMENT\(", RegexOptions.Multiline)).Groups[1].Value;
        Assert.Single(concrete, id => Regex.IsMatch(ifc, $@"IFCRELDEFINESBYPROPERTIES\([^\r\n]*,\({occurrence}\),{id}\);"));
        var typeArgs = IfcExporter.SplitStepArguments(Assert.Single(Regex.Matches(ifc, @"=IFCTRANSPORTELEMENTTYPE\(([^\r\n]*)\);")).Groups[1].Value);
        Assert.Single(concrete, id => typeArgs[5].Trim('(', ')').Split(',').Contains(id));
    }

    [Fact]
    public void VerticalCirculation_KeepsTheExtrudedBodyAndThePortsTheProxyHad()
    {
        var lift = TransportInstance(101, 200, "Passenger Lift", "Lift Family");
        lift.SerializedConnectorGraph = [(0, 1, [])];
        lift.SerializedMepConnectors = [(0, 1, 16)];

        string ifc = Export(Document(TypeSymbol(200, "Passenger Lift", "Lift Family"), lift));

        Assert.Contains("=IFCEXTRUDEDAREASOLID(", ifc);
        string occurrence = Assert.Single(Regex.Matches(ifc, @"^(#\d+)=IFCTRANSPORTELEMENT\(", RegexOptions.Multiline)).Groups[1].Value;
        string port = Assert.Single(Regex.Matches(ifc, @"^(#\d+)=IFCDISTRIBUTIONPORT\(", RegexOptions.Multiline)).Groups[1].Value;
        Assert.Matches($@"IFCRELCONNECTSPORTTOELEMENT\([^\r\n]*,{port},{occurrence}\);", ifc);
    }

    [Fact]
    public void VerticalCirculation_AnOpenSurfaceHostedCutterIsSuppressedAsAProxyIs()
    {
        var openFourFaceShell = new IfcExporter.BodyRepresentationWriteOutcome(true, false, 1, 4);

        Assert.True(IfcExporter.ShouldSuppressOpenSurfaceHostedCutterProxyProduct("IFCTRANSPORTELEMENT", openFourFaceShell, true));
    }

    [Theory]
    [InlineData(null, "Passenger Lift")]
    [InlineData("LIFT-A", "LIFT-A")]
    public void VerticalCirculation_ReferenceIsTheExplicitParameterOrTheTypeName(string? explicitReference, string expected)
    {
        var type = TypeSymbol(200, "Passenger Lift", "Lift Family");
        type.ValidatedIfcTypeObjectName = "Lift Family:Passenger Lift";
        if (explicitReference != null) type.Parameters = [TextParameter(500, "Reference", explicitReference)];
        // A name of its own: otherwise the element name already equals the type name.
        var lift = TransportInstance(101, 200, "Lift 1", "Lift Family");

        string ifc = Export(Document(type, lift));

        var common = Regex.Matches(ifc, @"=IFCPROPERTYSET\([^,]+,[^,]+,'Pset_TransportElementCommon',[^,]*,\((#\d+)\)\);");
        Assert.NotEmpty(common);
        Assert.All(common.Cast<Match>(), set => Assert.Contains(
            $"\n{set.Groups[1].Value}=IFCPROPERTYSINGLEVALUE('Reference','',IFCIDENTIFIER('{expected}'),$);", ifc));
    }

    private static Parameter TextParameter(int id, string name, string value) =>
        new() { Id = id, StorageType = StorageType.String, Value = value, Definition = new Definition { Id = id, Name = name } };

    private static Parameter IntegerParameter(int id, string name, int value) =>
        new() { Id = id, StorageType = StorageType.Integer, Value = value, Definition = new Definition { Id = id, Name = name } };

    private static IEnumerable<string> BothSchemas(RevitFileInfo info)
    {
        yield return Export(info);
        yield return Export(info, new IfcExporter(IfcExportConfiguration.FromPreset(IfcExportPresetKind.Ifc4ReferenceView12), null));
    }

    [Fact]
    public void VerticalCirculation_LegacyProfileStaysProxy()
    {
        var doc = Document(
            TypeSymbol(200, "Passenger Lift", "Lift Family"),
            TransportInstance(101, 200, "Passenger Lift", "Lift Family"));

        string ifc = Export(doc, new IfcExporter { Profile = IfcProfile.Legacy });

        Assert.DoesNotContain("=IFCTRANSPORTELEMENT(", ifc);
        Assert.Contains("=IFCBUILDINGELEMENTPROXY(", ifc);
    }

    [Fact]
    public void VerticalCirculation_Ifc4UsesNineArgumentTransportElementWithPredefinedType()
    {
        var doc = Document(
            TypeSymbol(200, "Escalator Type", "Escalator Family"),
            TransportInstance(101, 200, "Escalator Type", "Escalator Family"));

        string ifc = Export(doc, new IfcExporter(IfcExportConfiguration.FromPreset(IfcExportPresetKind.Ifc4ReferenceView12), null));

        var elemMatch = Assert.Single(Regex.Matches(ifc, @"^#\d+=IFCTRANSPORTELEMENT\(([^\r\n]*)\);$", RegexOptions.Multiline));
        string[] elemArgs = IfcExporter.SplitStepArguments(elemMatch.Groups[1].Value);
        Assert.Equal(9, elemArgs.Length);
        Assert.Equal("'101'", elemArgs[7]);
        Assert.Equal(".ESCALATOR.", elemArgs[8]);

        var typeMatch = Assert.Single(Regex.Matches(ifc, @"^#\d+=IFCTRANSPORTELEMENTTYPE\(([^\r\n]*)\);$", RegexOptions.Multiline));
        string[] typeArgs = IfcExporter.SplitStepArguments(typeMatch.Groups[1].Value);
        Assert.Equal(10, typeArgs.Length);
        Assert.Equal(".ESCALATOR.", typeArgs[9]);
    }

    private const int SpecialityEquipmentCategoryId = -2001350;
    private const int GenericModelCategoryId = -2000151;
    private const int FurnitureCategoryId = -2000080;

    /// <summary>One placed instance (101) of a type (200) in the category, both of the family.</summary>
    private static RevitFileInfo OfFamily(string familyName, int categoryId, Action<Element, Element>? change = null)
    {
        var type = TypeSymbol(200, "Type A", familyName);
        type.CategoryId = categoryId;
        type.Category = ((RvtIO.BuiltIns.BuiltInCategory)categoryId).ToString();
        var instance = TransportInstance(101, 200, "Type A", familyName, categoryId: categoryId);
        change?.Invoke(instance, type);
        return Document(type, instance);
    }

    /// <summary>The OperationType of the occurrence and the PredefinedType of the type of the one transport element, or null
    /// when the element is not a transport element.</summary>
    private static (string Operation, string Type)? Transport(string ifc)
    {
        var occurrence = Regex.Match(ifc, @"^#\d+=IFCTRANSPORTELEMENT\(([^\r\n]*)\);$", RegexOptions.Multiline);
        if (!occurrence.Success) return null;
        var type = Assert.Single(Regex.Matches(ifc, @"^#\d+=IFCTRANSPORTELEMENTTYPE\(([^\r\n]*)\);$", RegexOptions.Multiline));
        return (IfcExporter.SplitStepArguments(occurrence.Groups[1].Value)[8],
            IfcExporter.SplitStepArguments(type.Groups[1].Value)[9]);
    }

    [Theory]
    [InlineData("Elevator-Hydraulic", ".ELEVATOR.", ".ELEVATOR.")]
    [InlineData("M_Escalator", ".ESCALATOR.", ".ESCALATOR.")]
    [InlineData("Passenger Lift", ".ELEVATOR.", ".ELEVATOR.")]
    [InlineData("Elevator Door-Center", "$", ".NOTDEFINED.")]
    [InlineData("Escalator and Elevator", "$", ".NOTDEFINED.")]
    [InlineData("Conveying System", "$", ".NOTDEFINED.")]
    public void VerticalCirculation_TypeFollowsTheFamilyName(string family, string operation, string type) =>
        Assert.Equal((operation, type), Transport(Export(OfFamily(family, VerticalCirculationCategoryId))));

    [Theory]
    [InlineData("Elevator", "ELEVATOR")]
    [InlineData("Elevator-Hydraulic", "ELEVATOR")]
    [InlineData("Passenger Elevator - Traction", "ELEVATOR")]
    [InlineData("Elevator-Machine Room Less", "ELEVATOR")]
    [InlineData("Passenger Lift", "ELEVATOR")]
    [InlineData("M_Escalator", "ESCALATOR")]
    public void ElevatorOrEscalatorFamilyOfTheProxyCategories_IsATransportElement(string family, string expected)
    {
        foreach (int category in new[] { SpecialityEquipmentCategoryId, GenericModelCategoryId })
        {
            string ifc = Export(OfFamily(family, category));

            Assert.Equal(($".{expected}.", $".{expected}."), Transport(ifc));
            Assert.DoesNotContain("=IFCBUILDINGELEMENTPROXY", ifc);
            Assert.DoesNotContain("Pset_BuildingElementProxyCommon", ifc);
            Assert.Contains("'Pset_TransportElementCommon'", ifc);
        }
    }

    [Theory]
    [InlineData("Elevator Door-Center")]
    [InlineData("Elevator - Door")]
    [InlineData("Elevator-Call Button")]
    [InlineData("Call Button - Elevator")]
    [InlineData("Elevator - Call Button")]
    [InlineData("Elevator Pit Ladder")]
    [InlineData("Ladder for Elevator")]
    [InlineData("Elevator Machine Room")]
    [InlineData("Scissor Lift")]
    [InlineData("Cabinet")]
    [InlineData("Handrail - Escalator")]
    [InlineData("Escalator - Handrail")]
    [InlineData("Hand Rail Escalator")]
    [InlineData("Balustrade - Escalator")]
    [InlineData("Motor- Elevator")]
    [InlineData("Counterweight -Passenger Lift")]
    [InlineData("Balustrade Escalator")]
    [InlineData("Escalator Balustrade")]
    [InlineData("Counterweight Elevator")]
    [InlineData("Counter Weight - Elevator")]
    public void OtherFamiliesOfTheProxyCategories_StayProxies(string family)
    {
        foreach (int category in new[] { SpecialityEquipmentCategoryId, GenericModelCategoryId })
        {
            string ifc = Export(OfFamily(family, category));

            Assert.Null(Transport(ifc));
            Assert.Contains("=IFCBUILDINGELEMENTPROXY(", ifc);
        }
    }

    [Fact]
    public void HandrailFamiliesBesideAnEscalator_StayProxies()
    {
        string[] families = ["Escalator", "Handrail - Escalator", "Escalator - Handrail"];
        foreach (int category in new[] { SpecialityEquipmentCategoryId, GenericModelCategoryId })
        {
            var records = families.SelectMany((family, index) =>
            {
                var type = TypeSymbol(200 + index, "Type A", family);
                type.CategoryId = category;
                return new[] { type, TransportInstance(101 + index, type.Id, "Type A", family, categoryId: category) };
            });

            foreach (string ifc in BothSchemas(Document([.. records])))
            {
                Assert.Equal((".ESCALATOR.", ".ESCALATOR."), Transport(ifc));
                Assert.Single(Regex.Matches(ifc, @"=IFCTRANSPORTELEMENT\([^\r\n]*,'101',"));
                Assert.Equal(2, Regex.Matches(ifc, @"=IFCBUILDINGELEMENTPROXY\(").Count);
            }
        }
    }

    [Fact]
    public void AccessoryFamily_WithExplicitTransportMapping_IsATransportElement()
    {
        foreach (int category in new[] { SpecialityEquipmentCategoryId, GenericModelCategoryId })
        {
            var info = OfFamily("Call Button - Elevator", category, (instance, _) =>
                instance.Parameters = [.. instance.Parameters!, TextParameter(500, "IfcExportAs", "IfcTransportElement.ESCALATOR")]);

            Assert.Equal((".ESCALATOR.", ".ESCALATOR."), Transport(Export(info)));
        }
    }

    [Fact]
    public void ElevatorFamilyOfAnotherCategory_KeepsItsClass()
    {
        string ifc = Export(OfFamily("Elevator", FurnitureCategoryId));

        Assert.Null(Transport(ifc));
        Assert.Contains("=IFCFURNISHINGELEMENT(", ifc);
    }

    [Theory]
    [InlineData("IfcExportAs", "IfcTransportElement.ESCALATOR", "ESCALATOR")]
    [InlineData("IfcExportAs[Type]", "IfcTransportElementType.MOVINGWALKWAY", "MOVINGWALKWAY")]
    [InlineData("IfcExportAs", "IfcTransportElement", "NOTDEFINED")]
    public void IfcExportAs_MakesATransportElementOfAnotherFamily(string parameter, string value, string expected)
    {
        var info = OfFamily("Cabinet", GenericModelCategoryId, (instance, type) =>
        {
            var target = parameter.EndsWith("[Type]", StringComparison.Ordinal) ? type : instance;
            target.Parameters = [.. target.Parameters ?? [], TextParameter(500, parameter, value)];
        });

        var transport = Transport(Export(info));

        Assert.Equal((expected == "NOTDEFINED" ? "$" : $".{expected}.", $".{expected}."), transport);
    }

    [Theory]
    [InlineData(0, false)] // By Type: the type mapping (proxy) applies
    [InlineData(1, true)]  // Yes: the instance mapping (transport) applies
    public void ExportToIfcByType_HonorsTheTypeMappingOverTheInstanceMapping(int exportMode, bool transport)
    {
        var info = OfFamily("Elevator", GenericModelCategoryId, (instance, type) =>
        {
            instance.Parameters = [.. instance.Parameters!,
                IntegerParameter(-1019012, "IFC_EXPORT_ELEMENT", exportMode),
                TextParameter(-1019014, "IFC_EXPORT_ELEMENT_AS", "IfcTransportElement"),
                TextParameter(-1019016, "IFC_EXPORT_PREDEFINEDTYPE", "ESCALATOR")];
            type.Parameters = [.. type.Parameters ?? [],
                TextParameter(-1019015, "IFC_EXPORT_ELEMENT_TYPE_AS", "IfcBuildingElementProxy")];
        });

        foreach (string ifc in BothSchemas(info))
        {
            if (transport)
                Assert.Equal((".ESCALATOR.", ".ESCALATOR."), Transport(ifc));
            else
            {
                Assert.Null(Transport(ifc));
                Assert.Contains("=IFCBUILDINGELEMENTPROXY(", ifc);
            }
        }
    }

    [Theory]
    [InlineData(0, ".MOVINGWALKWAY.")] // By Type: the type predefined type applies
    [InlineData(1, ".ESCALATOR.")]     // Yes: the instance predefined type applies
    public void ExportToIfcByType_HonorsTheTypePredefinedTypeOverTheInstancePredefinedType(int exportMode, string expected)
    {
        var info = OfFamily("Elevator", GenericModelCategoryId, (instance, type) =>
        {
            instance.Parameters = [.. instance.Parameters!,
                IntegerParameter(-1019012, "IFC_EXPORT_ELEMENT", exportMode),
                TextParameter(-1019014, "IFC_EXPORT_ELEMENT_AS", "IfcTransportElement"),
                TextParameter(-1019016, "IFC_EXPORT_PREDEFINEDTYPE", "ESCALATOR")];
            type.Parameters = [.. type.Parameters ?? [],
                TextParameter(-1019015, "IFC_EXPORT_ELEMENT_TYPE_AS", "IfcTransportElement.MOVINGWALKWAY")];
        });

        foreach (string ifc in BothSchemas(info))
            Assert.Equal((expected, expected), Transport(ifc));
    }

    [Theory]
    [InlineData(false, "ESCALATOR", ".ESCALATOR.")] // the instance value wins over the type
    [InlineData(true, "ESCALATOR", ".ESCALATOR.")]
    [InlineData(false, null, ".MOVINGWALKWAY.")]    // else the type value applies
    [InlineData(true, null, ".MOVINGWALKWAY.")]
    public void TypePredefinedType_ReadsTheSameAsASuffixOrAsAField(bool instanceClass, string? instanceValue, string expected)
    {
        foreach (bool suffix in new[] { true, false })
        {
            var info = OfFamily("Elevator", GenericModelCategoryId, (instance, type) =>
            {
                instance.Parameters = [.. instance.Parameters!, IntegerParameter(-1019012, "IFC_EXPORT_ELEMENT", 1)];
                if (instanceClass)
                    instance.Parameters = [.. instance.Parameters, TextParameter(-1019014, "IFC_EXPORT_ELEMENT_AS", "IfcTransportElement")];
                if (instanceValue != null)
                    instance.Parameters = [.. instance.Parameters, TextParameter(-1019016, "IFC_EXPORT_PREDEFINEDTYPE", instanceValue)];
                type.Parameters = suffix
                    ? [TextParameter(500, "IfcExportAs[Type]", "IfcTransportElement.MOVINGWALKWAY")]
                    : [TextParameter(500, "IfcExportAs[Type]", "IfcTransportElement"), TextParameter(501, "IfcExportType[Type]", "MOVINGWALKWAY")];
            });

            foreach (string ifc in BothSchemas(info))
                Assert.Equal((expected, expected), Transport(ifc));
        }
    }

    [Theory]
    [InlineData("IfcBuildingElementProxy", null, ".ELEVATOR.")]
    [InlineData("IfcBuildingElementProxy.NOTDEFINED", null, ".ELEVATOR.")]
    [InlineData("IfcBuildingElementProxy", "NOTDEFINED", ".ELEVATOR.")]
    [InlineData("IfcTransportElement.NOTDEFINED", null, ".NOTDEFINED.")]
    [InlineData(null, "ESCALATOR", ".ESCALATOR.")]
    public void InstanceTransportMapping_InheritsPredefinedTypeOnlyFromCompatibleTypeMapping(
        string? typeMapping, string? typePredefinedType, string expected)
    {
        var info = OfFamily("Elevator", GenericModelCategoryId, (instance, type) =>
        {
            instance.Parameters = [.. instance.Parameters!,
                IntegerParameter(-1019012, "IFC_EXPORT_ELEMENT", 1),
                TextParameter(-1019014, "IFC_EXPORT_ELEMENT_AS", "IfcTransportElement")];
            type.Parameters = [];
            if (typeMapping != null)
                type.Parameters.Add(TextParameter(-1019015, "IFC_EXPORT_ELEMENT_TYPE_AS", typeMapping));
            if (typePredefinedType != null)
                type.Parameters.Add(TextParameter(-1019017, "IFC_EXPORT_PREDEFINEDTYPE_TYPE", typePredefinedType));
        });

        foreach (string ifc in BothSchemas(info))
        {
            string operation = expected == ".NOTDEFINED." && ifc.Contains("FILE_SCHEMA(('IFC2X3'))") ? "$" : expected;
            Assert.Equal((operation, expected), Transport(ifc));
        }
    }

    [Theory]
    [InlineData(null, 2, false)] // the type says No
    [InlineData(0, 2, false)]    // By Type
    [InlineData(1, 2, true)]     // Yes on the instance beats the No of the type
    [InlineData(2, 1, false)]    // No on the instance
    [InlineData(0, 1, true)]
    public void TypeLinkedByTheMasterSymbolOnly_DecidesTheExportOfATransportElement(int? instanceFlag, int typeFlag, bool written)
    {
        foreach (int category in new[] { SpecialityEquipmentCategoryId, GenericModelCategoryId, VerticalCirculationCategoryId })
        {
            var info = OfFamily("Elevator", category, (instance, type) =>
            {
                instance.Parameters = [.. instance.Parameters!.Where(parameter => parameter.Id != -1002050)];
                if (instanceFlag is int own)
                    instance.Parameters = [.. instance.Parameters, IntegerParameter(-1019012, "IFC_EXPORT_ELEMENT", own)];
                instance.TypeId = -1;
                instance.NativeMasterSymbolId = 200;
                type.Parameters = [IntegerParameter(-1019013, "IFC_EXPORT_ELEMENT_TYPE", typeFlag)];
            });

            foreach (string ifc in BothSchemas(info))
            {
                if (written)
                    Assert.Equal((".ELEVATOR.", ".ELEVATOR."), Transport(ifc));
                else
                {
                    Assert.Null(Transport(ifc));
                    Assert.DoesNotContain("=IFCTRANSPORTELEMENTTYPE(", ifc);
                    Assert.DoesNotContain("=IFCBUILDINGELEMENTPROXY(", ifc);
                }
            }
        }
    }

    [Theory]
    [InlineData(2, 1, false)] // the type of TypeId says No, the one of the type parameter Yes
    [InlineData(1, 2, true)]  // the type of TypeId says Yes, the one of the type parameter No
    public void TheTypeIdDecidesTheExportFlag_WhenTheTypeParameterNamesAnotherType(int typeIdFlag, int parameterFlag, bool written)
    {
        foreach (int category in new[] { GenericModelCategoryId, SpecialityEquipmentCategoryId })
        {
            var byTypeId = TypeSymbol(200, "Type A", "Cabinet");
            var byParameter = TypeSymbol(300, "Type B", "Cabinet");
            foreach (var (type, flag) in new[] { (byTypeId, typeIdFlag), (byParameter, parameterFlag) })
            {
                type.CategoryId = category;
                type.Category = ((RvtIO.BuiltIns.BuiltInCategory)category).ToString();
                type.Parameters = [IntegerParameter(-1019013, "IFC_EXPORT_ELEMENT_TYPE", flag)];
            }
            var instance = TransportInstance(101, 200, "Type A", "Cabinet", categoryId: category);
            instance.Parameters =
            [
                .. instance.Parameters!.Where(parameter => parameter.Id != -1002050),
                new Parameter { Id = -1002050, Value = 300, StorageType = StorageType.ElementId, Definition = new Definition { Id = -1002050, Name = "ELEM_TYPE_PARAM" } },
                IntegerParameter(-1019012, "IFC_EXPORT_ELEMENT", 0), // By Type
            ];

            foreach (string ifc in BothSchemas(Document(byTypeId, byParameter, instance)))
            {
                Assert.Null(Transport(ifc));
                Assert.Equal(written, ifc.Contains("=IFCBUILDINGELEMENTPROXY("));
            }
        }
    }

    [Theory]
    [InlineData("IfcTransportElement", 0, 2, false)]
    [InlineData("IfcBuildingElementProxy", 0, 2, false)]
    [InlineData("IfcBuildingElementProxy", 1, 2, true)]
    [InlineData("IfcBuildingElementProxy", 2, 1, false)]
    [InlineData("IfcBuildingElementProxy", 0, 1, true)]
    public void MasterSymbolExportFlag_AppliesRegardlessOfIfcClass(string typeMapping, int instanceFlag, int typeFlag, bool written)
    {
        var info = OfFamily("Elevator", SpecialityEquipmentCategoryId, (instance, type) =>
        {
            instance.Parameters = [.. instance.Parameters!.Where(parameter => parameter.Id != -1002050),
                IntegerParameter(-1019012, "IFC_EXPORT_ELEMENT", instanceFlag)];
            instance.TypeId = -1;
            instance.NativeMasterSymbolId = type.Id;
            type.Parameters = [IntegerParameter(-1019013, "IFC_EXPORT_ELEMENT_TYPE", typeFlag),
                TextParameter(-1019015, "IFC_EXPORT_ELEMENT_TYPE_AS", typeMapping)];
        });

        foreach (string ifc in BothSchemas(info))
        {
            Assert.Null(Transport(ifc));
            Assert.Equal(written, ifc.Contains("=IFCBUILDINGELEMENTPROXY("));
        }
    }

    [Fact]
    public void IfcExportAsAnotherClass_KeepsTheElevatorFamilyAProxy()
    {
        var info = OfFamily("Elevator", GenericModelCategoryId, (instance, _) =>
            instance.Parameters = [.. instance.Parameters!, TextParameter(500, "IfcExportAs", "IfcBuildingElementProxy")]);

        string ifc = Export(info);

        Assert.Null(Transport(ifc));
        Assert.Contains("=IFCBUILDINGELEMENTPROXY(", ifc);
    }

    [Theory]
    [InlineData("IfcExportType", false)]
    [InlineData("IFC_EXPORT_PREDEFINEDTYPE", true)]
    public void UserPredefinedType_WinsOverTheFamilyName(string parameter, bool builtIn)
    {
        var info = OfFamily("Elevator", VerticalCirculationCategoryId, (instance, _) =>
            instance.Parameters = [.. instance.Parameters!, TextParameter(builtIn ? -1019016 : 500, parameter, "Escalator")]);

        Assert.Equal((".ESCALATOR.", ".ESCALATOR."), Transport(Export(info)));
    }

    [Theory]
    [InlineData("Elevator", "IfcBuildingElementProxy", false)]
    [InlineData("Cabinet", "IfcTransportElement.ESCALATOR", true)]
    public void FamilyInstanceWithoutTypeParameter_UsesTheTypeMapping(string family, string typeMapping, bool transport)
    {
        var info = OfFamily(family, GenericModelCategoryId, (instance, type) =>
        {
            instance.Parameters = [.. instance.Parameters!.Where(parameter => parameter.Id != -1002050)];
            instance.NativeMasterSymbolId = 200;
            type.Parameters = [.. type.Parameters ?? [], TextParameter(500, "IfcExportAs[Type]", typeMapping)];
        });

        foreach (string ifc in BothSchemas(info))
        {
            if (transport)
                Assert.Equal((".ESCALATOR.", ".ESCALATOR."), Transport(ifc));
            else
            {
                Assert.Null(Transport(ifc));
                Assert.Contains("=IFCBUILDINGELEMENTPROXY(", ifc);
            }
        }
    }

    [Theory]
    [InlineData(true, false)]  // resolved family type only
    [InlineData(false, true)]  // native master symbol only
    [InlineData(true, true)]   // both
    public void FamilyInstanceWithoutTypeParameter_FallsBackToMasterSymbolOrResolvedType(bool useTypeId, bool useMasterSymbol)
    {
        var info = OfFamily("Elevator", GenericModelCategoryId, (instance, type) =>
        {
            instance.Parameters = [.. instance.Parameters!.Where(parameter => parameter.Id != -1002050)];
            if (!useTypeId) instance.TypeId = -1;
            instance.NativeMasterSymbolId = useMasterSymbol ? 200 : null;
            type.Parameters = [.. type.Parameters ?? [], TextParameter(500, "IfcExportAs[Type]", "IfcBuildingElementProxy")];
        });

        foreach (string ifc in BothSchemas(info))
        {
            Assert.Null(Transport(ifc));
            Assert.Contains("=IFCBUILDINGELEMENTPROXY(", ifc);
        }
    }

    [Fact]
    public void InstancesOfOneTypeThatDiffer_LeaveTheTypeNotDefined()
    {
        var second = TransportInstance(102, 200, "Type A", "Elevator");
        second.Parameters = [.. second.Parameters!, TextParameter(500, "IfcExportType", "ESCALATOR")];

        string ifc = Export(Document(TypeSymbol(200, "Type A", "Elevator"),
            TransportInstance(101, 200, "Type A", "Elevator"), second));

        var type = Assert.Single(Regex.Matches(ifc, @"=IFCTRANSPORTELEMENTTYPE\(([^\r\n]*)\);"));
        Assert.Equal(".NOTDEFINED.", IfcExporter.SplitStepArguments(type.Groups[1].Value)[9]);
        Assert.Equal([".ELEVATOR.", ".ESCALATOR."], Regex.Matches(ifc, @"=IFCTRANSPORTELEMENT\(([^\r\n]*)\);")
            .Select(match => IfcExporter.SplitStepArguments(match.Groups[1].Value)[8]));
    }

    [Fact]
    public void ElevatorOfAProxyCategory_KeepsTheReferenceAndTheRoomOfTheProxy()
    {
        Element instance = null!;
        var info = OfFamily("Elevator", SpecialityEquipmentCategoryId, (placed, _) =>
        {
            placed.ValidatedProxyTypeReferenceName = "Type name of the symbol record";
            instance = placed;
        });

        string ifc = Export(info);

        var sets = Regex.Matches(ifc, @"=IFCRELDEFINESBYPROPERTIES\([^\r\n]*,\((#\d+)\),(#\d+)\);");
        string occurrence = Regex.Match(ifc, @"^(#\d+)=IFCTRANSPORTELEMENT\(", RegexOptions.Multiline).Groups[1].Value;
        var common = Assert.Single(sets
            .Where(match => match.Groups[1].Value == occurrence)
            .Select(match => Regex.Match(ifc, $@"^{match.Groups[2].Value}=IFCPROPERTYSET\([^,]+,[^,]+,'Pset_TransportElementCommon',[^,]*,\((#\d+)\)\);", RegexOptions.Multiline))
            .ToList(), match => match.Success);
        Assert.Contains($"\n{common.Groups[1].Value}=IFCPROPERTYSINGLEVALUE('Reference','',IFCIDENTIFIER('Type name of the symbol record'),$);", ifc);
        Assert.True(IfcExporter.IsRoomInstanceCurrent(instance, "IFCTRANSPORTELEMENT"));
    }
}
