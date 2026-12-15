using System;
using System.Collections.Generic;

namespace Buraqueira_Tools
{
    /// <summary>
    /// Modo de recorte da grade espacial do Spatial Grid &amp; Viewport Heatmap.
    /// </summary>
    public enum HeatmapShapeMode
    {
        /// <summary>
        /// Usa o contorno explícito (entrada Boundary) quando conectado; caso contrário recorta
        /// automaticamente pela geometria da nuvem de pontos (envoltória convexa + recorte côncavo).
        /// </summary>
        Auto = 0,

        /// <summary>
        /// Grade retangular completa sobre a Bounding Box dos pontos (comportamento clássico).
        /// </summary>
        Rectangular = 1,

        /// <summary>
        /// Envoltória convexa 2D (Convex Hull) dos pontos — ideal para nuvens muito esparsas.
        /// </summary>
        ConvexHull = 2
    }

    /// <summary>
    /// Modo de alinhamento dos eixos (U, V) da grade do heatmap.
    /// </summary>
    public enum HeatmapAlignMode
    {
        /// <summary>
        /// Detecta automaticamente o ângulo dominante da grade de pontos ou do contorno Boundary
        /// (ideal para plantas/salas rotacionadas em relação ao World XY).
        /// </summary>
        Auto = 0,

        /// <summary>
        /// Mantém a grade alinhada aos eixos globais World XY (0°).
        /// </summary>
        WorldXY = 1
    }

    /// <summary>
    /// Sistema de coordenadas 2D (origem + rotação) que alinha a grade (U, V) do heatmap ao eixo dominante da sala/nuvem.
    /// </summary>
    public readonly struct HeatmapGridFrame2D
    {
        public readonly double OriginX;
        public readonly double OriginY;
        public readonly double AngleRad;
        public readonly double Cos;
        public readonly double Sin;

        public HeatmapGridFrame2D(double originX, double originY, double angleRad)
        {
            OriginX = originX;
            OriginY = originY;
            AngleRad = angleRad;
            Cos = Math.Cos(angleRad);
            Sin = Math.Sin(angleRad);
        }

        public double AngleDeg => AngleRad * (180.0 / Math.PI);

        public static HeatmapGridFrame2D Identity => new HeatmapGridFrame2D(0.0, 0.0, 0.0);

        public static HeatmapGridFrame2D FromAngle(double originX, double originY, double angleRad) =>
            new HeatmapGridFrame2D(originX, originY, angleRad);

        public HeatmapPt2 ToLocal(double x, double y)
        {
            double dx = x - OriginX;
            double dy = y - OriginY;
            return new HeatmapPt2(dx * Cos + dy * Sin, -dx * Sin + dy * Cos);
        }

        public HeatmapPt2 ToWorld(double u, double v)
        {
            return new HeatmapPt2(OriginX + u * Cos - v * Sin, OriginY + u * Sin + v * Cos);
        }
    }

    public readonly struct HeatmapPt2
    {
        public readonly double X;
        public readonly double Y;

        public HeatmapPt2(double x, double y)
        {
            X = x;
            Y = y;
        }
    }

    /// <summary>
    /// Região 2D (polígono externo + furos opcionais) usada para recorte exato de heatmaps irregulares.
    /// </summary>
    public sealed class HeatmapBoundaryRegion2D
    {
        public HeatmapPt2[] Outer { get; }
        public List<HeatmapPt2[]> Holes { get; }
        public double MinX { get; }
        public double MaxX { get; }
        public double MinY { get; }
        public double MaxY { get; }

        public HeatmapBoundaryRegion2D(HeatmapPt2[] outer, List<HeatmapPt2[]> holes = null)
        {
            Outer = outer ?? Array.Empty<HeatmapPt2>();
            Holes = holes ?? new List<HeatmapPt2[]>();

            double minX = double.PositiveInfinity, maxX = double.NegativeInfinity;
            double minY = double.PositiveInfinity, maxY = double.NegativeInfinity;
            for (int i = 0; i < Outer.Length; i++)
            {
                double x = Outer[i].X, y = Outer[i].Y;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
            MinX = minX;
            MaxX = maxX;
            MinY = minY;
            MaxY = maxY;
        }

        public bool IsValid => Outer.Length >= 3 && MinX <= MaxX && MinY <= MaxY;

        public bool Contains(double x, double y, double edgeTolerance = 0.0)
        {
            if (!IsValid) return false;
            if (x < MinX - edgeTolerance || x > MaxX + edgeTolerance ||
                y < MinY - edgeTolerance || y > MaxY + edgeTolerance)
                return false;

            bool insideOuter = SpatialHeatmapMask.PointInPolygon(x, y, Outer);
            if (!insideOuter)
            {
                if (edgeTolerance <= 0.0) return false;
                if (SpatialHeatmapMask.DistanceToPolygonBoundary(x, y, Outer) > edgeTolerance)
                    return false;
            }

            for (int h = 0; h < Holes.Count; h++)
            {
                var hole = Holes[h];
                if (hole != null && hole.Length >= 3 && SpatialHeatmapMask.PointInPolygon(x, y, hole))
                {
                    if (edgeTolerance <= 0.0 || SpatialHeatmapMask.DistanceToPolygonBoundary(x, y, hole) > edgeTolerance)
                        return false;
                }
            }
            return true;
        }
    }

