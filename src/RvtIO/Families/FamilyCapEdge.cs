namespace RvtIO.Families;

/// <summary>The path of a sweep picked from the edges of a cap of an extrusion. The file keeps a copy of the curves, in place, and
/// each member of the path names the edge it was picked from: a profile curve of the extrusion on one of its caps. The edge lies
/// where the line of that curve does, on the plane of the cap, so a parameter that moves the line or the cap moves the path.</summary>
internal static class FamilyCapEdge
{
    private const double Tolerance = 1e-6; // feet

    /// <summary>The line a member of a 3D path stands for when it was picked from the edge <paramref name="edgeTag"/> of
    /// <paramref name="extrusion"/>: the line of the profile curve that edge belongs to, moved along the normal of the extrusion to
    /// the cap where the curve of the path lies, and what it is a copy of. <paramref name="start"/> and <paramref name="end"/> are
    /// the ends of that curve. The cap is the one the curve lies on: the plane of the start or of the end of the extrusion, and
    /// one of them only. The number the history gives the edge (0 for the cap with the larger offset, 1 for the other, whichever of
    /// them is the start) must agree. Null with <paramref name="why"/> when the edge is no edge of a straight or arc profile curve on a
    /// cap, the extrusion is a blend or not along an axis, the curve lies on neither cap or on both, or the number disagrees.</summary>
    internal static (FamilySketchLine Line, FamilyEdgeCopy Copy)? Pick(FamilyExtrusionRecord extrusion, int edgeTag,
        IReadOnlyList<FamilySketchLine> lines, int lineId, int sketchId, int member, double[] start, double[] end, out string? why)
    {
        why = null;
        // A blend lists the edges of its profiles as 13, the tag of the curve and a number for the profile (1 for the bottom one,
        // at the start, and 0 for the top one, at the end); the history of an extrusion gives them as 1, the curve and the cap.
        int[]? edge = null;
        FamilyProfileCurve curve = default;
        int key = 0;
        bool found = extrusion.EdgeHistory.TryGetValue(edgeTag, out edge)
            && (extrusion.Blend == null
                ? edge is [1, var curveKey, 0 or 1] && extrusion.ProfileCurves.TryGetValue(key = curveKey, out curve)
                : extrusion.Blend.Steps == null && edge is [13, var tag, 0 or 1] && extrusion.ProfileCurves.TryGetValue(key = edge[2] == 1 ? tag : ~tag, out curve));
        if (!found)
        {
            why = $"edge {edgeTag} of {extrusion.Id} is no edge of a profile curve on a cap";
            return null;
        }
        var source = lines.FirstOrDefault(line => line.Id == curve.LineId);
        if (source is not { Ellipse: null } || source.IsStraight != (source.Arc == null))
        {
            why = $"the curve of edge {edgeTag} of {extrusion.Id} is no line or arc";
            return null;
        }
        if (Axis(extrusion.PlaneNormal) is not int axis)
        {
            why = $"{extrusion.Id} is not along an axis";
            return null;
        }
        double[] caps = [CapAt(extrusion, axis, extrusion.Start), CapAt(extrusion, axis, extrusion.End)];
        bool On(double cap) => Math.Abs(start[axis] - cap) <= Tolerance && Math.Abs(end[axis] - cap) <= Tolerance;
        if (On(caps[0]) == On(caps[1]))
        {
            why = $"the curve of edge {edgeTag} of {extrusion.Id} lies on {(On(caps[0]) ? "both caps" : "neither cap")}";
            return null;
        }
        bool atEnd = On(caps[1]);
        // The history numbers the caps by their offset, the larger one 0: a curve whose edge says otherwise is not where the file
        // says, and is not read. A blend numbers its profiles, not its offsets; the curve is of the profile of the cap it lies on.
        if (extrusion.Blend != null ? edge![2] != (atEnd ? 0 : 1)
            : edge![2] != ((atEnd ? extrusion.End > extrusion.Start : extrusion.Start > extrusion.End) ? 0 : 1))
        {
            why = $"the curve of edge {edgeTag} of {extrusion.Id} lies on the {(atEnd ? "end" : "start")} cap, which the history numbers {1 - edge[2]}";
            return null;
        }
        double[] Moved(double[] point) => [.. point.Select((c, i) => i == axis ? caps[atEnd ? 1 : 0] : c)];
        var moved = source.Arc is { } own ? own with { Center = Moved(own.Center) } : null;
        return (new FamilySketchLine(lineId, sketchId, source.IsStraight, Moved(source.Start), Moved(source.End), moved) { Member = member },
            new FamilyEdgeCopy(extrusion.Id, atEnd, source.Id));
    }

