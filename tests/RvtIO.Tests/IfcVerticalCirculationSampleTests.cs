using System.Text.RegularExpressions;
using RvtIO.Ifc;
using Xunit;

namespace RvtIO.Tests;

/// <summary>Ramps and elevators of the Autodesk sample "Snowdon Towers Sample Architectural" (installed with Revit 2024 and
/// 2025). The sample has two monolithic ramps (no flights) and two hydraulic elevators of Vertical Circulation; it has no
/// escalators. The layouts it lacks are covered by <see cref="IfcRampTests"/> and <see cref="IfcTransportElementTests"/>.</summary>
public class IfcVerticalCirculationSampleTests
{
    private const string Sample = "Snowdon Towers Sample Architectural.rvt";
    private static readonly string[] Ramps = ["832422", "1501264"];
    private static readonly string[] Elevators = ["716293", "724864"];

    [SkippableFact]
    public void SnowdonTowers_RampsAndElevatorsHaveTheirOwnClasses()
    {
        var info = new RvtFileReader(new RvtReaderOptions { R22Layout = true }).Read(TestFiles.Find(Sample));
        string path = TestFiles.Scratch("snowdon-vertical-circulation.ifc");
        var records = new Dictionary<string, (string Class, string[] Args)>();
        try
        {
            new IfcExporter { Profile = IfcProfile.Current }.Export(info, path);
            foreach (string line in File.ReadLines(path))
                if (Regex.Match(line, @"^(#\d+)=([A-Z0-9]+)\((.*)\);$") is { Success: true } record)
                    records[record.Groups[1].Value] = (record.Groups[2].Value, IfcExporter.SplitStepArguments(record.Groups[3].Value));
        }
        finally
        {
            File.Delete(path);
        }

        List<(string Id, string[] Args)> Of(string ifcClass) =>
            records.Where(pair => pair.Value.Class == ifcClass).Select(pair => (pair.Key, pair.Value.Args)).ToList();
        static string[] Refs(string list) => list.Trim('(', ')').Split(',');
        // The property sets of an object: name, then property name and value.
        Dictionary<string, Dictionary<string, string>> Sets(IEnumerable<string> setIds) => setIds
            .Select(id => records[id])
            .Where(set => set.Class == "IFCPROPERTYSET")
            .ToDictionary(set => set.Args[2].Trim('\''), set => Refs(set.Args[4]).Select(id => records[id].Args)
                .ToDictionary(property => property[0].Trim('\''), property => property[2]));
        Dictionary<string, Dictionary<string, string>> SetsOf(string id) => Sets(Of("IFCRELDEFINESBYPROPERTIES")
            .Where(relation => Refs(relation.Args[4]).Contains(id)).Select(relation => relation.Args[5]));
        bool Contained(string id) => Of("IFCRELCONTAINEDINSPATIALSTRUCTURE").Any(relation => Refs(relation.Args[4]).Contains(id));

        var tagged = records.Where(pair => pair.Value.Args.Length > 7).ToLookup(pair => pair.Value.Args[7].Trim('\''));
        Assert.All(Ramps.Concat(Elevators), tag => Assert.DoesNotContain(tagged[tag], pair => pair.Value.Class == "IFCBUILDINGELEMENTPROXY"));

        // Each ramp: a container without geometry that aggregates the IfcRamp with the body and the two hosted railings.
        Assert.Equal(2 * Ramps.Length, Of("IFCRAMP").Count);
        Assert.Empty(Of("IFCRAMPFLIGHT"));
        foreach (string tag in Ramps)
        {
            var parts = tagged[tag].Where(pair => pair.Value.Class == "IFCRAMP").ToList();
            var container = Assert.Single(parts, pair => pair.Value.Args[6] == "$");
            var body = Assert.Single(parts, pair => pair.Value.Args[6] != "$");
            var aggregate = Assert.Single(Of("IFCRELAGGREGATES"), relation => relation.Args[4] == container.Key);
            string[] aggregated = Refs(aggregate.Args[5]);
            Assert.Contains(body.Key, aggregated);
            Assert.Equal(["IFCRAILING", "IFCRAILING"], aggregated.Where(id => id != body.Key).Select(id => records[id].Class));
            Assert.True(Contained(container.Key));
            Assert.Contains("Pset_RampCommon", SetsOf(container.Key).Keys);
        }

        Assert.Equal(Elevators.Length, Of("IFCTRANSPORTELEMENT").Count);
        var type = Assert.Single(Of("IFCTRANSPORTELEMENTTYPE"));
        Assert.Equal(".ELEVATOR.", type.Args[9]);
        Assert.Equal("'3500 lbs'", type.Args[2]);
        Assert.Contains("Pset_TransportElementCommon", Sets(Refs(type.Args[5])).Keys);
        var typed = Assert.Single(Of("IFCRELDEFINESBYTYPE"), relation => relation.Args[5] == type.Id);
        foreach (string tag in Elevators)
        {
            var elevator = Assert.Single(tagged[tag], pair => pair.Value.Class == "IFCTRANSPORTELEMENT");
            Assert.Equal($"'Elevator-Hydraulic:3500 lbs:{tag}'", elevator.Value.Args[2]);
            Assert.Equal(".ELEVATOR.", elevator.Value.Args[8]);
            Assert.NotEqual("$", elevator.Value.Args[5]);
            Assert.NotEqual("$", elevator.Value.Args[6]);
            Assert.True(Contained(elevator.Key));
            Assert.Contains(elevator.Key, Refs(typed.Args[4]));
            Assert.Equal("IFCIDENTIFIER('3500 lbs')", SetsOf(elevator.Key)["Pset_TransportElementCommon"]["Reference"]);
        }

        // The elevator doors are Specialty Equipment and stay proxies.
        Assert.Contains(Of("IFCBUILDINGELEMENTPROXY"), proxy => proxy.Args[2].StartsWith("'Elevator Door-Center:", StringComparison.Ordinal));
    }
}
