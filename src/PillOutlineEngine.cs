using System;
using System.Collections.Generic;
using Rhino.Geometry;

namespace Buraqueira_Tools
{
    public enum PillOutlineBoundaryMode
    {
        /// <summary>Contorno mais externo global de todo o conjunto (ideal para edifícios compostos por várias peças/paredes).</summary>
        GlobalOuter = 0,
        /// <summary>Contorno mais externo individual por objeto (ideal para vários blocos/edifícios separados em masterplan).</summary>
        PerObjectOuter = 1,
        /// <summary>Silhueta local por normal de face (classifica qualquer transição frente/verso como externo).</summary>
        LocalSilhouette = 2
    }

    public readonly struct PillOutlineEdge
    {
        public readonly Point3d P0;
        public readonly Point3d P1;
        public readonly Point3d Mid;
        public readonly Vector3d Normal0;
        public readonly Vector3d Normal1;
        public readonly bool IsNaked;
        public readonly bool IsNonManifold;
        public readonly double CosDihedral;

        public PillOutlineEdge(
            Point3d p0,
            Point3d p1,
            Vector3d normal0,
            Vector3d normal1,
            bool isNaked,
            bool isNonManifold)
        {
            P0 = p0;
            P1 = p1;
            Mid = new Point3d(0.5 * (p0.X + p1.X), 0.5 * (p0.Y + p1.Y), 0.5 * (p0.Z + p1.Z));
            Normal0 = normal0;
            Normal1 = normal1;
            IsNaked = isNaked;
            IsNonManifold = isNonManifold;
            CosDihedral = isNaked ? -1.0 : Math.Max(-1.0, Math.Min(1.0, Vector3d.Multiply(normal0, normal1)));
        }
    }

    public readonly struct PillOutlineTriangle
    {
        public readonly Point3d A;
        public readonly Point3d B;
        public readonly Point3d C;

        public PillOutlineTriangle(Point3d a, Point3d b, Point3d c)
        {
            A = a;
            B = b;
            C = c;
        }
    }

    public sealed class PillOutlineMeshData
    {
        public Mesh RenderMesh { get; }
        public PillOutlineEdge[] Edges { get; }
        public PillOutlineTriangle[] Triangles { get; }
        public bool IsClosedSolid { get; }
        public BoundingBox Bounds { get; }

        public PillOutlineMeshData(
            Mesh renderMesh,
            PillOutlineEdge[] edges,
            bool isClosedSolid,
            BoundingBox bounds,
            PillOutlineTriangle[] triangles = null)
        {
            RenderMesh = renderMesh;
            Edges = edges ?? Array.Empty<PillOutlineEdge>();
            Triangles = triangles ?? Array.Empty<PillOutlineTriangle>();
            IsClosedSolid = isClosedSolid;
            Bounds = bounds;
        }
    }

    /// <summary>
    /// Motor geométrico puro para separar o Contorno Mais Externo (silhueta externa tocando o fundo)
    /// das Arestas Internas Visíveis (paredes internas, vãos, pátios e vincos), imune a malhas não soldadas.
    /// </summary>
    public static class PillOutlineEngine
    {
        private readonly struct QuantizedPoint : IEquatable<QuantizedPoint>, IComparable<QuantizedPoint>
        {
            public readonly long X;
            public readonly long Y;
            public readonly long Z;

            public QuantizedPoint(Point3d p, double invTol)
            {
                X = (long)Math.Round(p.X * invTol);
                Y = (long)Math.Round(p.Y * invTol);
                Z = (long)Math.Round(p.Z * invTol);
            }

            public bool Equals(QuantizedPoint other) => X == other.X && Y == other.Y && Z == other.Z;
            public override bool Equals(object obj) => obj is QuantizedPoint other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = X.GetHashCode();
                    h = (h * 397) ^ Y.GetHashCode();
                    h = (h * 397) ^ Z.GetHashCode();
                    return h;
                }
            }