    /// <summary>The ids for the <paramref name="count"/> copies of a path: each is unused by the lines of <paramref name="lineIds"/>,
    /// by the halves of the circles of those lines (<see cref="FamilySketchLine.HalfId"/>), made now or when the profile of the sweep
    /// is read, and by the copies already made (<paramref name="copyIds"/>). The first copy takes <paramref name="count"/> below
    /// every one of them, where they leave room, or the next unused id below that; where they leave none, the copies take the
    /// unused ids above them, the lowest first. No copy takes <see cref="int.MinValue"/>, which is what a reference to an id no
    /// element has is read as (a witness that names nothing must not name a copy). Null when the ids run out.</summary>
    internal static int? CopyIdBelow(IEnumerable<int> lineIds, IEnumerable<int> copyIds, int count)
    {
        var used = new HashSet<int>(copyIds);
        foreach (int id in lineIds)
        {
            used.Add(id);
            used.Add(FamilySketchLine.HalfId(id, 0));
            used.Add(FamilySketchLine.HalfId(id, 1));
        }
        const long Floor = (long)int.MinValue + 1;
        long start = used.Count == 0 ? -1 : Math.Min(-1L, (long)used.Min() - 1);
        if (count == 0) return (int)Math.Max(start, Floor);
        // Down from the start to the floor, then up from the start (or the floor, where there is no room below the ids in use) to -1.
        IEnumerable<long> Candidates()
        {
            for (long id = start; id >= Floor; id--) yield return id;
            for (long id = Math.Max(start + 1, Floor); id <= -1; id++) yield return id;
        }
        int made = 0;
        long first = 0;
        foreach (long candidate in Candidates())
        {
            if (used.Contains((int)candidate)) continue;
            if (made++ == 0) first = candidate;
            if (made == count) return (int)first;
        }
        return null;
    }

    /// <summary>The cap the copies of a path are the edges of (the end cap or the start cap of one extrusion), each copy of a
    /// curve of its own. Null with <paramref name="why"/> when they are edges of several caps, or two of them of one curve.</summary>
    internal static FamilyEdgeCopy? OneCap(IEnumerable<FamilyEdgeCopy> copies, out string? why)
    {
        var list = copies.ToList();
        why = null;
        if (list.Select(copy => (copy.ExtrusionId, copy.EndCap)).Distinct().Count() != 1) why = "edges of several caps";
        else if (list.Select(copy => copy.SourceLine).Distinct().Count() != list.Count) why = "an edge picked twice";
        return why == null ? list[0] : null;
    }

    /// <summary>A point on the plane of the end cap (<paramref name="end"/>) or of the start cap of an extrusion along an axis.</summary>
    internal static double[] CapOrigin(FamilyExtrusionRecord extrusion, bool end)
    {
        int axis = Axis(extrusion.PlaneNormal)!.Value;
        return [.. extrusion.PlaneOrigin.Select((c, i) => i == axis ? CapAt(extrusion, axis, end ? extrusion.End : extrusion.Start) : c)];
    }

    /// <summary>The joins of the copies of consecutive curves of a path (the last one and the first, when it closes): those the
    /// curves they are copies of have, end for end, since a copy runs as its line does. Null with <paramref name="why"/> when two
    /// consecutive curves are not joined where they meet: the corner would not follow the profile.</summary>
    internal static List<FamilySketchJoint>? Joins(IReadOnlyList<FamilyProfileCurve> path, bool closed,
        IReadOnlyDictionary<int, FamilyEdgeCopy> copies, IReadOnlyList<FamilySketchJoint> joints, out string? why)
    {
        why = null;
        var made = new List<FamilySketchJoint>();
        for (int i = 0; i + (closed ? 0 : 1) < path.Count; i++)
        {
            var (before, after) = (path[i], path[(i + 1) % path.Count]);
            int stops = before.Reversed ? 0 : 1, starts = after.Reversed ? 1 : 0;
            int first = copies[before.LineId].SourceLine, second = copies[after.LineId].SourceLine;
            if (!joints.Any(j => j.LineId == first && j.End == stops && j.OtherLineId == second && j.OtherEnd == starts
                || j.LineId == second && j.End == starts && j.OtherLineId == first && j.OtherEnd == stops))
            {
                why = $"edges {before.LineId} and {after.LineId} are not joined";
                return null;
            }
            made.Add(new(before.LineId, stops, after.LineId, starts));
        }
        return made;
    }

    // Where along its axis the plane of a cap of an extrusion lies, offset from the plane of its sketch.
    private static double CapAt(FamilyExtrusionRecord extrusion, int axis, double offset) =>
        extrusion.PlaneOrigin[axis] + Math.Sign(extrusion.PlaneNormal[axis]) * offset;

    // The axis a unit vector runs along, or null.
    private static int? Axis(double[] normal) => Enumerable.Range(0, 3).Where(i => Math.Abs(Math.Abs(normal[i]) - 1) <= 1e-9
        && Enumerable.Range(0, 3).All(j => j == i || Math.Abs(normal[j]) <= 1e-9)).Select(i => (int?)i).FirstOrDefault();
}
