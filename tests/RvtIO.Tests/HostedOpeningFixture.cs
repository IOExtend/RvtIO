using System.Globalization;
using System.Text.Json;
using RvtIO.Ifc;
using RvtIO.Model;

namespace RvtIO.Tests;

/// <summary>A length with its unit as a modeller types it: metres, millimetres or feet.</summary>
internal sealed class FixtureLength
{
    public double Value { get; init; }
    public string Unit { get; init; } = "m";

    public double Metres => Value * Unit switch
    {
        "m" => 1.0,
        "mm" => 0.001,
        "ft" => 0.3048,
        _ => throw new InvalidDataException($"Unknown unit '{Unit}'."),
    };

    /// <summary>Revit stores lengths in feet whatever the unit the modeller typed.</summary>
    public double Feet => Metres / 0.3048;
}

internal sealed class FixtureHost
{
    public string Id { get; init; } = "";
    public string Ifc { get; init; } = "";
    public string Kind { get; init; } = "straight";
    public bool AxisRepresentation { get; init; }
    public string Material { get; init; } = "";
    public double Thickness { get; init; }
    public double Height { get; init; }
    public double[] Origin { get; init; } = [];
    public double DirectionDegrees { get; init; }
    public double Length { get; init; }
    public double Radius { get; init; }
    public double SweepDegrees { get; init; }
}

internal sealed class FixtureType
{
    public string Id { get; init; } = "";
    public string Category { get; init; } = "";
    public string Name { get; init; } = "";
    public string Material { get; init; } = "";
    public FixtureLength? Width { get; init; }
    public FixtureLength? Height { get; init; }
}

internal sealed class FixtureOverrides
{
    public FixtureLength? Width { get; init; }
    public FixtureLength? Height { get; init; }
}

/// <summary>What the opening has to measure, written down from the modelling inputs and never computed by the harness.</summary>
internal sealed class FixtureExpectation
{
    public double Width { get; init; }
    public double Height { get; init; }
    public double Depth { get; init; }
    public double[] Origin { get; init; } = [];
    public double[] WidthDirection { get; init; } = [];
    public string? Type { get; init; }
    public string? Material { get; init; }
    public string HostMaterial { get; init; } = "";
    public string Basis { get; init; } = "";
}

internal sealed class FixtureOpening
{
    public string Id { get; init; } = "";
    public string Host { get; init; } = "";
    public string? Type { get; init; }
    public double At { get; init; }
    public double Sill { get; init; }
    public bool Flipped { get; init; }
    public string Cutter { get; init; } = "across";
    public FixtureOverrides? Instance { get; init; }
    /// <summary>The size of the cut itself, for an opening whose family holds no dimension (or that has no family).</summary>
    public FixtureOverrides? Cut { get; init; }
    public FixtureExpectation Expected { get; init; } = new();
}

/// <summary>The reduced model of <c>issue6-hosted-openings.json</c>: hosts, family types and the doors and windows hosted in them.</summary>
internal sealed class HostedOpeningFixture
{
    private const string ResourceName = "RvtIO.Tests.Fixtures.issue6-hosted-openings.json";

    public List<FixtureHost> Hosts { get; init; } = [];
    public List<FixtureType> Types { get; init; } = [];
    public List<FixtureOpening> Openings { get; init; } = [];

    public FixtureHost HostOf(FixtureOpening opening) => Hosts.Single(h => h.Id == opening.Host);
    public FixtureType? TypeOf(FixtureOpening opening) => opening.Type is null ? null : Types.Single(t => t.Id == opening.Type);

    /// <summary>The side of the opening in metres: the dimension of its family instance, else of its type, else of the cut.</summary>
    public double WidthOf(FixtureOpening opening) =>
        (opening.Instance?.Width ?? TypeOf(opening)?.Width ?? opening.Cut?.Width
            ?? throw new InvalidDataException($"Opening {opening.Id} has no width.")).Metres;

