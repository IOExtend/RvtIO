// Mechanically generated from the geometry data records for the local transport benchmark.
using RvtIO.Geometry.Meshing;
using RvtIO.Internal;
using RvtIO.Parsing;
using ParserArc = RvtIO.Internal.Arc;
using Arc = RvtIO.Geometry.Meshing.Arc;

namespace RvtIO;

internal sealed partial class BrowserGRepWire
{
    private void WriteGRepData(GRepData value)
    {
        if (value.CoarseQuantityAvailability != false && !ReferenceEquals(value, _deferredQuantityRoot))
            throw Unsupported;
        // The curves of a door or window symbol have no codec here: such a block is decoded from its bytes again.
        if (value.DoorPlanSymbols != null || value.WindowPlanSymbols != null) throw Unsupported;
        Writer.Write(value.GStyleElemId);
        Writer.Write(value.Flags);
        WriteDoubles(value.BoundingBox);
        WriteDoubles(value.RootBoundingBox);
        WriteList(value.Faces, item0 => { WriteRef(item0, _writeFace ??= WriteGRepFace); });
        WriteList(value.InactiveFaces, item0 => { WriteRef(item0, _writeFace ??= WriteGRepFace); });
        WriteList(value.MeshNodes, item0 => { WriteRef(item0, WriteGeometryNode); });
        WriteList(value.NodeMeasures, item0 => { WriteRef(item0, WriteMeshNodeMeasure); });
        Writer.Write(value.CurvedSpaceBoundary);
        WriteList(value.Solids, item0 => { WriteRef(item0, WriteGRepSolid); });
        WriteList(value.DisplayOnlyNodes, item0 => { Writer.Write(item0.Item1); Writer.Write(item0.Item2); Writer.Write(item0.Item3); });
        Writer.Write(value.PreserveSourceFaceIdentity);
        Writer.Write(value.IsOpenSurface);
        WriteNullable(value.LightingBodyMeasures, value => { Writer.Write(value.Item1); Writer.Write(value.Item2); Writer.Write(value.Item3); });
        WriteNullable(value.SourceBodyMeasures, value => { Writer.Write(value.Item1); Writer.Write(value.Item2); Writer.Write(value.Item3); });
        WriteNullable(value.SourceCapAreas, value => { Writer.Write(value.Item1); Writer.Write(value.Item2); });
        WriteNullable(value.TrimmedBodyMeasures, value => { Writer.Write(value.Item1); Writer.Write(value.Item2); });
        WriteNullable(value.FilledArea, value => { Writer.Write(value); });
        Writer.Write(value.UntriangulatedFaces);
        WriteDoubles(value.Transform);
        Writer.Write(value.SymbolElemId);
        WriteDoubles(value.InstanceTransform);
        WriteList(value.Instances, item0 => { WriteRef(item0, WriteGRepInstance); });
        WriteDoubles(value.FamilyClosurePlaneOrigin);
        WriteDoubles(value.FamilyClosurePlaneNormal);
        Writer.Write(value.IsFamilyComplexCut);
        WriteNullable(value.QueueSummary, value => { Writer.Write(value.Item1); Writer.Write(value.Item2); Writer.Write(value.Item3); });
        WriteDictionary(value.QueueClassCounts, key => { Writer.Write(key); }, item => { Writer.Write(item); });
        Writer.Write(value.HasDetailLevelAlternatives);
        WriteRef(value.Coarse, WriteGRepData);
        WriteRef(value.Medium, WriteGRepData);
        WriteList(value.LightSourceFaces, item0 => { WriteRef(item0, _writeFace ??= WriteGRepFace); });
        WriteList(value.LightSourceSolids, item0 => { WriteRef(item0, WriteGRepSolid); });
        WriteList(value.ViewFacingLines, item0 => { WriteRef(item0, WriteViewFacingLine); });
        WriteList(value.CoarseStrokes, item0 => { WriteRef(item0, WriteStyledModelLine); });
        WriteRef(value.PipeElbow, WriteCoarsePipeElbow);
        WriteRef(value.ResolvedBodySource, WriteGRepInstance);
        WriteList(value.BelowFineStrokes, item0 => { WriteRef(item0, WriteStyledModelLine); });
        WriteList(value.BelowFineTopStrokes, item0 => { WriteRef(item0, WriteStyledModelLine); });
        Writer.Write(value.BodyOnlyInFine);
        Writer.Write(value.BodyOnlyAboveCoarse);
    }