            public int CompareTo(QuantizedPoint other)
            {
                int c = X.CompareTo(other.X);
                if (c != 0) return c;
                c = Y.CompareTo(other.Y);
                if (c != 0) return c;
                return Z.CompareTo(other.Z);
            }
        }

        private readonly struct EdgeKey : IEquatable<EdgeKey>
        {
            public readonly QuantizedPoint A;
            public readonly QuantizedPoint B;

            public EdgeKey(QuantizedPoint p0, QuantizedPoint p1)
            {
                if (p0.CompareTo(p1) <= 0) { A = p0; B = p1; }
                else { A = p1; B = p0; }
            }

            public bool Equals(EdgeKey other) => A.Equals(other.A) && B.Equals(other.B);
            public override bool Equals(object obj) => obj is EdgeKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked { return (A.GetHashCode() * 397) ^ B.GetHashCode(); }
            }
        }

        private sealed class EdgeAccum
        {
            public Point3d P0;
            public Point3d P1;
            public Vector3d N0;
            public Vector3d N1;
            public int Count;
        }

        public static PillOutlineMeshData PrepareFromMesh(Mesh sourceMesh, double weldTolerance = 1e-4)
        {
            if (sourceMesh == null || !sourceMesh.IsValid || sourceMesh.Faces.Count == 0)
                return null;

            Mesh mesh = sourceMesh.DuplicateMesh();
            if (mesh == null) return null;

            bool isClosed = mesh.IsClosed;
            if (isClosed)
            {
                try
                {
                    if (mesh.SolidOrientation() == -1)
                        mesh.Flip(true, true, true);
                }
                catch { }
            }

            mesh.FaceNormals.ComputeFaceNormals();
            mesh.Normals.ComputeNormals();
            mesh.Compact();

            double tol = Math.Max(1e-6, weldTolerance);
            double invTol = 1.0 / tol;
            var edgeMap = new Dictionary<EdgeKey, EdgeAccum>(mesh.Faces.Count * 2);
            var triangles = new List<PillOutlineTriangle>(mesh.Faces.Count * 2);

            for (int fi = 0; fi < mesh.Faces.Count; fi++)
            {
                MeshFace f = mesh.Faces[fi];
                Vector3f fnf = mesh.FaceNormals[fi];
                double fnLen = Math.Sqrt((double)fnf.X * fnf.X + (double)fnf.Y * fnf.Y + (double)fnf.Z * fnf.Z);
                if (fnLen <= 1e-12) continue;
                Vector3d fn = new Vector3d(fnf.X / fnLen, fnf.Y / fnLen, fnf.Z / fnLen);

                Point3d a = mesh.Vertices[f.A];
                Point3d b = mesh.Vertices[f.B];
                Point3d c = mesh.Vertices[f.C];

                if (f.IsQuad)
                {
                    Point3d d = mesh.Vertices[f.D];
                    triangles.Add(new PillOutlineTriangle(a, b, c));
                    triangles.Add(new PillOutlineTriangle(a, c, d));
                    AddFaceEdge(edgeMap, a, b, fn, invTol);
                    AddFaceEdge(edgeMap, b, c, fn, invTol);
                    AddFaceEdge(edgeMap, c, d, fn, invTol);
                    AddFaceEdge(edgeMap, d, a, fn, invTol);
                }
                else
                {
                    triangles.Add(new PillOutlineTriangle(a, b, c));
                    AddFaceEdge(edgeMap, a, b, fn, invTol);
                    AddFaceEdge(edgeMap, b, c, fn, invTol);
                    AddFaceEdge(edgeMap, c, a, fn, invTol);
                }
            }

            var edges = new List<PillOutlineEdge>(edgeMap.Count);
            foreach (EdgeAccum acc in edgeMap.Values)
            {
                if (acc.P0.DistanceToSquared(acc.P1) < 1e-12) continue;
                bool isNaked = acc.Count == 1;
                bool isNonManifold = acc.Count > 2;
                edges.Add(new PillOutlineEdge(acc.P0, acc.P1, acc.N0, acc.N1, isNaked, isNonManifold));
            }

            return new PillOutlineMeshData(mesh, edges.ToArray(), isClosed, mesh.GetBoundingBox(false), triangles.ToArray());
        }

        public static PillOutlineMeshData PrepareFromBrep(Brep brep, double weldTolerance = 1e-4)
        {
            if (brep == null || !brep.IsValid) return null;

            var mp = MeshingParameters.Default;
            mp.JaggedSeams = false;
            mp.SimplePlanes = true;
            mp.RefineGrid = true;

            Mesh[] parts = Mesh.CreateFromBrep(brep, mp);
            if (parts == null || parts.Length == 0) return null;

            var combined = new Mesh();
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i] != null && parts[i].IsValid)
                    combined.Append(parts[i]);
            }
            if (combined.Faces.Count == 0) return null;

            if (brep.IsSolid && brep.SolidOrientation == BrepSolidOrientation.Inward)
                combined.Flip(true, true, true);

            return PrepareFromMesh(combined, weldTolerance);
        }

        private static void AddFaceEdge(
            Dictionary<EdgeKey, EdgeAccum> map,
            Point3d p0,
            Point3d p1,
            Vector3d faceNormal,
            double invTol)
        {
            var q0 = new QuantizedPoint(p0, invTol);
            var q1 = new QuantizedPoint(p1, invTol);
            if (q0.Equals(q1)) return;

            var key = new EdgeKey(q0, q1);
            if (!map.TryGetValue(key, out EdgeAccum acc))
            {
                acc = new EdgeAccum
                {
                    P0 = p0,
                    P1 = p1,
                    N0 = faceNormal,
                    N1 = faceNormal,
                    Count = 1
                };
                map[key] = acc;
            }
            else
            {
                if (acc.Count == 1) acc.N1 = faceNormal;
                acc.Count++;
            }
        }

        /// <summary>
        /// Classifica um conjunto de objetos usando o modo selecionado:
        /// GlobalOuter (máscara 2D externa compartilhada), PerObjectOuter (máscara 2D por objeto) ou LocalSilhouette.
        /// </summary>
        public static void ClassifyScene(
            IList<PillOutlineMeshData> meshes,
            Vector3d parallelTowardCameraUnit,
            Point3d cameraLocation,
            bool isPerspective,
            double creaseAngleDeg,
            PillOutlineBoundaryMode boundaryMode,
            List<Line> outerLines,
            List<Line> innerLines,
            int maskResolution = 512)
        {
            if (meshes == null || meshes.Count == 0) return;

            if (boundaryMode == PillOutlineBoundaryMode.LocalSilhouette)
            {
                for (int i = 0; i < meshes.Count; i++)
                    ClassifyEdges(meshes[i], parallelTowardCameraUnit, cameraLocation, isPerspective, creaseAngleDeg, outerLines, innerLines);
                return;
            }

            if (boundaryMode == PillOutlineBoundaryMode.PerObjectOuter)
            {
                var single = new PillOutlineMeshData[1];
                for (int i = 0; i < meshes.Count; i++)
                {
                    if (meshes[i] == null) continue;
                    single[0] = meshes[i];
                    ClassifyWithExteriorMask(single, parallelTowardCameraUnit, cameraLocation, isPerspective, creaseAngleDeg, outerLines, innerLines, maskResolution);
                }
                return;
            }

            // GlobalOuter: rasteriza todas as peças juntas para distinguir o contorno mais externo real de paredes/vãos internos
            ClassifyWithExteriorMask(meshes, parallelTowardCameraUnit, cameraLocation, isPerspective, creaseAngleDeg, outerLines, innerLines, maskResolution);
        }

        /// <summary>
        /// Classificação local pura (sem máscara 2D de fundo).
        /// </summary>
        public static void ClassifyEdges(
            PillOutlineMeshData data,
            Vector3d parallelTowardCameraUnit,
            Point3d cameraLocation,
            bool isPerspective,
            double creaseAngleDeg,
            List<Line> outerLines,
            List<Line> innerLines)
        {
            if (data == null || data.Edges == null || data.Edges.Length == 0) return;

            double clampedDeg = Math.Max(0.0, Math.Min(179.0, creaseAngleDeg));
            double cosThreshold = Math.Cos(clampedDeg * Math.PI / 180.0);
            const double eps = 1e-6;

            PillOutlineEdge[] edges = data.Edges;
            for (int i = 0; i < edges.Length; i++)
            {
                PillOutlineEdge e = edges[i];

                if (e.IsNaked)
                {
                    outerLines?.Add(new Line(e.P0, e.P1));
                    continue;
                }

                Vector3d viewDir = ResolveEdgeViewDir(e.Mid, parallelTowardCameraUnit, cameraLocation, isPerspective);
                double d0 = Vector3d.Multiply(e.Normal0, viewDir);
                double d1 = Vector3d.Multiply(e.Normal1, viewDir);

                bool front0 = d0 >= -eps;
                bool front1 = d1 >= -eps;

                if (front0 != front1)
                {
                    outerLines?.Add(new Line(e.P0, e.P1));
                }
                else if (front0 && front1)
                {
                    if (e.IsNonManifold || e.CosDihedral < cosThreshold)
                        innerLines?.Add(new Line(e.P0, e.P1));
                }
                else if (!data.IsClosedSolid)
                {
                    if (e.IsNonManifold || e.CosDihedral < cosThreshold)
                        innerLines?.Add(new Line(e.P0, e.P1));
                }
            }
        }

        private static Vector3d ResolveEdgeViewDir(Point3d mid, Vector3d parallelTowardCam, Point3d camLoc, bool isPerspective)
        {
            if (!isPerspective) return parallelTowardCam;
            double dx = camLoc.X - mid.X;
            double dy = camLoc.Y - mid.Y;
            double dz = camLoc.Z - mid.Z;
            double len = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            return len > 1e-12 ? new Vector3d(dx / len, dy / len, dz / len) : parallelTowardCam;
        }

        // ======================== MÁSCARA 2D DE CONTORNO EXTERNO REAL ========================

        private readonly struct CameraFrame
        {
            public readonly Vector3d Right;
            public readonly Vector3d Up;
            public readonly Vector3d TowardCam;
            public readonly Point3d Origin;
            public readonly bool IsPerspective;

            public CameraFrame(Vector3d towardCamUnit, Point3d camLoc, bool isPerspective)
            {
                TowardCam = Normalize(towardCamUnit, new Vector3d(0, 0, 1));
                Vector3d worldUp = Math.Abs(TowardCam.Z) < 0.99 ? new Vector3d(0, 0, 1) : new Vector3d(0, 1, 0);
                // Right = worldUp × TowardCam
                Vector3d r = Cross(worldUp, TowardCam);
                Right = Normalize(r, new Vector3d(1, 0, 0));
                Up = Normalize(Cross(TowardCam, Right), new Vector3d(0, 1, 0));
                Origin = camLoc;
                IsPerspective = isPerspective;
            }

            public bool Project(Point3d p, out double u, out double v)
            {
                if (!IsPerspective)
                {
                    u = p.X * Right.X + p.Y * Right.Y + p.Z * Right.Z;
                    v = p.X * Up.X + p.Y * Up.Y + p.Z * Up.Z;
                    return true;
                }

                double dx = p.X - Origin.X;
                double dy = p.Y - Origin.Y;
                double dz = p.Z - Origin.Z;
                // Profundidade à frente da câmera (oposto de TowardCam)
                double depth = -(dx * TowardCam.X + dy * TowardCam.Y + dz * TowardCam.Z);
                if (depth <= 1e-4)
                {
                    u = 0; v = 0;
                    return false;
                }
                double invD = 1.0 / depth;
                u = (dx * Right.X + dy * Right.Y + dz * Right.Z) * invD;
                v = (dx * Up.X + dy * Up.Y + dz * Up.Z) * invD;
                return true;
            }

            private static Vector3d Cross(Vector3d a, Vector3d b) =>
                new Vector3d(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

            private static Vector3d Normalize(Vector3d v, Vector3d fallback)
            {
                double l = Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
                return l > 1e-12 ? new Vector3d(v.X / l, v.Y / l, v.Z / l) : fallback;
            }
        }

        private static void ClassifyWithExteriorMask(
            IList<PillOutlineMeshData> meshes,
            Vector3d parallelTowardCameraUnit,
            Point3d cameraLocation,
            bool isPerspective,
            double creaseAngleDeg,
            List<Line> outerLines,
            List<Line> innerLines,
            int maskResolution)
        {
            // 1) Coleta candidatos locais (silhuetas/bordas + vincos visíveis) e verifica se há triângulos para rasterizar
            var localSilhouettes = new List<Line>();
            var localCreases = new List<Line>();
            int totalTris = 0;

            for (int i = 0; i < meshes.Count; i++)
            {
                PillOutlineMeshData m = meshes[i];
                if (m == null) continue;
                totalTris += m.Triangles?.Length ?? 0;
                ClassifyEdges(m, parallelTowardCameraUnit, cameraLocation, isPerspective, creaseAngleDeg, localSilhouettes, localCreases);
            }

            if (localSilhouettes.Count == 0 && localCreases.Count == 0) return;

            if (totalTris == 0)
            {
                // Sem triângulos (ex.: dados sintéticos sem malha): cai para classificação local
                outerLines?.AddRange(localSilhouettes);
                innerLines?.AddRange(localCreases);
                return;
            }

            // 2) Constrói frame 2D de câmera e calcula bounding box 2D dos triângulos projetados
            var frame = new CameraFrame(parallelTowardCameraUnit, cameraLocation, isPerspective);
            double minU = double.MaxValue, maxU = double.MinValue;
            double minV = double.MaxValue, maxV = double.MinValue;

            for (int mi = 0; mi < meshes.Count; mi++)
            {
                PillOutlineTriangle[] tris = meshes[mi]?.Triangles;
                if (tris == null) continue;
                for (int ti = 0; ti < tris.Length; ti++)
                {
                    ExpandBounds(frame, tris[ti].A, ref minU, ref maxU, ref minV, ref maxV);
                    ExpandBounds(frame, tris[ti].B, ref minU, ref maxU, ref minV, ref maxV);
                    ExpandBounds(frame, tris[ti].C, ref minU, ref maxU, ref minV, ref maxV);
                }
            }

            double spanU = maxU - minU;
            double spanV = maxV - minV;
            if (spanU <= 1e-9 || spanV <= 1e-9 || double.IsInfinity(spanU) || double.IsInfinity(spanV))
            {
                outerLines?.AddRange(localSilhouettes);
                innerLines?.AddRange(localCreases);
                return;
            }

            // 3) Rasteriza todos os triângulos em uma máscara binária 2D com margem de 6 pixels
            int maxDim = Math.Max(128, Math.Min(768, maskResolution));
            const int margin = 6;
            double scale = (maxDim - 2 * margin) / Math.Max(spanU, spanV);
            int width = Math.Max(16, (int)Math.Ceiling(spanU * scale) + 2 * margin + 1);
            int height = Math.Max(16, (int)Math.Ceiling(spanV * scale) + 2 * margin + 1);

            byte[] filled = new byte[width * height];

            for (int mi = 0; mi < meshes.Count; mi++)
            {
                PillOutlineTriangle[] tris = meshes[mi]?.Triangles;
                if (tris == null) continue;
                for (int ti = 0; ti < tris.Length; ti++)
                {
                    PillOutlineTriangle t = tris[ti];
                    if (!frame.Project(t.A, out double ua, out double va)) continue;
                    if (!frame.Project(t.B, out double ub, out double vb)) continue;
                    if (!frame.Project(t.C, out double uc, out double vc)) continue;

                    double ax = (ua - minU) * scale + margin;
                    double ay = (va - minV) * scale + margin;
                    double bx = (ub - minU) * scale + margin;
                    double by = (vb - minV) * scale + margin;
                    double cx = (uc - minU) * scale + margin;
                    double cy = (vc - minV) * scale + margin;

                    RasterizeTriangle(filled, width, height, ax, ay, bx, by, cx, cy);
                }
            }

            // 4) Flood-fill BFS a partir da borda (0,0) nos pixels vazios -> marca EXCLUSIVAMENTE o fundo externo!
            //    Pátios internos e vãos cercados pelo edifício ficam com exterior == 0 (classificados como internos).
            byte[] exterior = FloodFillExterior(filled, width, height);

            // 5) Avalia cada aresta candidata contra o fundo externo (subdividindo arestas longas que cruzam a borda)
            ClassifySegmentsAgainstExterior(localSilhouettes, frame, minU, minV, scale, margin, exterior, width, height, outerLines, innerLines);

            // Vincos internos nunca tocam o fundo externo (mas se algum vinco encostar no exterior por tolerância, vai para Inner mesmo)
            if (innerLines != null && localCreases.Count > 0)
                innerLines.AddRange(localCreases);
        }

        private static void ExpandBounds(CameraFrame frame, Point3d p, ref double minU, ref double maxU, ref double minV, ref double maxV)
        {
            if (!frame.Project(p, out double u, out double v)) return;
            if (u < minU) minU = u;
            if (u > maxU) maxU = u;
            if (v < minV) minV = v;
            if (v > maxV) maxV = v;
        }

        private static void RasterizeTriangle(
            byte[] mask, int w, int h,
            double ax, double ay, double bx, double by, double cx, double cy)
        {
            double area = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
            if (Math.Abs(area) < 1e-6) return;
            if (area < 0.0)
            {
                double tx = bx; bx = cx; cx = tx;
                double ty = by; by = cy; cy = ty;
            }

            int x0 = Math.Max(0, (int)Math.Floor(Math.Min(ax, Math.Min(bx, cx))));
            int x1 = Math.Min(w - 1, (int)Math.Ceiling(Math.Max(ax, Math.Max(bx, cx))));
            int y0 = Math.Max(0, (int)Math.Floor(Math.Min(ay, Math.Min(by, cy))));
            int y1 = Math.Min(h - 1, (int)Math.Ceiling(Math.Max(ay, Math.Max(by, cy))));

            double e0x = bx - ax, e0y = by - ay;
            double e1x = cx - bx, e1y = cy - by;
            double e2x = ax - cx, e2y = ay - cy;

            for (int y = y0; y <= y1; y++)
            {
                double py = y + 0.5;
                int row = y * w;
                for (int x = x0; x <= x1; x++)
                {
                    double px = x + 0.5;
                    double w0 = e0x * (py - ay) - e0y * (px - ax);
                    if (w0 < -1e-4) continue;
                    double w1 = e1x * (py - by) - e1y * (px - bx);
                    if (w1 < -1e-4) continue;
                    double w2 = e2x * (py - cy) - e2y * (px - cx);
                    if (w2 < -1e-4) continue;
                    mask[row + x] = 1;
                }
            }
        }

        private static byte[] FloodFillExterior(byte[] filled, int w, int h)
        {
            byte[] exterior = new byte[w * h];
            var queue = new int[w * h];
            int head = 0, tail = 0;

            if (filled[0] == 0)
            {
                exterior[0] = 1;
                queue[tail++] = 0;
            }

            while (head < tail)
            {
                int idx = queue[head++];
                int x = idx % w;
                int y = idx / w;

                if (x > 0)
                {
                    int ni = idx - 1;
                    if (exterior[ni] == 0 && filled[ni] == 0) { exterior[ni] = 1; queue[tail++] = ni; }
                }
                if (x + 1 < w)
                {
                    int ni = idx + 1;
                    if (exterior[ni] == 0 && filled[ni] == 0) { exterior[ni] = 1; queue[tail++] = ni; }
                }
                if (y > 0)
                {
                    int ni = idx - w;
                    if (exterior[ni] == 0 && filled[ni] == 0) { exterior[ni] = 1; queue[tail++] = ni; }
                }
                if (y + 1 < h)
                {
                    int ni = idx + w;
                    if (exterior[ni] == 0 && filled[ni] == 0) { exterior[ni] = 1; queue[tail++] = ni; }
                }
            }

            return exterior;
        }

        private static void ClassifySegmentsAgainstExterior(
            List<Line> candidates,
            CameraFrame frame,
            double minU, double minV, double scale, int margin,
            byte[] exterior, int w, int h,
            List<Line> outerLines,
            List<Line> innerLines)
        {
            const double probeDistPx = 2.2;
            const double stepPx = 3.5;

            for (int i = 0; i < candidates.Count; i++)
            {
                Line ln = candidates[i];
                if (!frame.Project(ln.From, out double u0, out double v0) ||
                    !frame.Project(ln.To, out double u1, out double v1))
                {
                    innerLines?.Add(ln);
                    continue;
                }

                double x0 = (u0 - minU) * scale + margin;
                double y0 = (v0 - minV) * scale + margin;
                double x1 = (u1 - minU) * scale + margin;
                double y1 = (v1 - minV) * scale + margin;

                double dx = x1 - x0;
                double dy = y1 - y0;
                double lenPx = Math.Sqrt(dx * dx + dy * dy);
                if (lenPx < 0.25)
                {
                    // Aresta quase perpendicular à tela (encurtada)
                    bool touches = SampleExterior(exterior, w, h, x0, y0, 1.0, 0.0, probeDistPx) ||
                                   SampleExterior(exterior, w, h, x0, y0, 0.0, 1.0, probeDistPx);
                    if (touches) outerLines?.Add(ln);
                    else innerLines?.Add(ln);
                    continue;
                }

                // Normal 2D unitária perpendicular ao segmento na tela
                double nx = -dy / lenPx;
                double ny = dx / lenPx;

                int steps = Math.Max(1, Math.Min(64, (int)Math.Ceiling(lenPx / stepPx)));
                bool prevOuter = false;
                int runStart = 0;

                for (int s = 0; s < steps; s++)
                {
                    double tMid = (s + 0.5) / steps;
                    double mx = x0 + dx * tMid;
                    double my = y0 + dy * tMid;
                    bool isOuter = SampleExterior(exterior, w, h, mx, my, nx, ny, probeDistPx);

                    if (s == 0)
                    {
                        prevOuter = isOuter;
                        runStart = 0;
                    }
                    else if (isOuter != prevOuter)
                    {
                        EmitSubSegment(ln, (double)runStart / steps, (double)s / steps, prevOuter, outerLines, innerLines);
                        prevOuter = isOuter;
                        runStart = s;
                    }
                }
                EmitSubSegment(ln, (double)runStart / steps, 1.0, prevOuter, outerLines, innerLines);
            }
        }

        private static bool SampleExterior(byte[] exterior, int w, int h, double x, double y, double nx, double ny, double dist)
        {
            int pxA = (int)Math.Floor(x + nx * dist);
            int pyA = (int)Math.Floor(y + ny * dist);
            if (pxA < 0 || pxA >= w || pyA < 0 || pyA >= h || exterior[pyA * w + pxA] != 0)
                return true;

            int pxB = (int)Math.Floor(x - nx * dist);
            int pyB = (int)Math.Floor(y - ny * dist);
            if (pxB < 0 || pxB >= w || pyB < 0 || pyB >= h || exterior[pyB * w + pxB] != 0)
                return true;

            return false;
        }

        private static void EmitSubSegment(Line ln, double t0, double t1, bool isOuter, List<Line> outerLines, List<Line> innerLines)
        {
            Point3d a = t0 <= 1e-9 ? ln.From : ln.PointAt(t0);
            Point3d b = t1 >= 1.0 - 1e-9 ? ln.To : ln.PointAt(t1);
            var seg = new Line(a, b);
            if (isOuter) outerLines?.Add(seg);
            else innerLines?.Add(seg);
        }

        public static List<Curve> JoinLinesToCurves(IList<Line> lines, double joinTolerance = 1e-3)
        {
            var result = new List<Curve>();
            if (lines == null || lines.Count == 0) return result;

            var segs = new List<Curve>(lines.Count);
            for (int i = 0; i < lines.Count; i++)
            {
                Line ln = lines[i];
                if (ln.IsValid && ln.Length > 1e-6)
                    segs.Add(new LineCurve(ln));
            }
            if (segs.Count == 0) return result;

            Curve[] joined = Curve.JoinCurves(segs, Math.Max(1e-5, joinTolerance));
            if (joined != null && joined.Length > 0)
                result.AddRange(joined);
            else
                result.AddRange(segs);
            return result;
        }

        // ======================== CORTE 3D (QUALQUER ÂNGULO) & POCHÊ ========================

        /// <summary>
        /// Recorta triângulos e arestas de um objeto contra um plano de corte 3D qualquer (horizontal, vertical ou inclinado).
        /// Convenção Rhino ClippingPlane: mantém o semi-espaço positivo dot(P - Origem, ZAxis) >= 0.
        /// </summary>
        public static PillOutlineMeshData ClipMeshDataToPlane(PillOutlineMeshData data, Plane keepPlane)
        {
            if (data == null || !keepPlane.IsValid) return data;
            return ClipMeshDataToPlane(data, keepPlane.Origin, keepPlane.ZAxis);
        }

        public static PillOutlineMeshData ClipMeshDataToPlane(PillOutlineMeshData data, Point3d planeOrigin, Vector3d keepNormal)
        {
            if (data == null) return null;

            Point3d o = planeOrigin;
            Vector3d n = keepNormal;
            double nLen = Math.Sqrt(n.X * n.X + n.Y * n.Y + n.Z * n.Z);
            if (nLen <= 1e-12) return data;
            double nx = n.X / nLen, ny = n.Y / nLen, nz = n.Z / nLen;
            const double eps = 1e-4;

            double SignedDist(Point3d p) => (p.X - o.X) * nx + (p.Y - o.Y) * ny + (p.Z - o.Z) * nz;

            // 1) Recorta arestas
            var keptEdges = new List<PillOutlineEdge>(data.Edges.Length);
            for (int i = 0; i < data.Edges.Length; i++)
            {
                PillOutlineEdge e = data.Edges[i];
                double d0 = SignedDist(e.P0);
                double d1 = SignedDist(e.P1);
                bool k0 = d0 >= -eps;
                bool k1 = d1 >= -eps;
                if (!k0 && !k1) continue;
                if (k0 && k1)
                {
                    keptEdges.Add(e);
                }
                else
                {
                    double t = d0 / (d0 - d1);
                    t = Math.Max(0.0, Math.Min(1.0, t));
                    Point3d pCut = new Point3d(
                        e.P0.X + (e.P1.X - e.P0.X) * t,
                        e.P0.Y + (e.P1.Y - e.P0.Y) * t,
                        e.P0.Z + (e.P1.Z - e.P0.Z) * t);
                    Point3d a = k0 ? e.P0 : pCut;
                    Point3d b = k1 ? e.P1 : pCut;
                    if (a.DistanceToSquared(b) > 1e-12)
                        keptEdges.Add(new PillOutlineEdge(a, b, e.Normal0, e.Normal1, e.IsNaked, e.IsNonManifold));
                }
            }

            // 2) Recorta triângulos (Sutherland-Hodgman) para que a máscara 2D de silhueta reflita apenas o lado mantido
            var keptTris = new List<PillOutlineTriangle>(data.Triangles.Length);
            for (int i = 0; i < data.Triangles.Length; i++)
            {
                PillOutlineTriangle tr = data.Triangles[i];
                double da = SignedDist(tr.A);
                double db = SignedDist(tr.B);
                double dc = SignedDist(tr.C);
                bool ka = da >= -eps, kb = db >= -eps, kc = dc >= -eps;
                int count = (ka ? 1 : 0) + (kb ? 1 : 0) + (kc ? 1 : 0);
                if (count == 0) continue;
                if (count == 3) { keptTris.Add(tr); continue; }

                Point3d Lerp(Point3d p0, Point3d p1, double d0, double d1)
                {
                    double t = Math.Max(0.0, Math.Min(1.0, d0 / (d0 - d1)));
                    return new Point3d(p0.X + (p1.X - p0.X) * t, p0.Y + (p1.Y - p0.Y) * t, p0.Z + (p1.Z - p0.Z) * t);
                }

                if (count == 1)
                {
                    if (ka) keptTris.Add(new PillOutlineTriangle(tr.A, Lerp(tr.A, tr.B, da, db), Lerp(tr.A, tr.C, da, dc)));
                    else if (kb) keptTris.Add(new PillOutlineTriangle(tr.B, Lerp(tr.B, tr.C, db, dc), Lerp(tr.B, tr.A, db, da)));
                    else keptTris.Add(new PillOutlineTriangle(tr.C, Lerp(tr.C, tr.A, dc, da), Lerp(tr.C, tr.B, dc, db)));
                }
                else // count == 2 -> quad dividido em 2 triângulos
                {
                    if (!ka)
                    {
                        Point3d ab = Lerp(tr.B, tr.A, db, da);
                        Point3d ac = Lerp(tr.C, tr.A, dc, da);
                        keptTris.Add(new PillOutlineTriangle(tr.B, tr.C, ac));
                        keptTris.Add(new PillOutlineTriangle(tr.B, ac, ab));
                    }
                    else if (!kb)
                    {
                        Point3d ba = Lerp(tr.A, tr.B, da, db);
                        Point3d bc = Lerp(tr.C, tr.B, dc, db);
                        keptTris.Add(new PillOutlineTriangle(tr.C, tr.A, ba));
                        keptTris.Add(new PillOutlineTriangle(tr.C, ba, bc));
                    }
                    else
                    {
                        Point3d ca = Lerp(tr.A, tr.C, da, dc);
                        Point3d cb = Lerp(tr.B, tr.C, db, dc);
                        keptTris.Add(new PillOutlineTriangle(tr.A, tr.B, cb));
                        keptTris.Add(new PillOutlineTriangle(tr.A, cb, ca));
                    }
                }
            }

            return new PillOutlineMeshData(data.RenderMesh, keptEdges.ToArray(), data.IsClosedSolid, data.Bounds, keptTris.ToArray());
        }

        /// <summary>
        /// Calcula as tampas planares (pochê) e curvas de seção de todas as malhas cortadas por um plano 3D qualquer.
        /// Funciona em planta (horizontal), corte lateral/longitudinal (vertical) ou qualquer plano inclinado.
        /// Combina:
        /// 1) Etapa A: loops já fechados por malha (deduplicados para evitar cancelamento par-ímpar em faces duplas);
        /// 2) Etapa B: junção GLOBAL dos segmentos abertos restantes (deduplicados) para fechar paredes modeladas
        ///    como superfícies/faces separadas ou Breps explodidos, com fallback individual por loop.
        /// </summary>
        public static void ComputeSectionCaps(
            IList<PillOutlineMeshData> meshes,
            Plane cutPlane,
            out List<Mesh> capMeshes,
            out List<Curve> cutBoundaryCurves,
            double tolerance = 1e-3)
        {
            var capsOut = new List<Mesh>();
            capMeshes = capsOut;
            var boundsOut = new List<Curve>();
            cutBoundaryCurves = boundsOut;
            if (meshes == null || meshes.Count == 0 || !cutPlane.IsValid) return;

            double tol = Math.Max(1e-4, tolerance);
            double qScale = 1.0 / Math.Max(tol * 2.0, 1e-3);
            var mp = MeshingParameters.FastRenderMesh;
            mp.SimplePlanes = true;

            // Pequeno deslocamento (+ZAxis) para DENTRO do lado mantido pelo Clipping Plane,
            // garantindo que o próprio Clipping Plane do Rhino NUNCA recorte as tampas de pochê!
            Vector3d nudge = cutPlane.ZAxis;
            if (nudge.Unitize()) nudge *= 0.001;
            Vector3d faceTowardCam = -cutPlane.ZAxis;
            faceTowardCam.Unitize();

            string QuantizePt(Point3d p)
            {
                cutPlane.ClosestParameter(p, out double u, out double v);
                long qu = (long)Math.Round(u * qScale);
                long qv = (long)Math.Round(v * qScale);
                return $"{qu},{qv}";
            }

            string SegmentKey(Point3d a, Point3d b)
            {
                string ka = QuantizePt(a);
                string kb = QuantizePt(b);
                return string.CompareOrdinal(ka, kb) <= 0 ? $"{ka}|{kb}" : $"{kb}|{ka}";
            }

            string LoopSignature(Curve loop)
            {
                BoundingBox bb = loop.GetBoundingBox(cutPlane);
                long minU = (long)Math.Round(bb.Min.X * qScale);
                long minV = (long)Math.Round(bb.Min.Y * qScale);
                long maxU = (long)Math.Round(bb.Max.X * qScale);
                long maxV = (long)Math.Round(bb.Max.Y * qScale);
                long lenQ = (long)Math.Round(loop.GetLength() * qScale);
                return $"{minU},{minV}:{maxU},{maxV}:{lenQ}";
            }

            void AddCapMesh(Mesh pm)
            {
                if (pm == null || !pm.IsValid || pm.Faces.Count == 0) return;
                pm.Normals.ComputeNormals();
                if (pm.FaceNormals.Count > 0)
                {
                    Vector3d fn = pm.FaceNormals[0];
                    if (Vector3d.Multiply(fn, faceTowardCam) < 0.0)
                    {
                        pm.Flip(true, true, true);
                        pm.Normals.ComputeNormals();
                    }
                }
                if (nudge.Length > 0) pm.Translate(nudge);
                capsOut.Add(pm);
            }

            void AddBrepsAsCaps(Brep[] breps)
            {
                if (breps == null) return;
                for (int bi = 0; bi < breps.Length; bi++)
                {
                    Brep pb = breps[bi];
                    if (pb == null || !pb.IsValid) continue;
                    Mesh[] parts = Mesh.CreateFromBrep(pb, mp);
                    if (parts == null) continue;
                    for (int k = 0; k < parts.Length; k++)
                        AddCapMesh(parts[k]);
                }
            }

            void TriangulateSingleLoop(Curve loop)
            {
                if (loop == null || !loop.IsValid) return;
                Brep[] single = Brep.CreatePlanarBreps(loop, tol * 5.0);
                if (single != null && single.Length > 0)
                {
                    AddBrepsAsCaps(single);
                    return;
                }
                if (loop.TryGetPolyline(out Polyline pl) && pl != null && pl.Count >= 4)
                {
                    Mesh fallback = Mesh.CreateFromClosedPolyline(pl);
                    if (fallback != null && fallback.IsValid && fallback.Faces.Count > 0)
                        AddCapMesh(fallback);
                }
            }

            void FillLoopSet(List<Curve> loops)
            {
                if (loops == null || loops.Count == 0) return;
                Brep[] planarBreps = Brep.CreatePlanarBreps(loops, tol * 5.0);
                if (planarBreps == null || planarBreps.Length == 0)
                {
                    for (int li = 0; li < loops.Count; li++)
                        TriangulateSingleLoop(loops[li]);
                    return;
                }

                AddBrepsAsCaps(planarBreps);

                if (loops.Count > 1)
                {
                    double checkTol = tol * 25.0;
                    for (int li = 0; li < loops.Count; li++)
                    {
                        Curve loop = loops[li];
                        Point3d testPt = loop.PointAtNormalizedLength(0.5);
                        bool covered = false;
                        for (int bi = 0; bi < planarBreps.Length; bi++)
                        {
                            Brep pb = planarBreps[bi];
                            if (pb == null || !pb.IsValid) continue;
                            if (pb.ClosestPoint(testPt).DistanceTo(testPt) <= checkTol)
                            {
                                covered = true;
                                break;
                            }
                        }
                        if (!covered)
                            TriangulateSingleLoop(loop);
                    }
                }
            }

            var allSegments = new List<Curve>();
            var seenSegs = new HashSet<string>(StringComparer.Ordinal);
            var simpleClosedFallback = new List<Curve>();
            var seenLoops = new HashSet<string>(StringComparer.Ordinal);

            // 1) Coleta todos os segmentos planares de corte de todas as malhas (deduplicados em 2D no plano de corte)
            for (int i = 0; i < meshes.Count; i++)
            {
                Mesh m = meshes[i]?.RenderMesh;
                if (m == null || !m.IsValid) continue;

                Polyline[] polys = Rhino.Geometry.Intersect.Intersection.MeshPlane(m, cutPlane);
                if (polys == null || polys.Length == 0) continue;

                for (int pi = 0; pi < polys.Length; pi++)
                {
                    Polyline pl = polys[pi];
                    if (pl == null || pl.Count < 2) continue;

                    var planarPl = new Polyline(pl.Count);
                    for (int vi = 0; vi < pl.Count; vi++)
                        planarPl.Add(cutPlane.ClosestPoint(pl[vi]));
                    planarPl.DeleteShortSegments(tol * 0.25);
                    if (planarPl.Count < 2) continue;

                    for (int si = 0; si < planarPl.Count - 1; si++)
                    {
                        Point3d a = planarPl[si];
                        Point3d b = planarPl[si + 1];
                        if (a.DistanceTo(b) <= tol * 0.25) continue;
                        if (seenSegs.Add(SegmentKey(a, b)))
                            allSegments.Add(new LineCurve(a, b));
                    }

                    // Guarda loops simples já fechados como fallback caso CreateBooleanRegions não esteja disponível
                    var plc = new PolylineCurve(planarPl);
                    if (plc.IsValid && plc.IsClosed && plc.GetLength() > tol && seenLoops.Add(LoopSignature(plc)))
                        simpleClosedFallback.Add(plc);
                }
            }

            if (allSegments.Count == 0) return;

            // 2) Resolve TODAS as regiões fechadas em geometria vetorial exata via Curve.CreateBooleanRegions:
            //    trata automaticamente blocos isolados, paredes em cruz (+), junções em T/L e micro-frestas (até 15 mm),
            //    filtrando salas/pátios fechados pela espessura efetiva t_eff = 2 * Área / Perímetro <= 0.75 m.
            bool filledByRegions = false;
            try
            {
                double regionTol = Math.Max(tol * 15.0, 0.015);
                using (CurveBooleanRegions regions = Curve.CreateBooleanRegions(allSegments, cutPlane, false, regionTol))
                {
                    if (regions != null && regions.RegionCount > 0)
                    {
                        for (int ri = 0; ri < regions.RegionCount; ri++)
                        {
                            Curve[] rCurves = regions.RegionCurves(ri);
                            if (rCurves == null || rCurves.Length == 0) continue;

                            double perim = 0.0;
                            for (int ci = 0; ci < rCurves.Length; ci++)
                                if (rCurves[ci] != null && rCurves[ci].IsValid)
                                    perim += rCurves[ci].GetLength();
                            if (perim <= tol) continue;

                            Brep[] rBreps = Brep.CreatePlanarBreps(rCurves, tol * 5.0);
                            if (rBreps == null || rBreps.Length == 0) continue;

                            double area = 0.0;
                            for (int bi = 0; bi < rBreps.Length; bi++)
                                if (rBreps[bi] != null && rBreps[bi].IsValid)
                                    area += rBreps[bi].GetArea();

                            double tEff = (2.0 * area) / perim;
                            if (area > 1e-5 && tEff <= 0.75)
                            {
                                AddBrepsAsCaps(rBreps);
                                for (int ci = 0; ci < rCurves.Length; ci++)
                                    if (rCurves[ci] != null && rCurves[ci].IsValid)
                                        boundsOut.Add(rCurves[ci]);
                                filledByRegions = true;
                            }
                        }
                    }
                }
            }
            catch
            {
                filledByRegions = false;
            }

            // 3) Fallback caso CreateBooleanRegions não retorne regiões
            if (!filledByRegions)
            {
                if (simpleClosedFallback.Count > 0)
                {
                    boundsOut.AddRange(simpleClosedFallback);
                    FillLoopSet(simpleClosedFallback);
                }
                else
                {
                    Curve[] globalJoined = Curve.JoinCurves(allSegments, tol * 15.0);
                    if (globalJoined != null)
                    {
                        var globalClosedLoops = new List<Curve>();
                        for (int ji = 0; ji < globalJoined.Length; ji++)
                        {
                            Curve c = globalJoined[ji];
                            if (c == null || !c.IsValid) continue;
                            if (!c.IsClosed && c.PointAtStart.DistanceTo(c.PointAtEnd) <= tol * 60.0)
                                c.MakeClosed(tol * 75.0);

                            boundsOut.Add(c);
                            if (c.IsClosed && seenLoops.Add(LoopSignature(c)))
                                globalClosedLoops.Add(c);
                        }

                        if (globalClosedLoops.Count > 0)
                            FillLoopSet(globalClosedLoops);
                    }
                }
            }
        }
    }
}