    public double HeightOf(FixtureOpening opening) =>
        (opening.Instance?.Height ?? TypeOf(opening)?.Height ?? opening.Cut?.Height
            ?? throw new InvalidDataException($"Opening {opening.Id} has no height.")).Metres;

    public static HostedOpeningFixture Load()
    {
        using var stream = typeof(HostedOpeningFixture).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidDataException($"Resource {ResourceName} is missing.");
        return JsonSerializer.Deserialize<HostedOpeningFixture>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException("The fixture is empty.");
    }
}

/// <summary>The IFC records and Revit elements the quantity pass reads, written from a <see cref="HostedOpeningFixture"/>. Hosts are
/// placed with their X axis along the wall; an opening is placed on the wall axis at the sill with its X axis along the wall (or
/// against it when flipped). The cutter is a rectangle of the opening width, extruded across the wall (profile in the wall plane)
/// or up from the sill (profile in plan).</summary>
internal sealed class HostedOpeningModel
{
    private const double FeetToMetres = 0.3048;

    public StepWriter Writer { get; } = new();
    public Dictionary<int, Element> Elements { get; } = [];
    public Dictionary<int, int> ElementByEntity { get; } = [];
    public Dictionary<string, int> HostEntity { get; } = [];
    public Dictionary<string, int> OpeningEntity { get; } = [];
    public Dictionary<string, int> FillerEntity { get; } = [];
    public Dictionary<string, int> TypeEntity { get; } = [];
    public Dictionary<string, int> OpeningPlacement { get; } = [];
    public int OwnerHistory { get; }

    private readonly int _storeyPlacement;
    private readonly Dictionary<string, int> _materials = [];
    private readonly Dictionary<string, int> _typeElement = [];
    private readonly Dictionary<string, int> _placement = [];
    private int _nextElementId = 100;

    public HostedOpeningModel(HostedOpeningFixture fixture, bool sharedSite = false, string? reanchorOpening = null)
    {
        OwnerHistory = Writer.Add("IFCOWNERHISTORY", "$,$,$,.NOCHANGE.,$,$,$,0");
        int? site = sharedSite ? Placement(null, [1000, 2000, 50], [0, 1, 0]) : null;
        if (site is { } sitePlacement)
            Writer.Add("IFCSITE", $"{Guid("site")},{R(OwnerHistory)},$,$,$,{R(sitePlacement)},$,$,.ELEMENT.,$,$,$,$,$");
        _storeyPlacement = Placement(site, [0, 0, 0], null);
        foreach (var type in fixture.Types) AddType(type);
        foreach (var host in fixture.Hosts) AddHost(host);
        foreach (var opening in fixture.Openings) AddOpening(fixture, opening, opening.Id == reanchorOpening);
    }