    private GRepData ReadGRepData()
    {
        var geometry = new GRepData()
        {
            GStyleElemId = Reader.ReadInt32(),
            Flags = Reader.ReadUInt32(),
            BoundingBox = ReadDoubles(),
            RootBoundingBox = ReadDoubles(),
            Faces = (ReadList(() => ReadRef(_readFace ??= ReadGRepFace)!) as List<GRepFace>)!,
            InactiveFaces = (ReadList(() => ReadRef(_readFace ??= ReadGRepFace)!) as List<GRepFace>),
            MeshNodes = (ReadList(() => ReadRef(ReadGeometryNode)!) as List<GeometryNode>),
            NodeMeasures = (ReadList(() => ReadRef(ReadMeshNodeMeasure)!) as List<MeshNodeMeasure>),
            CurvedSpaceBoundary = Reader.ReadBoolean(),
            Solids = (ReadList(() => ReadRef(ReadGRepSolid)!) as List<GRepSolid>)!,
            DisplayOnlyNodes = (ReadList(() => (Reader.ReadInt32(), Reader.ReadInt32(), Reader.ReadInt32())) as List<(int Node, int Style, int RenderStyleId)>),
            PreserveSourceFaceIdentity = Reader.ReadBoolean(),
            IsOpenSurface = Reader.ReadBoolean(),
            LightingBodyMeasures = ReadNullable(() => (Reader.ReadDouble(), Reader.ReadDouble(), Reader.ReadInt32())),
            SourceBodyMeasures = ReadNullable(() => (Reader.ReadDouble(), Reader.ReadDouble(), Reader.ReadInt32())),
            SourceCapAreas = ReadNullable(() => (Reader.ReadDouble(), Reader.ReadDouble())),
            TrimmedBodyMeasures = ReadNullable(() => (Reader.ReadDouble(), Reader.ReadDouble())),
            FilledArea = ReadNullable(() => Reader.ReadDouble()),
            UntriangulatedFaces = Reader.ReadInt32(),
            Transform = ReadDoubles(),
            SymbolElemId = Reader.ReadInt32(),
            InstanceTransform = ReadDoubles(),
            Instances = (ReadList(() => ReadRef(ReadGRepInstance)!) as List<GRepInstance>)!,
            FamilyClosurePlaneOrigin = ReadDoubles(),
            FamilyClosurePlaneNormal = ReadDoubles(),
            IsFamilyComplexCut = Reader.ReadBoolean(),
            QueueSummary = ReadNullable(() => (Reader.ReadInt32(), Reader.ReadInt32(), Reader.ReadInt32())),
            QueueClassCounts = ReadDictionary(() => Reader.ReadUInt16(), () => Reader.ReadInt32()),
            HasDetailLevelAlternatives = Reader.ReadBoolean(),
            Coarse = ReadRef(ReadGRepData),
            Medium = ReadRef(ReadGRepData),
            LightSourceFaces = (ReadList(() => ReadRef(_readFace ??= ReadGRepFace)!) as List<GRepFace>),
            LightSourceSolids = (ReadList(() => ReadRef(ReadGRepSolid)!) as List<GRepSolid>),
            ViewFacingLines = (ReadList(() => ReadRef(ReadViewFacingLine)!) as List<ViewFacingLine>),
            CoarseStrokes = (ReadList(() => ReadRef(ReadStyledModelLine)!) as List<StyledModelLine>),
            PipeElbow = ReadRef(ReadCoarsePipeElbow),
            ResolvedBodySource = ReadRef(ReadGRepInstance),
            BelowFineStrokes = (ReadList(() => ReadRef(ReadStyledModelLine)!) as List<StyledModelLine>),
            BelowFineTopStrokes = (ReadList(() => ReadRef(ReadStyledModelLine)!) as List<StyledModelLine>),
            BodyOnlyInFine = Reader.ReadBoolean(),
            BodyOnlyAboveCoarse = Reader.ReadBoolean(),
        };
        return geometry;
    }