    /// <summary>
    /// Motor puro (sem dependências nativas do Rhino ou WinForms) de máscara espacial para grids irregulares:
    /// suporta polígonos explícitos (com furos e múltiplas ilhas), envoltória convexa (Andrew's Monotone Chain)
    /// e detecção automática de formas côncavas (em L, U, leque, ferradura, trapézio, etc.).
    /// </summary>
    public static class SpatialHeatmapMask
    {
        /// <summary>
        /// Detecta o ângulo dominante (em radianos, no intervalo (-45°, +45°]) de uma grade de pontos
        /// ou de contornos explícitos usando média circular de simetria quádrupla (4θ).
        /// Retorna 0.0 (World XY) se não houver direção dominante coerente ou se já estiver alinhado.
        /// </summary>
        public static double DetectDominantAxisAngle(
            IReadOnlyList<HeatmapPt2> samplePts,
            IReadOnlyList<HeatmapBoundaryRegion2D> explicitBoundaries = null)
        {
            const double minCoherence = 0.25;
            const double snapZeroRad = 0.25 * Math.PI / 180.0; // < 0.25° -> World XY exato

            // 1. Prioridade: arestas dos contornos explícitos (ponderadas pelo comprimento)
            if (explicitBoundaries != null && explicitBoundaries.Count > 0)
            {
                double sumCos = 0.0, sumSin = 0.0, weightSum = 0.0;
                for (int r = 0; r < explicitBoundaries.Count; r++)
                {
                    var reg = explicitBoundaries[r];
                    if (reg == null || !reg.IsValid) continue;
                    var poly = reg.Outer;
                    int n = poly.Length;
                    for (int i = 0, j = n - 1; i < n; j = i++)
                    {
                        double dx = poly[i].X - poly[j].X;
                        double dy = poly[i].Y - poly[j].Y;
                        double len = Math.Sqrt(dx * dx + dy * dy);
                        if (len < 1e-6) continue;
                        double ang = Math.Atan2(dy, dx);
                        sumCos += len * Math.Cos(4.0 * ang);
                        sumSin += len * Math.Sin(4.0 * ang);
                        weightSum += len;
                    }
                }

                if (weightSum > 1e-6)
                {
                    double coherence = Math.Sqrt(sumCos * sumCos + sumSin * sumSin) / weightSum;
                    if (coherence >= minCoherence)
                    {
                        double theta = 0.25 * Math.Atan2(sumSin, sumCos);
                        return Math.Abs(theta) < snapZeroRad ? 0.0 : theta;
                    }
                }
            }

            // 2. Nuvem de pontos: direção ao vizinho mais próximo (simetria 90° -> 4θ)
            if (samplePts == null || samplePts.Count < 4) return 0.0;

            int nPts = samplePts.Count;
            int stride = nPts > 1200 ? Math.Max(1, nPts / 600) : 1;
            double pSumCos = 0.0, pSumSin = 0.0;
            int pCount = 0;

            for (int i = 0; i < nPts; i += stride)
            {
                double px = samplePts[i].X, py = samplePts[i].Y;
                if (double.IsNaN(px) || double.IsNaN(py) || double.IsInfinity(px) || double.IsInfinity(py))
                    continue;

                double bestDistSq = double.PositiveInfinity;
                double bestDx = 0.0, bestDy = 0.0;

                for (int j = 0; j < nPts; j++)
                {
                    if (i == j) continue;
                    double dx = samplePts[j].X - px;
                    double dy = samplePts[j].Y - py;
                    double dSq = dx * dx + dy * dy;
                    if (dSq > 1e-12 && dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestDx = dx;
                        bestDy = dy;
                    }
                }

                if (!double.IsInfinity(bestDistSq))
                {
                    double ang = Math.Atan2(bestDy, bestDx);
                    pSumCos += Math.Cos(4.0 * ang);
                    pSumSin += Math.Sin(4.0 * ang);
                    pCount++;
                }
            }

            if (pCount >= 3)
            {
                double coherence = Math.Sqrt(pSumCos * pSumCos + pSumSin * pSumSin) / pCount;
                if (coherence >= minCoherence)
                {
                    double theta = 0.25 * Math.Atan2(pSumSin, pSumCos);
                    return Math.Abs(theta) < snapZeroRad ? 0.0 : theta;
                }
            }

            return 0.0;
        }

