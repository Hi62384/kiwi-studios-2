using Godot;
using System;
using System.Collections.Generic;
using System.Threading;

internal static class FootageObjectAppearance
{
    private const int SamplesPerSide = 12;

    private struct Correlation
    {
        private double _sumA, _sumB, _squareA, _squareB, _sumProduct;
        internal int Count { get; private set; }

        internal void Add(float a, float b)
        {
            Count++;
            _sumA += a;
            _sumB += b;
            _squareA += a * a;
            _squareB += b * b;
            _sumProduct += a * b;
        }

        internal bool Textured => Count >= 12 && _squareA - _sumA * _sumA / Count >= Count * 9;

        internal double Score()
        {
            if (!Textured) return -1;
            double varianceB = _squareB - _sumB * _sumB / Count;
            if (varianceB < Count * 9) return -1;
            return (_sumProduct - _sumA * _sumB / Count) / Math.Sqrt((_squareA - _sumA * _sumA / Count) * varianceB);
        }
    }

    internal static bool Matches(FootageLumaFrame reference, FootageLumaFrame current, Rect2 bounds,
        double[] warped, double minimum) => Score(reference, current, bounds, warped, minimum) >= minimum;

    internal static bool CanCompare(FootageLumaFrame reference, Rect2 bounds) =>
        Score(reference, reference, bounds, new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1 }, .5) >= .5;

    internal static (double[] Matrix, double Score)? Recover(FootageLumaFrame reference,
        FootageLumaFrame current, Rect2 bounds, Vector2 prediction, int reach, double minimum,
        CancellationToken token, out bool ambiguous, double[]? prior = null,
        bool allowScale = false, bool allowRotation = false)
    {
        ambiguous = false;
        float step = Math.Max(2f, reach / 10f);
        int extent = Mathf.CeilToInt(reach / step);
        float distinctDistance = Math.Max(6f, Math.Min(bounds.Size.X, bounds.Size.Y) * .6f);
        var candidates = new List<(Vector2 Offset, double Score)>();
        var original = prior is { Length: 9 } ? (double[])prior.Clone() : new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1 };
        var matrix = (double[])original.Clone();
        var previousCenter = FootagePlanarSolver.Map(original, bounds.GetCenter());
        if (!previousCenter.IsFinite()) return null;
        var baseOffset = prediction - previousCenter;
        var bestOffset = Vector2.Zero;
        double bestScore = -1;
        var adjustedCandidates = new List<(Vector2 Offset, double Score)>();

        void Evaluate(Vector2 offset)
        {
            if (offset.LengthSquared() > reach * reach) return;
            var translation = baseOffset + offset;
            for (int column = 0; column < 3; column++)
            {
                matrix[column] = original[column] + translation.X * original[column + 6];
                matrix[column + 3] = original[column + 3] + translation.Y * original[column + 6];
            }
            double score = Score(reference, current, bounds, matrix,
                minimum - (prior != null && (allowScale || allowRotation) ? .24 : .10));
            if (score < 0) return;
            candidates.Add((offset, score));
            if (score <= bestScore) return;
            bestScore = score;
            bestOffset = offset;
        }

        for (int y = -extent; y <= extent; y++)
        {
            token.ThrowIfCancellationRequested();
            for (int x = -extent; x <= extent; x++) Evaluate(new Vector2(x, y) * step);
        }
        if (bestScore < 0) return null;

        // Refine the strongest distinct matches so coarse sampling doesn't hide a competing object.
        candidates.Sort((a, b) => b.Score.CompareTo(a.Score));
        var coarse = candidates.ToArray();
        var refined = new List<Vector2>(4);
        foreach (var candidate in coarse)
        {
            if (candidate.Score < minimum - (prior != null && (allowScale || allowRotation) ? .22 : .08)) break;
            if (refined.Exists(point => point.DistanceTo(candidate.Offset) < distinctDistance)) continue;
            refined.Add(candidate.Offset);
            for (int y = -2; y <= 2; y++)
            for (int x = -2; x <= 2; x++)
                Evaluate(candidate.Offset + new Vector2(x, y) * (step * .4f));
            if (refined.Count == 4) break;
        }
        var best = baseOffset + bestOffset;
        for (int column = 0; column < 3; column++)
        {
            matrix[column] = original[column] + best.X * original[column + 6];
            matrix[column + 3] = original[column + 3] + best.Y * original[column + 6];
        }
        if (prior != null && (allowScale || allowRotation))
        {
            // Search a small set of shape changes around the recovered center.
            // Keep the projective component and only compose an image-space
            // similarity transform, so a perspective track retains its shape.
            double[] scales = allowScale ? new[] { .85, .92, 1.0, 1.08, 1.18 } : new[] { 1.0 };
            double[] angles = allowRotation ? new[] { -16.0, -8.0, 0.0, 8.0, 16.0 } : new[] { 0.0 };
            candidates.Sort((a, b) => b.Score.CompareTo(a.Score));
            var locations = new List<Vector2> { bestOffset };
            foreach (var candidate in candidates)
            {
                if (locations.Count >= 4) break;
                if (!locations.Exists(point => point.DistanceTo(candidate.Offset) < distinctDistance))
                    locations.Add(candidate.Offset);
            }
            var winning = (double[])matrix.Clone();
            foreach (var location in locations)
            {
            double locationScore = -1;
            double locationScale = 1, locationAngle = 0;
            var translation = baseOffset + location;
            var positioned = (double[])original.Clone();
            for (int column = 0; column < 3; column++)
            {
                positioned[column] = original[column] + translation.X * original[column + 6];
                positioned[column + 3] = original[column + 3] + translation.Y * original[column + 6];
            }
            var center = FootagePlanarSolver.Map(positioned, bounds.GetCenter());
            void EvaluateShape(double scale, double degrees)
            {
                token.ThrowIfCancellationRequested();
                double radians = degrees * Math.PI / 180;
                double cosine = scale * Math.Cos(radians), sine = scale * Math.Sin(radians);
                var trial = (double[])positioned.Clone();
                for (int column = 0; column < 3; column++)
                {
                    double x = positioned[column] - center.X * positioned[column + 6];
                    double y = positioned[column + 3] - center.Y * positioned[column + 6];
                    trial[column] = cosine * x - sine * y + center.X * positioned[column + 6];
                    trial[column + 3] = sine * x + cosine * y + center.Y * positioned[column + 6];
                }
                double score = Score(reference, current, bounds, trial, minimum - .055);
                if (score > locationScore)
                {
                    locationScore = score;
                    locationScale = scale;
                    locationAngle = degrees;
                }
                if (score <= bestScore) return;
                bestScore = score;
                winning = trial;
                bestOffset = location;
            }
            foreach (double scale in scales)
            foreach (double degrees in angles)
                EvaluateShape(scale, degrees);
            // Refine around the best coarse shape instead of snapping every
            // recovery to the relatively widely spaced scale and angle bins.
            if (locationScore >= minimum - .055)
            {
                double coarseScale = locationScale, coarseAngle = locationAngle;
                foreach (double scaleOffset in allowScale ? new[] { -.035, 0.0, .035 } : new[] { 0.0 })
                foreach (double angleOffset in allowRotation ? new[] { -4.0, 0.0, 4.0 } : new[] { 0.0 })
                    if (scaleOffset != 0 || angleOffset != 0)
                        EvaluateShape(coarseScale + scaleOffset, coarseAngle + angleOffset);
            }
            adjustedCandidates.Add((location, locationScore));
            }
            matrix = winning;
        }
        // Refine the final transformed shape in pixel space while keeping it
        // inside the requested search radius, including translation-only tracks.
        var anchorMatrix = (double[])matrix.Clone();
        var anchorOffset = bestOffset;
        for (int y = -2; y <= 2; y++)
        for (int x = -2; x <= 2; x++)
        {
            if (x == 0 && y == 0) continue;
            token.ThrowIfCancellationRequested();
            var delta = new Vector2(x, y);
            if ((anchorOffset + delta).LengthSquared() > (double)reach * reach) continue;
            var trial = (double[])anchorMatrix.Clone();
            for (int column = 0; column < 3; column++)
            {
                trial[column] += delta.X * anchorMatrix[column + 6];
                trial[column + 3] += delta.Y * anchorMatrix[column + 6];
            }
            double score = Score(reference, current, bounds, trial, Math.Max(minimum - .055, bestScore));
            if (score <= bestScore) continue;
            bestScore = score;
            bestOffset = anchorOffset + delta;
            matrix = trial;
        }
        if (bestScore < minimum) return null;
        ambiguous = candidates.Exists(candidate => candidate.Offset.DistanceTo(bestOffset) >= distinctDistance &&
            candidate.Score >= bestScore - .055);
        ambiguous |= adjustedCandidates.Exists(candidate => candidate.Offset.DistanceTo(bestOffset) >= distinctDistance &&
            candidate.Score >= bestScore - .055);
        if (!ambiguous && prior != null && (allowScale || allowRotation))
        {
            // The winning shape may score much better than the unadjusted
            // coarse search. Recheck several distinct competing positions with
            // that same shape before accepting the object's identity.
            candidates.Sort((a, b) => b.Score.CompareTo(a.Score));
            var checkedPositions = new List<Vector2>(4);
            foreach (var candidate in candidates)
            {
                token.ThrowIfCancellationRequested();
                if (candidate.Score < minimum - .10 || checkedPositions.Count >= 4) break;
                if (candidate.Offset.DistanceTo(bestOffset) < distinctDistance ||
                    checkedPositions.Exists(point => point.DistanceTo(candidate.Offset) < distinctDistance)) continue;
                checkedPositions.Add(candidate.Offset);
                Vector2 delta = candidate.Offset - bestOffset;
                var alternate = (double[])matrix.Clone();
                for (int column = 0; column < 3; column++)
                {
                    alternate[column] = matrix[column] + delta.X * matrix[column + 6];
                    alternate[column + 3] = matrix[column + 3] + delta.Y * matrix[column + 6];
                }
                if (Score(reference, current, bounds, alternate, bestScore - .055) < bestScore - .055) continue;
                ambiguous = true;
                break;
            }
        }
        return ambiguous ? null : (matrix, bestScore);
    }

    // A sparse full-frame reacquisition pass is only used after a long
    // loss. It retains at most twelve coarse poses and uses the same
    // full-region correlation and ambiguity test as local recovery.
    internal static (double[] Matrix,double Score)? RecoverWide(FootageLumaFrame reference,
        FootageLumaFrame current,Rect2 bounds,double minimum,CancellationToken token,
        out bool ambiguous,double[]? prior=null,bool allowScale=false,bool allowRotation=false)
    {
        ambiguous=false;
        var original=prior is {Length:9}?(double[])prior.Clone():new[]{1d,0d,0d,0d,1d,0d,0d,0d,1d};
        var center=FootagePlanarSolver.Map(original,bounds.GetCenter());
        if(!center.IsFinite()||bounds.Size.X<4||bounds.Size.Y<4)return null;
        var corners=FootagePlanarSolver.ProjectRegion(bounds,original);
        if(corners.Length!=4)return null;
        float shortSide=Math.Min(corners[0].DistanceTo(corners[1]),corners[0].DistanceTo(corners[3]));
        if(!float.IsFinite(shortSide)||shortSide<4)return null;
        // A 32x32 maximum grid per shape prevents quadratic work on 4K.
        float step=Math.Max(2,Math.Max(Math.Max(current.Width,current.Height)/32f,shortSide*.18f));
        float distinct=Math.Max(6,shortSide*.6f);
        double[] scales=allowScale?new[]{.65,.85,1d,1.2,1.5}:new[]{1d};
        double[] angles=allowRotation?new[]{-60d,-30d,0d,30d,60d}:new[]{0d};
        var candidates=new List<(Vector2 Center,double Scale,double Angle,double Score)>(12);
        var trial=new double[9];
        void Matrix(Vector2 target,double scale,double degrees,double[] output)
        {
            double rad=degrees*Math.PI/180,c=scale*Math.Cos(rad),s=scale*Math.Sin(rad);
            for(int k=0;k<3;k++)
            {
                double x=original[k]-center.X*original[k+6],y=original[k+3]-center.Y*original[k+6];
                output[k]=c*x-s*y+target.X*original[k+6];
                output[k+3]=s*x+c*y+target.Y*original[k+6];
                output[k+6]=original[k+6];
            }
        }
        void Keep(Vector2 p,double scale,double angle,double score)
        {
            if(score<minimum-.18)return;
            int nearest=candidates.FindIndex(v=>v.Center.DistanceTo(p)<distinct);
            if(nearest>=0){if(candidates[nearest].Score>=score)return;candidates.RemoveAt(nearest);}
            candidates.Add((p,scale,angle,score));
            candidates.Sort((a,b)=>b.Score.CompareTo(a.Score));
            if(candidates.Count>12)candidates.RemoveAt(candidates.Count-1);
        }
        foreach(double scale in scales)
        foreach(double angle in angles)
        for(float y=step*.5f;y<current.Height;y+=step)
        {
            token.ThrowIfCancellationRequested();
            for(float x=step*.5f;x<current.Width;x+=step)
            {
                var p=new Vector2(x,y);Matrix(p,scale,angle,trial);
                Keep(p,scale,angle,Score(reference,current,bounds,trial,minimum-.18));
            }
        }
        var refined=new List<(Vector2 Center,double Score,double[] Matrix)>(12);
        foreach(var entry in candidates)
        {
            double best=-1;Vector2 location=entry.Center;double bestScale=entry.Scale,bestAngle=entry.Angle;
            void Evaluate(Vector2 p,double scale,double angle)
            {
                token.ThrowIfCancellationRequested();
                Matrix(p,scale,angle,trial);double score=Score(reference,current,bounds,trial,minimum-.12);
                if(score>best){best=score;location=p;bestScale=scale;bestAngle=angle;}
            }
            // Refine spatial position first, then refine scale/angle around
            // the best shape, finally recover pixel-level alignment.
            for(int y=-2;y<=2;y++)for(int x=-2;x<=2;x++)
                Evaluate(entry.Center+new Vector2(x,y)*step*.4f,entry.Scale,entry.Angle);
            var anchor=location;double sc=bestScale,ang=bestAngle;
            foreach(double ds in allowScale?new[]{-.08,0,.08}:new[]{0d})
            foreach(double da in allowRotation?new[]{-10d,0d,10d}:new[]{0d})
                Evaluate(anchor,sc+ds,ang+da);
            anchor=location;sc=bestScale;ang=bestAngle;
            for(int y=-2;y<=2;y++)for(int x=-2;x<=2;x++)
                Evaluate(anchor+new Vector2(x,y),sc,ang);
            if(best<minimum)continue;
            var solved=new double[9];Matrix(location,bestScale,bestAngle,solved);
            if(FootagePlanarSolver.ProjectRegion(bounds,solved).Length==4)refined.Add((location,best,solved));
        }
        if(refined.Count==0)return null;
        refined.Sort((a,b)=>b.Score.CompareTo(a.Score));
        var winner=refined[0];
        ambiguous=refined.Exists(v=>v.Center.DistanceTo(winner.Center)>=distinct&&v.Score>=winner.Score-.055);
        return ambiguous?null:(winner.Matrix,winner.Score);
    }

    internal static bool Ambiguous(FootageLumaFrame reference, FootageLumaFrame current, Rect2 bounds,
        double[] warped, Vector2 center, Vector2 prediction, int reach, double minimum,
        CancellationToken token = default)
    {
        float separation = Math.Max(8, Math.Min(bounds.Size.X, bounds.Size.Y) * .72f);
        float candidateDistance = center.DistanceTo(prediction);
        float radius = Math.Min(reach, candidateDistance + Math.Max(2, reach * .08f));
        if (candidateDistance + radius < separation) return false;
        double score = Score(reference, current, bounds, warped, minimum);
        double competitor = Math.Max(.85, score - .035);
        float step = Math.Max(4, radius / 6);
        int extent = Mathf.CeilToInt(radius / step);
        var alternate = (double[])warped.Clone();
        double Candidate(Vector2 grid)
        {
            if (grid.LengthSquared() > radius * radius) return -1;
            var offset = prediction + grid - center;
            if (offset.LengthSquared() < separation * separation) return -1;
            for (int column = 0; column < 3; column++)
            {
                alternate[column] = warped[column] + offset.X * warped[column + 6];
                alternate[column + 3] = warped[column + 3] + offset.Y * warped[column + 6];
            }
            return Score(reference, current, bounds, alternate, minimum);
        }
        for (int y = -extent; y <= extent; y++)
        {
            token.ThrowIfCancellationRequested();
            for (int x = -extent; x <= extent; x++)
            {
                var grid = new Vector2(x, y) * step;
                double coarse = Candidate(grid);
                if (coarse >= competitor) return true;
                if (coarse < competitor - .14) continue;
                for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                    if (Candidate(grid + new Vector2(dx, dy) * (step / 3)) >= competitor) return true;
            }
        }
        return false;
    }

    private static double Score(FootageLumaFrame reference, FootageLumaFrame current, Rect2 bounds,
        double[] warped, double minimum)
    {
        Correlation combined = default;
        Span<Correlation> quarters = stackalloc Correlation[4];
        quarters.Clear();
        for (int y = 0; y < SamplesPerSide; y++)
        for (int x = 0; x < SamplesPerSide; x++)
        {
            var point = bounds.Position + bounds.Size * new Vector2((x + .5f) / SamplesPerSide, (y + .5f) / SamplesPerSide);
            var match = FootagePlanarSolver.Map(warped, point);
            if (!Read(reference, point, out float first) || !Read(current, match, out float second)) continue;
            combined.Add(first, second);
            int quadrant = (x >= SamplesPerSide / 2 ? 1 : 0) + (y >= SamplesPerSide / 2 ? 2 : 0);
            quarters[quadrant].Add(first, second);
        }
        if (combined.Count < SamplesPerSide * SamplesPerSide * .7) return -1;
        // A high global correlation can otherwise come entirely from three
        // visible quarters while the fourth has left the frame. Keep a
        // minimum amount of spatial support across the whole target before
        // accepting it as the same object.
        foreach (var area in quarters)
            if (area.Count < 8) return -1;
        double score = combined.Score();
        if (score < minimum) return -1;
        int textured = 0, confirmed = 0;
        foreach (var area in quarters)
        {
            if (!area.Textured) continue;
            textured++;
            if (area.Score() >= minimum - .18) confirmed++;
        }
        return textured > 0 && confirmed * 2 > textured ? score : -1;
    }

    private static bool Read(FootageLumaFrame frame, Vector2 point, out float luma)
    {
        luma = 0;
        if (!point.IsFinite() || point.X < 0 || point.Y < 0 || point.X >= frame.Width - 1 || point.Y >= frame.Height - 1)
            return false;
        int x = (int)point.X, y = (int)point.Y;
        float dx = point.X - x, dy = point.Y - y;
        luma = Mathf.Lerp(Mathf.Lerp(frame.Read(x, y), frame.Read(x + 1, y), dx),
            Mathf.Lerp(frame.Read(x, y + 1), frame.Read(x + 1, y + 1), dx), dy);
        return true;
    }
}