    private void WriteGRepInstance(GRepInstance value)
    {
        Writer.Write(value.SymbolElemId);
        WriteDoubles(value.Transform);
        Writer.Write(value.NodeOrder);
        WriteList(value.ViewFacingLines, item0 => { WriteRef(item0, WriteViewFacingLine); });
    }

    private GRepInstance ReadGRepInstance()
    {
        return new GRepInstance()
        {
            SymbolElemId = Reader.ReadInt32(),
            Transform = ReadDoubles()!,
            NodeOrder = Reader.ReadInt64(),
            ViewFacingLines = (ReadList(() => ReadRef(ReadViewFacingLine)!) as List<ViewFacingLine>),
        };
    }

    // Full faces start with a nullable style flag (0 or 1). Tag 2 reuses
    // the previous face's source fields within the same geometry record.
    private const byte RepeatedPatch = 2, DerivedNormalPatch = 3;

    private void WriteGRepFace(GRepFace value)
    {
        if (_compactPatches)
        {
            var previous = _previousFace;
            _previousFace = value;
            if (previous != null && SamePatchSource(previous, value))
            {
                bool derive = CanDeriveNormal(value);
                Writer.Write(derive ? DerivedNormalPatch : RepeatedPatch);
                WritePatchVector(value.OriginIfSet);
                if (!derive) WritePatchVector(value.XVectorIfSet);
                WritePatchList(value.Vertices, _writePatchPoint ??= WritePatchVector);
                if (derive) _written.Add(value.XVectorIfSet!, _written.Count + 1);
                WritePatchList(value.MeshArcs, _writeArcReference ??= WriteArcReference);
                return;
            }
        }
        Writer.Write(value.RenderStyleId.HasValue);
        if (value.RenderStyleId is { } renderStyleId) Writer.Write(renderStyleId);
        WriteDoubles(value.Envelope);
        Writer.Write(value.Orient);
        WriteDoubles(value.OriginIfSet);
        WriteDoubles(value.XVectorIfSet);
        WriteDoubles(value.YVectorIfSet);
        WriteRing(value.InnerLoopsIfSet);
        WriteRing(value.Vertices);
        WriteList(value.InnerVertices, _writeRing ??= WriteRing);
        WriteRing(value.FirstSourceLoop);
        WriteList(value.SourceLoops, _writeRing ??= WriteRing);
        WriteRing(value.AlternativeOuterVertices);
        WriteDoubles(value.AnalyticCylinderOrigin);
        WriteDoubles(value.AnalyticCylinderAxis);
        WriteDoubles(value.AnalyticCylinderReferenceDirection);
        Writer.Write(value.AnalyticCylinderRadius);
        WriteDoubles(value.MeshEdgeBounds);
        WriteDoubles(value.MeshPlaneEnvelopeCorners);
        WriteList(value.MeshArcs, _writeArcReference ??= WriteArcReference);
        Writer.Write(value.QuadratureArea.HasValue);
        if (value.QuadratureArea is { } quadratureArea) Writer.Write(quadratureArea);
        Writer.Write(value.CurvedSurface);
        Writer.Write(value.PlaneSurface);
        WriteDoubles(value.PlaneX);
        WriteDoubles(value.PlaneY);
        Writer.Write(value.SourceFace);
        Writer.Write(value.GeometryNode);
        Writer.Write(value.NodeOrder);
        Writer.Write(value.GeometryStyle);
        Writer.Write(value.GInfoFlags.HasValue);
        if (value.GInfoFlags is { } gInfoFlags) Writer.Write(gInfoFlags);
        Writer.Write(value.GInfoTag.HasValue);
        if (value.GInfoTag is { } gInfoTag) Writer.Write(gInfoTag);
        WriteList(value.SurfaceRegions, item0 => { WriteRef(item0, WriteSurfaceRegion); });
        Writer.Write(value.ExcludedFromTopPlan);
        WriteRef(value.ModelPattern, WriteModelPattern);
        Writer.Write(value.PolygonMesh);
        Writer.Write(value.PolyMeshStyle);
        Writer.Write(value.FileNormalZ.HasValue);
        if (value.FileNormalZ is { } fileNormalZ) Writer.Write(fileNormalZ);
        WriteRing(value.StoredPoints);
    }