        /// <summary>
        /// Projeta uma região de contorno 2D (polígono externo + furos) para o sistema local (U, V) do frame.
        /// </summary>
        public static HeatmapBoundaryRegion2D TransformRegionToLocal(HeatmapBoundaryRegion2D reg, HeatmapGridFrame2D frame)
        {
            if (reg == null || !reg.IsValid) return reg;

            var localOuter = new HeatmapPt2[reg.Outer.Length];
            for (int i = 0; i < reg.Outer.Length; i++)
                localOuter[i] = frame.ToLocal(reg.Outer[i].X, reg.Outer[i].Y);

            List<HeatmapPt2[]> localHoles = null;
            if (reg.Holes != null && reg.Holes.Count > 0)
            {
                localHoles = new List<HeatmapPt2[]>(reg.Holes.Count);
                for (int h = 0; h < reg.Holes.Count; h++)
                {
                    var hole = reg.Holes[h];
                    if (hole == null || hole.Length < 3) continue;
                    var lh = new HeatmapPt2[hole.Length];
                    for (int i = 0; i < hole.Length; i++)
                        lh[i] = frame.ToLocal(hole[i].X, hole[i].Y);
                    localHoles.Add(lh);
                }
            }

            return new HeatmapBoundaryRegion2D(localOuter, localHoles);
        }

        public static List<HeatmapPt2> ComputeConvexHull(IReadOnlyList<HeatmapPt2> points)
        {
            var hull = new List<HeatmapPt2>();
            if (points == null || points.Count == 0) return hull;

            var sorted = new List<HeatmapPt2>(points.Count);
            for (int i = 0; i < points.Count; i++)
            {
                var p = points[i];
                if (!double.IsNaN(p.X) && !double.IsNaN(p.Y) && !double.IsInfinity(p.X) && !double.IsInfinity(p.Y))
                    sorted.Add(p);
            }
            if (sorted.Count == 0) return hull;

            sorted.Sort((a, b) =>
            {
                int cmp = a.X.CompareTo(b.X);
                return cmp != 0 ? cmp : a.Y.CompareTo(b.Y);
            });

            // Remove duplicatas quase idênticas
            var uniq = new List<HeatmapPt2>(sorted.Count) { sorted[0] };
            for (int i = 1; i < sorted.Count; i++)
            {
                var prev = uniq[uniq.Count - 1];
                if (Math.Abs(sorted[i].X - prev.X) > 1e-9 || Math.Abs(sorted[i].Y - prev.Y) > 1e-9)
                    uniq.Add(sorted[i]);
            }

            if (uniq.Count <= 2) return uniq;

            var lower = new List<HeatmapPt2>();
            for (int i = 0; i < uniq.Count; i++)
            {
                while (lower.Count >= 2 && Cross(lower[lower.Count - 2], lower[lower.Count - 1], uniq[i]) <= 0.0)
                    lower.RemoveAt(lower.Count - 1);
                lower.Add(uniq[i]);
            }

            var upper = new List<HeatmapPt2>();
            for (int i = uniq.Count - 1; i >= 0; i--)
            {
                while (upper.Count >= 2 && Cross(upper[upper.Count - 2], upper[upper.Count - 1], uniq[i]) <= 0.0)
                    upper.RemoveAt(upper.Count - 1);
                upper.Add(uniq[i]);
            }

            lower.RemoveAt(lower.Count - 1);
            upper.RemoveAt(upper.Count - 1);
            lower.AddRange(upper);
            return lower;
        }

        private static double Cross(HeatmapPt2 o, HeatmapPt2 a, HeatmapPt2 b) =>
            (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);

        public static bool PointInPolygon(double x, double y, IReadOnlyList<HeatmapPt2> poly)
        {
            if (poly == null || poly.Count < 3) return false;
            bool inside = false;
            int n = poly.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                double xi = poly[i].X, yi = poly[i].Y;
                double xj = poly[j].X, yj = poly[j].Y;
                bool intersect = ((yi > y) != (yj > y)) &&
                                 (x < (xj - xi) * (y - yi) / ((yj - yi) == 0.0 ? 1e-18 : (yj - yi)) + xi);
                if (intersect) inside = !inside;
            }
            return inside;
        }