    private static string R(int id) => "#" + id;
    private static string Real(double value) => StepWriter.Real(value);
    private static string Text(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
    private static string Guid(string key) => Text(IfcGuid.FromMd5("hosted-openings:" + key));

    private int Point(double x, double y, double z) => Writer.Add("IFCCARTESIANPOINT", $"({Real(x)},{Real(y)},{Real(z)})");
    private int Direction(double x, double y, double z) => Writer.Add("IFCDIRECTION", $"({Real(x)},{Real(y)},{Real(z)})");

    private int Placement(int? parent, double[] origin, double[]? referenceDirection)
    {
        string reference = referenceDirection is null ? "$" : R(Direction(referenceDirection[0], referenceDirection[1], referenceDirection[2]));
        int axis = Writer.Add("IFCAXIS2PLACEMENT3D", $"{R(Point(origin[0], origin[1], origin[2]))},$,{reference}");
        return Writer.Add("IFCLOCALPLACEMENT", $"{(parent is { } p ? R(p) : "$")},{R(axis)}");
    }

    private int Material(string name) =>
        _materials.TryGetValue(name, out int id) ? id : _materials[name] = Writer.Add("IFCMATERIAL", Text(name));

    private void AddType(FixtureType type)
    {
        string ifc = type.Category == "door" ? "IFCDOORTYPE" : "IFCWINDOWTYPE";
        int entity = Writer.Add(ifc, $"{Guid(type.Id)},{R(OwnerHistory)},{Text(type.Name)},$,$,$,$,$,$,.NOTDEFINED.,.NOTDEFINED.,.F.,$");
        Writer.Add("IFCRELASSOCIATESMATERIAL", $"{Guid(type.Id + ":material")},{R(OwnerHistory)},$,$,({R(entity)}),{R(Material(type.Material))}");
        TypeEntity[type.Id] = entity;
        // The family type of Revit: its own dimensions, in feet.
        int elementId = _nextElementId++;
        Elements[elementId] = new Element
        {
            Id = elementId,
            Parameters = [.. new[] { type.Width is { } w ? Dimension(-1001301, "Width", w) : null, type.Height is { } h ? Dimension(-1001300, "Height", h) : null }.OfType<Parameter>()],
        };
        _typeElement[type.Id] = elementId;
    }

    private static Parameter Dimension(int id, string name, FixtureLength length) => new()
    {
        Id = id, Value = length.Feet, StorageType = StorageType.Double, Definition = new Definition { Id = id, Name = name },
    };

    private static double[] Tangent(double degrees) => [Math.Cos(degrees * Math.PI / 180), Math.Sin(degrees * Math.PI / 180), 0];

    private void AddHost(FixtureHost host)
    {
        double[] along = Tangent(host.DirectionDegrees);
        int placement = Placement(_storeyPlacement, [host.Origin[0], host.Origin[1], 0], along);
        string shape = "$";
        if (host.AxisRepresentation) shape = R(AxisShape(host));
        int wall = Writer.Add(host.Ifc.ToUpperInvariant(), $"{Guid(host.Id)},{R(OwnerHistory)},{Text(host.Id)},$,$,{R(placement)},{shape},$");

        // The wall construction: one layer of the host material, as thick as the wall.
        int layer = Writer.Add("IFCMATERIALLAYER", $"{R(Material(host.Material))},{Real(host.Thickness)},$");
        int layers = Writer.Add("IFCMATERIALLAYERSET", $"({R(layer)}),{Text(host.Material + " wall")}");
        int usage = Writer.Add("IFCMATERIALLAYERSETUSAGE", $"{R(layers)},.AXIS2.,.POSITIVE.,0.");
        Writer.Add("IFCRELASSOCIATESMATERIAL", $"{Guid(host.Id + ":material")},{R(OwnerHistory)},$,$,({R(wall)}),{R(usage)}");

        int elementId = _nextElementId++;
        Elements[elementId] = new Element { Id = elementId, Location = LocationOf(host) };
        ElementByEntity[wall] = elementId;
        HostEntity[host.Id] = wall;
        _placement[host.Id] = placement;
    }

    /// <summary>The Axis representation: a line along the local X axis, or the circle of an arc wall trimmed to its sweep.</summary>
    private int AxisShape(FixtureHost host)
    {
        int start = Point(0, 0, 0);
        int curve;
        if (host.Kind == "arc")
        {
            // the centre stands one radius to the left of the start; parameter zero is the start
            int origin2D = Writer.Add("IFCCARTESIANPOINT", $"(0.,{Real(host.Radius)})");
            int towardStart = Writer.Add("IFCDIRECTION", "(0.,-1.)");
            int position = Writer.Add("IFCAXIS2PLACEMENT2D", $"{R(origin2D)},{R(towardStart)}");
            int circle = Writer.Add("IFCCIRCLE", $"{R(position)},{Real(host.Radius)}");
            curve = Writer.Add("IFCTRIMMEDCURVE", $"{R(circle)},(IFCPARAMETERVALUE(0.)),(IFCPARAMETERVALUE({Real(host.SweepDegrees)})),.T.,.PARAMETER.");
        }
        else
        {
            int vector = Writer.Add("IFCVECTOR", $"{R(Direction(1, 0, 0))},1.");
            int line = Writer.Add("IFCLINE", $"{R(start)},{R(vector)}");
            curve = Writer.Add("IFCTRIMMEDCURVE", $"{R(line)},({R(start)}),({R(Point(host.Length, 0, 0))}),.T.,.CARTESIAN.");
        }
        int representation = Writer.Add("IFCSHAPEREPRESENTATION", $"$,'Axis','Curve2D',({R(curve)})");
        return Writer.Add("IFCPRODUCTDEFINITIONSHAPE", $"'','',({R(representation)})");
    }

    /// <summary>The Revit location curve of the wall, in feet and in the model frame.</summary>
    private static LocationCurve LocationOf(FixtureHost host)
    {
        double[] u = Tangent(host.DirectionDegrees);
        double[] start = [host.Origin[0] / FeetToMetres, host.Origin[1] / FeetToMetres, 0];
        if (host.Kind != "arc")
        {
            return new LocationCurve
            {
                CurveType = "Line", StartPoint = start, Length = host.Length / FeetToMetres,
                EndPoint = [start[0] + host.Length * u[0] / FeetToMetres, start[1] + host.Length * u[1] / FeetToMetres, 0],
            };
        }
        // a left-hand arc: the centre is one radius to the left of the start, and the parameter runs counter-clockwise
        double sweep = host.SweepDegrees * Math.PI / 180;
        double[] x = [u[1], -u[0], 0], y = [u[0], u[1], 0];
        double[] centre = [start[0] - host.Radius * x[0] / FeetToMetres, start[1] - host.Radius * x[1] / FeetToMetres, 0];
        double Point(int axis, double t) => centre[axis] + host.Radius / FeetToMetres * (Math.Cos(t) * x[axis] + Math.Sin(t) * y[axis]);
        return new LocationCurve
        {
            CurveType = "Arc", StartPoint = start, EndPoint = [Point(0, sweep), Point(1, sweep), 0], Length = host.Radius * sweep / FeetToMetres,
            ArcCenter = centre, ArcRadius = host.Radius / FeetToMetres, ArcXDirection = x, ArcYDirection = y,
            ArcStartParameter = 0, ArcEndParameter = sweep,
        };
    }

    private void AddOpening(HostedOpeningFixture fixture, FixtureOpening opening, bool reanchor)
    {
        var host = fixture.HostOf(opening);
        var type = fixture.TypeOf(opening);
        // the opening is cut as wide and as high as its family instance (the instance value, else the one of its type, else the cut itself)
        double width = fixture.WidthOf(opening), height = fixture.HeightOf(opening);
        double depth = host.Thickness;
        double side = opening.Flipped ? -1 : 1;

        // where the opening stands in the frame of its wall: on the axis, at the sill, its X axis along the wall (or the arc tangent)
        double[] local, direction;
        if (host.Kind == "arc")
        {
            double angle = opening.At / host.Radius;
            local = [host.Radius * Math.Sin(angle), host.Radius * (1 - Math.Cos(angle)), opening.Sill];
            direction = [side * Math.Cos(angle), side * Math.Sin(angle), 0];
        }
        else
        {
            local = [opening.At, 0, opening.Sill];
            direction = [side, 0, 0];
        }
        // Move the reference point along the width axis, offsetting the two swept-solid placements
        // by the opposite amount. The solid must measure the same despite a different origin.
        if (reanchor)
        {
            local[0] -= 0.75 * direction[0];
            local[1] -= 0.75 * direction[1];
        }
        int placement = Placement(_placement[host.Id], local, opening.Flipped || host.Kind == "arc" ? direction : null);
        OpeningPlacement[opening.Id] = placement;

        // the cutter: width along the wall, as high as the opening, as deep as the wall
        int profileOrigin = Writer.Add("IFCCARTESIANPOINT", reanchor ? "(0.25,0.)" : "(0.,0.)");
        int profilePlacement = Writer.Add("IFCAXIS2PLACEMENT2D", $"{R(profileOrigin)},$");
        double solidX = reanchor ? 0.5 : 0;
        int solid;
        if (opening.Cutter == "across")
        {
            int profile = Writer.Add("IFCRECTANGLEPROFILEDEF", $".AREA.,$,{R(profilePlacement)},{Real(width)},{Real(height)}");
            int position = Writer.Add("IFCAXIS2PLACEMENT3D", $"{R(Point(solidX, -depth / 2, height / 2))},{R(Direction(0, 1, 0))},{R(Direction(1, 0, 0))}");
            solid = Writer.Add("IFCEXTRUDEDAREASOLID", $"{R(profile)},{R(position)},{R(Direction(0, 0, 1))},{Real(depth)}");
        }
        else
        {
            int profile = Writer.Add("IFCRECTANGLEPROFILEDEF", $".AREA.,$,{R(profilePlacement)},{Real(width)},{Real(depth)}");
            int position = Writer.Add("IFCAXIS2PLACEMENT3D", $"{R(Point(solidX, 0, 0))},$,$");
            solid = Writer.Add("IFCEXTRUDEDAREASOLID", $"{R(profile)},{R(position)},{R(Direction(0, 0, 1))},{Real(height)}");
        }
        int representation = Writer.Add("IFCSHAPEREPRESENTATION", $"$,'Body','SweptSolid',({R(solid)})");
        int shape = Writer.Add("IFCPRODUCTDEFINITIONSHAPE", $"'','',({R(representation)})");
        int openingEntity = Writer.Add("IFCOPENINGELEMENT", $"{Guid(opening.Id)},{R(OwnerHistory)},{Text(opening.Id)},$,$,{R(placement)},{R(shape)},$");
        Writer.Add("IFCRELVOIDSELEMENT", $"{Guid(opening.Id + ":voids")},{R(OwnerHistory)},$,$,{R(HostEntity[host.Id])},{R(openingEntity)}");
        OpeningEntity[opening.Id] = openingEntity;
        if (type is null) return;

        string fillerType = type.Category == "door" ? "IFCDOOR" : "IFCWINDOW";
        int filler = Writer.Add(fillerType, $"{Guid(opening.Id + ":filler")},{R(OwnerHistory)},{Text(opening.Id + " " + type.Category)},$,$,{R(placement)},$,$");
        Writer.Add("IFCRELFILLSELEMENT", $"{Guid(opening.Id + ":fills")},{R(OwnerHistory)},$,$,{R(openingEntity)},{R(filler)}");
        Writer.Add("IFCRELDEFINESBYTYPE", $"{Guid(opening.Id + ":type")},{R(OwnerHistory)},$,$,({R(filler)}),{R(TypeEntity[type.Id])}");

        // the family instance: its own dimensions where the modeller overrode them, and the link to its type
        var parameters = new List<Parameter>();
        if (opening.Instance?.Width is { } w) parameters.Add(Dimension(-1001301, "Width", w));
        if (opening.Instance?.Height is { } h) parameters.Add(Dimension(-1001300, "Height", h));
        parameters.Add(new Parameter
        {
            Id = 1, Value = _typeElement[type.Id], StorageType = StorageType.ElementId,
            Definition = new Definition { Id = 1, Name = "ELEM_TYPE_PARAM" },
        });
        int elementId = _nextElementId++;
        Elements[elementId] = new Element { Id = elementId, Parameters = parameters };
        ElementByEntity[filler] = elementId;
        FillerEntity[opening.Id] = filler;
    }

    /// <summary>Runs the quantity pass of the exporter over the model, as the export does.</summary>
    public int ApplyQuantities(IfcExporter? exporter = null) =>
        (exporter ?? new IfcExporter()).ApplyCurrentBaseQuantities(
            Writer, Elements, ElementByEntity, new Dictionary<int, (int, int, string)>(), OwnerHistory);

    public (int Id, string Type, string Args)[] Snapshot() =>
        Enumerable.Range(0, Writer.EntityCount).Select(Writer.EntityAt).ToArray();

    public (int Id, string Type, string Args) Find(int id) => Enumerable.Range(0, Writer.EntityCount).Select(Writer.EntityAt).Single(e => e.Id == id);

    /// <summary>The length quantities of a product in the order written, by name.</summary>
    public Dictionary<string, double> LengthQuantities(int product)
    {
        var result = new Dictionary<string, double>();
        foreach (var relation in Snapshot().Where(e => e.Type == "IFCRELDEFINESBYPROPERTIES"))
        {
            var arguments = IfcExporter.SplitStepArguments(relation.Args);
            if (arguments[4] != $"({R(product)})") continue;
            var set = IfcExporter.SplitStepArguments(Find(int.Parse(arguments[5][1..], CultureInfo.InvariantCulture)).Args);
            foreach (string token in IfcExporter.SplitStepArguments(set[5][1..^1]))
            {
                var quantity = Find(int.Parse(token[1..], CultureInfo.InvariantCulture));
                if (quantity.Type != "IFCQUANTITYLENGTH") continue;
                var values = IfcExporter.SplitStepArguments(quantity.Args);
                result[values[0].Trim('\'')] = double.Parse(values[3], CultureInfo.InvariantCulture);
            }
        }
        return result;
    }

    /// <summary>The world origin and the X axis of a local placement, composing the chain of parents.</summary>
    public (double[] Origin, double[] XAxis) WorldPlacement(int placement)
    {
        var (origin, axes) = Compose(placement);
        return (origin, axes[0]);
    }

    private (double[] Origin, double[][] Axes) Compose(int placementId)
    {
        var arguments = IfcExporter.SplitStepArguments(Find(placementId).Args);
        var axis = IfcExporter.SplitStepArguments(Find(Id(arguments[1])).Args);
        double[] local = Numbers(Find(Id(axis[0])).Args);
        double[] z = axis[1] == "$" ? [0, 0, 1] : Numbers(Find(Id(axis[1])).Args);
        double[] r = axis[2] == "$" ? [1, 0, 0] : Numbers(Find(Id(axis[2])).Args);
        double dot = r[0] * z[0] + r[1] * z[1] + r[2] * z[2];
        double[] x = [r[0] - dot * z[0], r[1] - dot * z[1], r[2] - dot * z[2]];
        double norm = Math.Sqrt(x[0] * x[0] + x[1] * x[1] + x[2] * x[2]);
        x = [x[0] / norm, x[1] / norm, x[2] / norm];
        double[] y = [z[1] * x[2] - z[2] * x[1], z[2] * x[0] - z[0] * x[2], z[0] * x[1] - z[1] * x[0]];
        if (arguments[0] == "$") return (local, [x, y, z]);

        var (parentOrigin, parentAxes) = Compose(Id(arguments[0]));
        double[] Apply(double[] v) => [.. Enumerable.Range(0, 3).Select(i => parentAxes[0][i] * v[0] + parentAxes[1][i] * v[1] + parentAxes[2][i] * v[2])];
        double[] moved = Apply(local);
        return ([parentOrigin[0] + moved[0], parentOrigin[1] + moved[1], parentOrigin[2] + moved[2]], [Apply(x), Apply(y), Apply(z)]);
    }

    private static int Id(string reference) => int.Parse(reference[1..], CultureInfo.InvariantCulture);

    private static double[] Numbers(string tuple) =>
        [.. IfcExporter.SplitStepArguments(tuple[1..^1]).Select(token => double.Parse(token, CultureInfo.InvariantCulture))];
}