    private GRepFace ReadGRepFace()
    {
        byte tag = Reader.ReadByte();
        if (tag is RepeatedPatch or DerivedNormalPatch)
        {
            var previous = _previousFace ?? throw new InvalidDataException("Missing geometry patch source.");
            var origin = ReadPatchVector();
            var normal = tag == RepeatedPatch ? ReadPatchVector() : null;
            var vertices = ReadPatchList(_readPatchPoint ??= ReadPatchVector) as List<double[]>;
            return _previousFace = previous with
            {
                Origin = origin!,
                XVector = tag == DerivedNormalPatch ? ReadDerivedNormal(vertices) : normal!,
                Vertices = vertices,
                MeshArcs = ReadPatchList(_readArcReference ??= ReadArcReference),
                // ReadRef restores the surface from this face's archive slot.
                Surface = null,
            };
        }
        if (tag > 1) throw new InvalidDataException("Invalid geometry face tag.");
        return _previousFace = new GRepFace()
        {
            RenderStyleId = tag == 1 ? Reader.ReadInt32() : null,
            Envelope = ReadDoubles()!,
            Orient = Reader.ReadBoolean(),
            Origin = ReadDoubles()!,
            XVector = ReadDoubles()!,
            YVector = ReadDoubles()!,
            InnerLoops = ReadRing()!,
            Vertices = ReadRing(),
            InnerVertices = ReadList(_readRing ??= () => ReadRing()!) as List<List<double[]>>,
            FirstSourceLoop = ReadRing(),
            SourceLoops = ReadList(_readRing ??= () => ReadRing()!),
            AlternativeOuterVertices = ReadRing(),
            AnalyticCylinderOrigin = ReadDoubles(),
            AnalyticCylinderAxis = ReadDoubles(),
            AnalyticCylinderReferenceDirection = ReadDoubles(),
            AnalyticCylinderRadius = Reader.ReadDouble(),
            MeshEdgeBounds = ReadDoubles(),
            MeshPlaneEnvelopeCorners = ReadDoubles(),
            MeshArcs = ReadList(_readArcReference ??= ReadArcReference),
            QuadratureArea = Reader.ReadBoolean() ? Reader.ReadDouble() : null,
            CurvedSurface = Reader.ReadBoolean(),
            PlaneSurface = Reader.ReadBoolean(),
            PlaneX = ReadDoubles(),
            PlaneY = ReadDoubles(),
            SourceFace = Reader.ReadUInt32(),
            GeometryNode = Reader.ReadInt32(),
            NodeOrder = Reader.ReadInt64(),
            GeometryStyle = Reader.ReadInt32(),
            GInfoFlags = Reader.ReadBoolean() ? Reader.ReadUInt32() : null,
            GInfoTag = Reader.ReadBoolean() ? Reader.ReadInt32() : null,
            SurfaceRegions = (ReadList(() => ReadRef(ReadSurfaceRegion)!) as List<SurfaceMaterialRegion>),
            ExcludedFromTopPlan = Reader.ReadBoolean(),
            ModelPattern = ReadRef(ReadModelPattern),
            PolygonMesh = Reader.ReadBoolean(),
            PolyMeshStyle = Reader.ReadInt32(),
            FileNormalZ = Reader.ReadBoolean() ? Reader.ReadDouble() : null,
            StoredPoints = ReadRing(),
        };
    }