        public static double DistanceToPolygonBoundary(double x, double y, IReadOnlyList<HeatmapPt2> poly)
        {
            if (poly == null || poly.Count == 0) return double.PositiveInfinity;
            if (poly.Count == 1)
            {
                double dx = x - poly[0].X, dy = y - poly[0].Y;
                return Math.Sqrt(dx * dx + dy * dy);
            }
            double minSq = double.PositiveInfinity;
            int n = poly.Count;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                double dSq = PointToSegmentDistSq(x, y, poly[j].X, poly[j].Y, poly[i].X, poly[i].Y);
                if (dSq < minSq) minSq = dSq;
            }
            return Math.Sqrt(minSq);
        }

        private static double PointToSegmentDistSq(double px, double py, double ax, double ay, double bx, double by)
        {
            double dx = bx - ax, dy = by - ay;
            double lenSq = dx * dx + dy * dy;
            if (lenSq <= 1e-18)
            {
                double ex = px - ax, ey = py - ay;
                return ex * ex + ey * ey;
            }
            double t = ((px - ax) * dx + (py - ay) * dy) / lenSq;
            if (t < 0.0) t = 0.0;
            else if (t > 1.0) t = 1.0;
            double projX = ax + t * dx;
            double projY = ay + t * dy;
            double rx = px - projX, ry = py - projY;
            return rx * rx + ry * ry;
        }