    private void WriteGRepSolid(GRepSolid value)
    {
        WriteList(value.FaceIndices, item0 => { Writer.Write(item0); });
        Writer.Write(value.IsClosed);
    }

    private GRepSolid ReadGRepSolid()
    {
        return new GRepSolid()
        {
            FaceIndices = (ReadList(() => Reader.ReadInt32()) as List<int>)!,
            IsClosed = Reader.ReadBoolean(),
        };
    }

    private void WriteParserArc(ParserArc value)
    {
        WriteDoubles(value.Centre);
        WriteDoubles(value.X);
        WriteDoubles(value.Y);
        Writer.Write(value.Radius);
        Writer.Write(value.First);
        Writer.Write(value.Last);
        Writer.Write(value.Edge);
    }

    private ParserArc ReadParserArc()
    {
        return new ParserArc(ReadDoubles()!, ReadDoubles()!, ReadDoubles()!, Reader.ReadDouble(), Reader.ReadDouble(), Reader.ReadDouble(), Reader.ReadUInt32());
    }

    private void WriteMeshNodeMeasure(MeshNodeMeasure value)
    {
        Writer.Write(value.Node);
        Writer.Write(value.Area);
        Writer.Write(value.Volume);
        WriteSet(value.SourceFaces, item0 => { Writer.Write(item0); });
    }

    private MeshNodeMeasure ReadMeshNodeMeasure()
    {
        return new MeshNodeMeasure(Reader.ReadInt32(), Reader.ReadDouble(), Reader.ReadDouble())
        {
            SourceFaces = ReadSet(() => Reader.ReadUInt32()),
        };
    }

    private void WriteGeometryNode(GeometryNode value)
    {
        Writer.Write(value.Node);
        Writer.Write(value.NodeOrder);
        WriteList(value.Faces, item0 => { WriteRef(item0, WriteBrFace); });
        Writer.Write(value.Diagonal);
        WriteDoubles(value.Placement);
        WriteNullable(value.SourceMeasures, value => { Writer.Write(value.Item1); Writer.Write(value.Item2); });
        Writer.Write(value.Ghost);
        Writer.Write(value.Style);
        Writer.Write(value.RenderStyleId);
    }

    private GeometryNode ReadGeometryNode()
    {
        return new GeometryNode(Reader.ReadInt32(), Reader.ReadInt64(), ReadList(() => ReadRef(ReadBrFace)!)!, Reader.ReadDouble(), ReadDoubles())
        {
            SourceMeasures = ReadNullable(() => (Reader.ReadDouble(), Reader.ReadDouble())),
            Ghost = Reader.ReadBoolean(),
            Style = Reader.ReadInt32(),
            RenderStyleId = Reader.ReadInt32(),
        };
    }

    private void WritePlaneSurface(PlaneSurface value)
    {
        WriteDoubles(value.Origin);
        WriteDoubles(value.U);
        WriteDoubles(value.V);
        WriteDoubles(value.Normal);
    }

    private PlaneSurface ReadPlaneSurface()
    {
        return new PlaneSurface()
        {
            Origin = ReadDoubles()!,
            U = ReadDoubles()!,
            V = ReadDoubles()!,
            Normal = ReadDoubles(),
        };
    }

    private void WriteCylinderSurface(CylinderSurface value)
    {
        Writer.Write(value.Radius);
        WriteDoubles(value.Origin);
        WriteDoubles(value.Axis);
        WriteDoubles(value.Ref);
        Writer.Write(value.UScale);
        Writer.Write(value.AngleLo);
        Writer.Write(value.AngleHi);
        Writer.Write(value.HeightLo);
        Writer.Write(value.HeightHi);
        Writer.Write(value.Outer);
        Writer.Write(value.ConeHalfAngle);
    }