        /// <summary>
        /// Calcula a máscara booleana [nx, ny] indicando quais nós da grade pertencem à forma real.
        /// </summary>
        public static bool[,] BuildMask(
            IReadOnlyList<HeatmapPt2> samplePts,
            double minX, double maxX, double minY, double maxY,
            int nx, int ny,
            HeatmapShapeMode mode,
            IReadOnlyList<HeatmapBoundaryRegion2D> explicitBoundaries,
            out string maskDescription)
        {
            var mask = new bool[nx, ny];
            double stepX = nx > 1 ? (maxX - minX) / (nx - 1) : 1.0;
            double stepY = ny > 1 ? (maxY - minY) / (ny - 1) : 1.0;
            double cellDiag = Math.Sqrt(stepX * stepX + stepY * stepY);

            // 1. Modo Retangular explícito -> preenche tudo
            if (mode == HeatmapShapeMode.Rectangular)
            {
                FillAll(mask, nx, ny);
                maskDescription = "Retangular (Bounding Box)";
                return mask;
            }

            // 2. Contorno explícito conectado (Boundary) -> recorte exato por polígono(s) / furos
            if (explicitBoundaries != null && explicitBoundaries.Count > 0)
            {
                var validRegions = new List<HeatmapBoundaryRegion2D>();
                for (int i = 0; i < explicitBoundaries.Count; i++)
                    if (explicitBoundaries[i] != null && explicitBoundaries[i].IsValid)
                        validRegions.Add(explicitBoundaries[i]);

                if (validRegions.Count > 0)
                {
                    double edgeTol = cellDiag * 0.25;
                    int insideCount = 0;
                    for (int ix = 0; ix < nx; ix++)
                    {
                        double gx = minX + ix * stepX;
                        for (int iy = 0; iy < ny; iy++)
                        {
                            double gy = minY + iy * stepY;
                            bool inside = false;
                            for (int r = 0; r < validRegions.Count; r++)
                            {
                                if (validRegions[r].Contains(gx, gy, edgeTol))
                                {
                                    inside = true;
                                    break;
                                }
                            }
                            mask[ix, iy] = inside;
                            if (inside) insideCount++;
                        }
                    }

                    if (insideCount >= 3)
                    {
                        maskDescription = validRegions.Count == 1
                            ? "Contorno Explícito (Boundary)"
                            : $"Contorno Explícito ({validRegions.Count} regiões)";
                        return mask;
                    }
                }
            }

            // 3. Recorte automático pela nuvem de pontos (Convex Hull + recorte côncavo adaptativo)
            if (samplePts == null || samplePts.Count < 3)
            {
                FillAll(mask, nx, ny);
                maskDescription = "Retangular (< 3 pontos)";
                return mask;
            }

            var hull = ComputeConvexHull(samplePts);
            if (hull.Count < 3)
            {
                FillAll(mask, nx, ny);
                maskDescription = "Retangular (pontos colineares)";
                return mask;
            }

            // Calcula espaçamento característico: d1 (vizinho mais próximo) e d4 (4º vizinho mais próximo = max(dx, dy) em grades 2D)
            int nPts = samplePts.Count;
            bool useConcaveCut = (mode == HeatmapShapeMode.Auto && nPts >= 12);
            double edgePad = cellDiag * 0.35;
            double maxNearestSq = double.PositiveInfinity;

            if (nPts >= 2)
            {
                // Subamostra se nuvem for muito densa (> 1200 pts) para manter O(1) ms no Grasshopper
                int stride = nPts > 1200 ? Math.Max(1, nPts / 600) : 1;
                var d1List = new List<double>();
                var d4List = new List<double>();
                int kTarget = Math.Min(4, nPts - 1);

                for (int i = 0; i < nPts; i += stride)
                {
                    double px = samplePts[i].X, py = samplePts[i].Y;
                    double k0 = double.PositiveInfinity, k1 = double.PositiveInfinity, k2 = double.PositiveInfinity, k3 = double.PositiveInfinity;
                    for (int j = 0; j < nPts; j++)
                    {
                        if (i == j) continue;
                        double dx = samplePts[j].X - px;
                        double dy = samplePts[j].Y - py;
                        double dSq = dx * dx + dy * dy;
                        if (dSq < 1e-12) continue;
                        if (dSq < k0) { k3 = k2; k2 = k1; k1 = k0; k0 = dSq; }
                        else if (dSq < k1) { k3 = k2; k2 = k1; k1 = dSq; }
                        else if (dSq < k2) { k3 = k2; k2 = dSq; }
                        else if (dSq < k3) { k3 = dSq; }
                    }
                    if (!double.IsInfinity(k0)) d1List.Add(Math.Sqrt(k0));
                    double kth = kTarget == 1 ? k0 : (kTarget == 2 ? k1 : (kTarget == 3 ? k2 : k3));
                    if (!double.IsInfinity(kth)) d4List.Add(Math.Sqrt(kth));
                }

                if (d1List.Count > 0)
                {
                    d1List.Sort();
                    double medD1 = d1List[d1List.Count / 2];
                    double bboxDiag = Math.Sqrt((maxX - minX) * (maxX - minX) + (maxY - minY) * (maxY - minY));
                    edgePad = Math.Max(cellDiag * 0.35, Math.Min(medD1 * 0.35, bboxDiag * 0.03));
                }

                if (useConcaveCut && d4List.Count > 0)
                {
                    d4List.Sort();
                    int idx90 = Math.Min(d4List.Count - 1, (int)Math.Floor(d4List.Count * 0.90));
                    double p90D4 = d4List[idx90];
                    // 1.15 × p90(d4) cobre com folga o centro de qualquer célula (mesmo retangulares/trapezoidais)
                    // enquanto recorta reentrâncias reais (L, U, ferradura, recortes de palco/balcão).
                    double rCut = Math.Max(p90D4 * 1.15, cellDiag * 1.10);
                    maxNearestSq = rCut * rCut;
                }
            }

            // Aplica máscara (Convex Hull + proximidade côncava opcional)
            int validCount = 0;
            for (int ix = 0; ix < nx; ix++)
            {
                double gx = minX + ix * stepX;
                for (int iy = 0; iy < ny; iy++)
                {
                    double gy = minY + iy * stepY;
                    bool inHull = PointInPolygon(gx, gy, hull) || DistanceToPolygonBoundary(gx, gy, hull) <= edgePad;
                    if (!inHull) continue;

                    if (useConcaveCut && !double.IsInfinity(maxNearestSq))
                    {
                        double minDistSq = double.PositiveInfinity;
                        for (int p = 0; p < nPts; p++)
                        {
                            double dx = samplePts[p].X - gx;
                            double dy = samplePts[p].Y - gy;
                            double dSq = dx * dx + dy * dy;
                            if (dSq < minDistSq)
                            {
                                minDistSq = dSq;
                                if (minDistSq <= maxNearestSq) break;
                            }
                        }
                        if (minDistSq > maxNearestSq) continue;
                    }

                    mask[ix, iy] = true;
                    validCount++;
                }
            }

            if (validCount < 3)
            {
                FillAll(mask, nx, ny);
                maskDescription = "Retangular (fallback)";
                return mask;
            }

            double pctActive = (validCount * 100.0) / (nx * ny);
            maskDescription = pctActive >= 98.5
                ? "Retangular (automático)"
                : (useConcaveCut
                    ? $"Irregular Automático ({pctActive:F0}% da área)"
                    : $"Envoltória Convexa ({pctActive:F0}% da área)");
            return mask;
        }

        private static void FillAll(bool[,] mask, int nx, int ny)
        {
            for (int ix = 0; ix < nx; ix++)
                for (int iy = 0; iy < ny; iy++)
                    mask[ix, iy] = true;
        }
    }
}