    private CylinderSurface ReadCylinderSurface()
    {
        return new CylinderSurface()
        {
            Radius = Reader.ReadDouble(),
            Origin = ReadDoubles()!,
            Axis = ReadDoubles()!,
            Ref = ReadDoubles()!,
            UScale = Reader.ReadDouble(),
            AngleLo = Reader.ReadDouble(),
            AngleHi = Reader.ReadDouble(),
            HeightLo = Reader.ReadDouble(),
            HeightHi = Reader.ReadDouble(),
            Outer = Reader.ReadBoolean(),
            ConeHalfAngle = Reader.ReadDouble(),
        };
    }

    private void WriteRevolvedSurface(RevolvedSurface value)
    {
        int index = _revolvedIndex++;
        if (value.ProfileAt is { } profile)
        {
            // Curve evaluators stay in the local archive and are never sent to another worker.
            if (!_keepArchiveExtras) throw Unsupported;
            (_writtenProfiles ??= new()).Add(index, profile);
        }

        WriteDoubles(value.Origin);
        WriteDoubles(value.Axis);
        Writer.Write(value.V0);
        Writer.Write(value.U0);
        WriteDoubles(value.ProfileStart);
        WriteDoubles(value.ProfileDir);
        WriteDoubles(value.ArcCenter);
        WriteDoubles(value.ArcE1);
        WriteDoubles(value.ArcE2);
        Writer.Write(value.ArcRadius);
        Writer.Write(value.ArcEps);

        WriteDoubles(value.GeEnvelope);
        Writer.Write(value.NormalReversed);
    }

    private RevolvedSurface ReadRevolvedSurface()
    {
        int index = _revolvedIndex++;
        return new RevolvedSurface()
        {
            Origin = ReadDoubles()!,
            Axis = ReadDoubles()!,
            V0 = Reader.ReadDouble(),
            U0 = Reader.ReadDouble(),
            ProfileStart = ReadDoubles(),
            ProfileDir = ReadDoubles(),
            ArcCenter = ReadDoubles(),
            ArcE1 = ReadDoubles(),
            ArcE2 = ReadDoubles(),
            ArcRadius = Reader.ReadDouble(),
            ArcEps = Reader.ReadDouble(),
            ProfileAt = _archivedProfiles?.GetValueOrDefault(index),
            GeEnvelope = ReadDoubles()!,
            NormalReversed = Reader.ReadBoolean(),
        };
    }

    private void WriteRuledSurface(RuledSurface value)
    {
        WriteRef(value.Profile0, WriteMeshCurve);
        WriteRef(value.Profile1, WriteMeshCurve);
        WriteDoubles(value.Point0);
        WriteDoubles(value.Point1);
    }

    private RuledSurface ReadRuledSurface()
    {
        return new RuledSurface()
        {
            Profile0 = ReadRef(ReadMeshCurve),
            Profile1 = ReadRef(ReadMeshCurve),
            Point0 = ReadDoubles(),
            Point1 = ReadDoubles(),
        };
    }

    private void WriteNurbsSurface(NurbsSurface value)
    {
        Writer.Write(value.DegreeU);
        Writer.Write(value.DegreeV);
        WriteDoubles(value.KnotsU);
        WriteDoubles(value.KnotsV);
        WriteList(value.ControlPoints, item => { WriteDoubles(item); });
        WriteDoubles(value.Weights);
    }

    private NurbsSurface ReadNurbsSurface()
    {
        return new NurbsSurface()
        {
            DegreeU = Reader.ReadInt32(),
            DegreeV = Reader.ReadInt32(),
            KnotsU = ReadDoubles()!,
            KnotsV = ReadDoubles()!,
            ControlPoints = (ReadList(() => ReadDoubles()!) as double[][])!,
            Weights = ReadDoubles(),
        };
    }

    private void WriteNurbs(Nurbs value)
    {
        Writer.Write(value.Degree);
        WriteDoubles(value.Knots);
        WriteList(value.ControlPoints, item => { WriteDoubles(item); });
        WriteDoubles(value.Weights);
    }

    private Nurbs ReadNurbs()
    {
        return new Nurbs()
        {
            Degree = Reader.ReadInt32(),
            Knots = ReadDoubles()!,
            ControlPoints = (ReadList(() => ReadDoubles()!) as double[][])!,
            Weights = ReadDoubles(),
        };
    }

    private void WriteArc(Arc value)
    {
        WriteDoubles(value.Center);
        Writer.Write(value.Radius);
        WriteDoubles(value.Normal);
        WriteDoubles(value.Ref);
        Writer.Write(value.Start);
        Writer.Write(value.End);
        WriteNullable(value.EdgeRange, value => { Writer.Write(value.Item1); Writer.Write(value.Item2); });
    }

    private Arc ReadArc()
    {
        return new Arc()
        {
            Center = ReadDoubles()!,
            Radius = Reader.ReadDouble(),
            Normal = ReadDoubles()!,
            Ref = ReadDoubles()!,
            Start = Reader.ReadDouble(),
            End = Reader.ReadDouble(),
            EdgeRange = ReadNullable(() => (Reader.ReadDouble(), Reader.ReadDouble())),
        };
    }

    private void WriteEllipse(Ellipse value)
    {
        WriteDoubles(value.Center);
        WriteDoubles(value.MajorAxis);
        WriteDoubles(value.MinorAxis);
        Writer.Write(value.MajorRadius);
        Writer.Write(value.MinorRadius);
        Writer.Write(value.Start);
        Writer.Write(value.End);
    }

    private Ellipse ReadEllipse()
    {
        return new Ellipse()
        {
            Center = ReadDoubles()!,
            MajorAxis = ReadDoubles()!,
            MinorAxis = ReadDoubles()!,
            MajorRadius = Reader.ReadDouble(),
            MinorRadius = Reader.ReadDouble(),
            Start = Reader.ReadDouble(),
            End = Reader.ReadDouble(),
        };
    }

    private void WriteMeshCurve(MeshCurve value)
    {
        Writer.Write((int)value.Kind);
        Writer.Write(value.Lo);
        Writer.Write(value.Hi);
        WriteDoubles(value.P0);
        WriteDoubles(value.P1);
        WriteRef(value.Arc, WriteArc);
        WriteRef(value.Nurbs, WriteNurbs);
        WriteRef(value.Ellipse, WriteEllipse);
    }

    private MeshCurve ReadMeshCurve()
    {
        return new MeshCurve()
        {
            Kind = (CurveKind)Reader.ReadInt32(),
            Lo = Reader.ReadDouble(),
            Hi = Reader.ReadDouble(),
            P0 = ReadDoubles(),
            P1 = ReadDoubles(),
            Arc = ReadRef(ReadArc),
            Nurbs = ReadRef(ReadNurbs),
            Ellipse = ReadRef(ReadEllipse),
        };
    }

    private void WriteParamCurve(ParamCurve value)
    {
        Writer.Write(value.Lo);
        Writer.Write(value.Hi);
        WriteDoubles(value.P0);
        WriteDoubles(value.P1);
        WriteRef(value.Nurbs, WriteNurbs);
        Writer.Write(value.Projected);
    }

    private ParamCurve ReadParamCurve()
    {
        return new ParamCurve()
        {
            Lo = Reader.ReadDouble(),
            Hi = Reader.ReadDouble(),
            P0 = ReadDoubles(),
            P1 = ReadDoubles(),
            Nurbs = ReadRef(ReadNurbs),
            Projected = Reader.ReadBoolean(),
        };
    }

    private void WriteMeshCoedge(MeshCoedge value)
    {
        Writer.Write(value.EdgeMarker);
        Writer.Write(value.OrientToLoop);
        Writer.Write(value.EdgeOrientToCurve);
        WriteDoubles(value.V1);
        WriteDoubles(value.V2);
        Writer.Write(value.ParamV1);
        Writer.Write(value.ParamV2);
        WriteRef(value.Curve, WriteMeshCurve);
        WriteRef(value.OrientedCurve, WriteMeshCurve);
        WriteRef(value.ParamCurve, WriteParamCurve);
        WriteDoubles(value.Start);
        WriteDoubles(value.End);
        WriteList(value.Samples, item => { WriteDoubles(item); });
        WriteDoubles(value.UvStart);
        WriteDoubles(value.UvEnd);
        WriteList(value.UvFit, item => { WriteDoubles(item); });
    }

    private MeshCoedge ReadMeshCoedge()
    {
        return new MeshCoedge()
        {
            EdgeMarker = Reader.ReadInt32(),
            OrientToLoop = Reader.ReadBoolean(),
            EdgeOrientToCurve = Reader.ReadBoolean(),
            V1 = ReadDoubles(),
            V2 = ReadDoubles(),
            ParamV1 = Reader.ReadDouble(),
            ParamV2 = Reader.ReadDouble(),
            Curve = ReadRef(ReadMeshCurve),
            OrientedCurve = ReadRef(ReadMeshCurve),
            ParamCurve = ReadRef(ReadParamCurve),
            Start = ReadDoubles(),
            End = ReadDoubles(),
            Samples = (ReadList(() => ReadDoubles()!) as double[][]),
            UvStart = ReadDoubles(),
            UvEnd = ReadDoubles(),
            UvFit = (ReadList(() => ReadDoubles()!) as double[][]),
        };
    }

    private void WriteLoop(Loop value)
    {
        WriteList(value.Coedges, item0 => { WriteRef(item0, WriteMeshCoedge); });
    }

    private Loop ReadLoop()
    {
        return new Loop()
        {
            Coedges = ReadList(() => ReadRef(ReadMeshCoedge)!)!,
        };
    }

    private void WriteBrFace(BrFace value)
    {
        Writer.Write(value.Marker);
        Writer.Write((int)value.SurfaceKind);
        // GeometryData.KeepSceneMeshNodeFacts uses only the marker and curvature.
        // Write the remaining fields as empty after WriteRef has tracked the original
        // face. The scene renders the separate GRepFace polygons.
        if (_sceneMeshFactsOnly) value = EmptyMeshDetails;
        Writer.Write(value.OrientToSurface);
        Writer.Write(value.Flipped);
        WriteDoubles(value.Envelope);
        WriteRef(value.Plane, WritePlaneSurface);
        WriteRef(value.Cylinder, WriteCylinderSurface);
        WriteRef(value.Revolved, WriteRevolvedSurface);
        WriteRef(value.Ruled, WriteRuledSurface);
        WriteRef(value.Nurbs, WriteNurbsSurface);
        WriteList(value.Loops, item0 => { WriteRef(item0, WriteLoop); });
        _solidFaces.Add(value);
    }

    private BrFace ReadBrFace()
    {
        var value = new BrFace()
        {
            Marker = Reader.ReadInt32(),
            SurfaceKind = (SurfaceKind)Reader.ReadInt32(),
            OrientToSurface = Reader.ReadBoolean(),
            Flipped = Reader.ReadBoolean(),
            Envelope = ReadDoubles(),
            Plane = ReadRef(ReadPlaneSurface),
            Cylinder = ReadRef(ReadCylinderSurface),
            Revolved = ReadRef(ReadRevolvedSurface),
            Ruled = ReadRef(ReadRuledSurface),
            Nurbs = ReadRef(ReadNurbsSurface),
            Loops = ReadList(() => ReadRef(ReadLoop)!)!,
        };
        _solidFaces.Add(value);
        return value;
    }

}
