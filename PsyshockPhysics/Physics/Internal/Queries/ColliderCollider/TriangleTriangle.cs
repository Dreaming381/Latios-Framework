using System.Runtime.CompilerServices;
using Latios.Calci;
using Unity.Burst;
using Unity.Burst.CompilerServices;
using Unity.Mathematics;

namespace Latios.Psyshock
{
    internal static class TriangleTriangle
    {
        public static bool AreOverlapping(in TriangleCollider triangleA,
                                          in RigidTransform aTransform,
                                          in TriangleCollider triangleB,
                                          in RigidTransform bTransform)
        {
            var triPointsA        = triangleA.AsSimdFloat3();
            var triPointsB        = triangleB.AsSimdFloat3();
            var shiftedTriPointsA = triPointsA - triPointsA.a;
            var bInATransform     = math.InverseTransformFast(in aTransform, in bTransform);
            var triPointsBinA     = simd.transform(bInATransform, triPointsB) - triPointsA.a;
            return SAT.AreOverlapping(in shiftedTriPointsA, in triPointsBinA);
        }

        public static bool WithinDistance(in TriangleCollider triangleA,
                                          in RigidTransform aTransform,
                                          in TriangleCollider triangleB,
                                          in RigidTransform bTransform,
                                          float maxDistance)
        {
            var triPointsB = triangleB.AsSimdFloat3();
            if (PointRayTriangle.TryGetDegenerateSegmentAndFeatureCodes(in triPointsB, out var segmentB, out _))
                return CapsuleTriangle.WithinDistance(in triangleA, in aTransform, in segmentB, in bTransform, maxDistance);
            var triPointsA = triangleA.AsSimdFloat3();
            if (PointRayTriangle.TryGetDegenerateSegmentAndFeatureCodes(in triPointsA, out var segmentA, out _))
                return CapsuleTriangle.WithinDistance(in triangleB, in bTransform, in segmentA, in aTransform, maxDistance);
            var shiftedTriPointsA = triPointsA - triPointsA.a;
            var bInATransform     = math.InverseTransformFast(in aTransform, in bTransform);
            var triPointsBinA     = simd.transform(bInATransform, triPointsB) - triPointsA.a;

            var sat = SAT.TestAllAxes(in shiftedTriPointsA, in triPointsBinA);
            sat.LargestAxisAndIndex(out float separation, out int separationAxisIndex);
            if (separation > maxDistance)
                return false;
            if (separation >= 0f)
                return TriangleTriangleDistanceSeparated(in shiftedTriPointsA, triPointsBinA, maxDistance, out _, true);

            var separationAxis = SAT.GetSeparationAxis(separationAxisIndex, in shiftedTriPointsA, in triPointsBinA);
            var bShift         = -separation * separationAxis;
            TriangleTriangleDistanceSeparated(in shiftedTriPointsA, triPointsBinA + bShift, float.MaxValue, out var localResult, true);
            return localResult.distance + separation <= maxDistance;
        }

        public static bool DistanceBetween(in TriangleCollider triangleA,
                                           in RigidTransform aTransform,
                                           in TriangleCollider triangleB,
                                           in RigidTransform bTransform,
                                           float maxDistance,
                                           out ColliderDistanceResult result)
        {
            var triPointsB = triangleB.AsSimdFloat3();
            if (PointRayTriangle.TryGetDegenerateSegmentAndFeatureCodes(in triPointsB, out var segmentB, out var segmentToTriangleFeatureCodesB))
            {
                bool segmentHit     = CapsuleTriangle.DistanceBetween(in triangleA, in aTransform, in segmentB, in bTransform, maxDistance, out result);
                result.featureCodeB = (ushort)segmentToTriangleFeatureCodesB[math.min(result.featureCodeB, 2)];
                return segmentHit;
            }

            var triPointsA = triangleA.AsSimdFloat3();
            if (PointRayTriangle.TryGetDegenerateSegmentAndFeatureCodes(in triPointsA, out var segmentA, out var segmentToTriangleFeatureCodesA))
            {
                bool segmentHit     = CapsuleTriangle.DistanceBetween(in triangleB, in bTransform, in segmentA, in aTransform, maxDistance, out result);
                result              = result.ToFlipped();
                result.featureCodeA = (ushort)segmentToTriangleFeatureCodesA[math.min(result.featureCodeA, 2)];
                return segmentHit;
            }

            var shiftedTriPointsA = triPointsA - triPointsA.a;
            var bInATransform     = math.InverseTransformFast(in aTransform, in bTransform);
            var triPointsBinA     = simd.transform(bInATransform, triPointsB) - triPointsA.a;

            var sat = SAT.TestAllAxes(in shiftedTriPointsA, in triPointsBinA);
            sat.LargestAxisAndIndex(out float separation, out int separationAxisIndex);
            if (separation > maxDistance)
            {
                result = default;
                return false;
            }
            var                            separationAxis = SAT.GetSeparationAxis(separationAxisIndex, in shiftedTriPointsA, in triPointsBinA);
            ColliderDistanceResultInternal localResult;
            if (separation >= 0f)
            {
                bool hit = TriangleTriangleDistanceSeparated(in shiftedTriPointsA, triPointsBinA, maxDistance, out localResult);
                if (!hit)
                {
                    result = default;
                    return false;
                }
            }
            else
            {
                var bShift = -separation * separationAxis;
                TriangleTriangleDistanceSeparated(in shiftedTriPointsA, triPointsBinA + bShift, float.MaxValue, out localResult);
                localResult.hitpointB -= bShift;
                localResult.distance  += separation;
            }
            localResult.normalA             = PointRayTriangle.TriangleNormalFromFeatureCode(localResult.featureCodeA, in shiftedTriPointsA, separationAxis);
            float3 pierceDirectionInBSpace  = math.InverseRotateFast(bInATransform.rot, -separationAxis);
            float3 normalBInBSpace          = PointRayTriangle.TriangleNormalFromFeatureCode(localResult.featureCodeB, in triPointsB, pierceDirectionInBSpace);
            localResult.normalB             = math.rotate(bInATransform.rot, normalBInBSpace);
            localResult.hitpointA          += triangleA.pointA;
            localResult.hitpointB          += triangleA.pointA;
            result                          = InternalQueryTypeUtilities.BinAResultToWorld(in localResult, aTransform);
            return localResult.distance <= maxDistance;
        }

        public static bool ColliderCast(in TriangleCollider triangleToCast,
                                        in RigidTransform castStart,
                                        float3 castEnd,
                                        in TriangleCollider targetTriangle,
                                        in RigidTransform targetTriangleTransform,
                                        out ColliderCastResult result)
        {
            var triPointsA          = triangleToCast.AsSimdFloat3();
            var triPointsB          = targetTriangle.AsSimdFloat3();
            var shiftedTriPointsA   = triPointsA - triPointsA.a;
            var bInATransform       = math.InverseTransformFast(in castStart, in targetTriangleTransform);
            var triPointsBinA       = simd.transform(bInATransform, triPointsB) - triPointsA.a;
            var castDisplacement    = castEnd - castStart.pos;
            var castDisplacementInA = math.InverseRotateFast(castStart.rot, castDisplacement);

            if (!SAT.CastAllAxes(in shiftedTriPointsA, in triPointsBinA, castDisplacementInA, out float fraction))
            {
                result = default;
                return false;
            }
            var casterHitTransform  = castStart;
            casterHitTransform.pos += castDisplacement * fraction;
            DistanceBetween(in triangleToCast, in casterHitTransform, in targetTriangle, in targetTriangleTransform, float.MaxValue, out var distanceResult);

            // If we cast a triangle oriented parallel to its target, the hit doesn't really know which side the triangle normals should be oriented.
            // Correct these based on the cast directions.
            if (distanceResult.featureCodeA == 0x8000 && math.dot(distanceResult.normalA, castDisplacement) < 0f)
                distanceResult.normalA = -distanceResult.normalA;
            if (distanceResult.featureCodeB == 0x8000 && math.dot(distanceResult.normalB, castDisplacement) > 0f)
                distanceResult.normalB = -distanceResult.normalB;

            result = new ColliderCastResult
            {
                distance                 = fraction * math.length(castDisplacement),
                hitpoint                 = distanceResult.hitpointA,
                normalOnCaster           = distanceResult.normalA,
                normalOnTarget           = distanceResult.normalB,
                subColliderIndexOnCaster = 0,
                subColliderIndexOnTarget = 0
            };

            return true;
        }

        public static UnitySim.ContactsBetweenResult UnityContactsBetween(in TriangleCollider triangleA,
                                                                          in RigidTransform aTransform,
                                                                          in TriangleCollider triangleB,
                                                                          in RigidTransform bTransform,
                                                                          in ColliderDistanceResult distanceResult)
        {
            UnitySim.ContactsBetweenResult result        = default;
            var                            bInATransform = math.mul(math.inverse(aTransform), bTransform);
            var                            triangleBinA  = new TriangleCollider(math.transform(bInATransform, triangleB.pointA), math.transform(bInATransform, triangleB.pointB),
                                                     math.transform(bInATransform, triangleB.pointC));

            // We attempt to identify point-face pairs for deriving the contact normal for improved robustness.
            var featureTypes  = (distanceResult.featureCodeA >> 12) & 0x0c;
            featureTypes     |= distanceResult.featureCodeB >> 14;
            float3 aLocalContactNormal;
            switch (featureTypes)
            {
                case 0:  // A point and B point
                case 1:  // A point and B edge
                case 4:  // A edge and B point
                case 5:  // A edge and B edge
                {
                    // Compute the contact normal based on contact points from GJK.
                    aLocalContactNormal =
                        math.normalizesafe((distanceResult.hitpointB - distanceResult.hitpointA) * math.select(1f, -1f, distanceResult.distance < 0f), float3.zero);
                    // Yes, normalizesafe has produced "valid" normals on floating point errors before. The result can get pretty noisy, so the tolerance is high.
                    aLocalContactNormal = math.select(aLocalContactNormal, float3.zero, math.abs(distanceResult.distance) < 1e-3f);
                    if (aLocalContactNormal.Equals(float3.zero))
                    {
                        aLocalContactNormal = math.normalize(distanceResult.normalA - distanceResult.normalB);
                    }
                    aLocalContactNormal = math.InverseRotateFast(aTransform.rot, aLocalContactNormal);
                    break;
                }
                case 2:  // A point and B face
                case 6:  // A edge and B face
                {
                    // For A edge, this can only happen due to some bizarre precision issues.
                    // But we'll handle it anyways by just using the face normal of B.
                    aLocalContactNormal = math.normalize(math.cross(triangleBinA.pointB - triangleBinA.pointA, triangleBinA.pointC - triangleBinA.pointA));
                    aLocalContactNormal = math.select(aLocalContactNormal,
                                                      -aLocalContactNormal,
                                                      math.dot(math.rotate(aTransform.rot, aLocalContactNormal), distanceResult.normalB) > 0f);
                    break;
                }
                case 8:  // A face and B point
                case 9:  // A face and B edge
                case 10:  // A face and B face
                {
                    // For B edge and face, this can only happen due to some bizarre precision issues.
                    // But we'll handle it anyways by just using the face normal of A.
                    aLocalContactNormal = math.normalize(math.cross(triangleA.pointB - triangleA.pointA, triangleA.pointC - triangleA.pointA));
                    aLocalContactNormal = math.select(aLocalContactNormal,
                                                      -aLocalContactNormal,
                                                      math.dot(math.rotate(aTransform.rot, aLocalContactNormal), distanceResult.normalA) < 0f);
                    break;
                }
                default:
                    aLocalContactNormal = default;
                    break;
            }

            {
                result.contactNormal = math.rotate(aTransform, -aLocalContactNormal);

                var bLocalContactNormal = -aLocalContactNormal;
                PointRayTriangle.BestFacePlanesAndVertices(in triangleA,
                                                           aLocalContactNormal,
                                                           out var aEdgePlaneNormals,
                                                           out var aEdgePlaneDistances,
                                                           out var aPlane,
                                                           out var aVertices);
                PointRayTriangle.BestFacePlanesAndVertices(in triangleBinA,
                                                           bLocalContactNormal,
                                                           out var bEdgePlaneNormals,
                                                           out var bEdgePlaneDistances,
                                                           out var bPlane,
                                                           out var bVertices);
                bool needsClosestPoint = true;

                if (math.abs(math.dot(bPlane.normal, aLocalContactNormal)) > 0.05f)
                {
                    var distanceScalarAlongContactNormalB = math.rcp(math.dot(-aLocalContactNormal, bPlane.normal));

                    // Project and clip edges of A onto the face of B.
                    for (int edgeIndex = 0; edgeIndex < 3; edgeIndex++)
                    {
                        var rayStart          = aVertices.a;
                        var rayDisplacement   = aVertices.b - rayStart;
                        var rayRelativeStarts = simd.dot(rayStart, bEdgePlaneNormals) - bEdgePlaneDistances;
                        var relativeDiffs     = simd.dot(rayDisplacement, bEdgePlaneNormals);
                        var rayRelativeEnds   = rayRelativeStarts + relativeDiffs;
                        var rayFractions      = math.select(-rayRelativeStarts / relativeDiffs, float4.zero, relativeDiffs == float4.zero);
                        var startsInside      = rayRelativeStarts <= 0f;
                        var endsInside        = rayRelativeEnds <= 0f;
                        var projectsOnFace    = startsInside | endsInside;
                        var enterFractions    = math.select(float4.zero, rayFractions, !startsInside & rayFractions > float4.zero);
                        var exitFractions     = math.select(1f, rayFractions, !endsInside & rayFractions < 1f);
                        var fractionA         = math.cmax(enterFractions);
                        var fractionB         = math.cmin(exitFractions);

                        if (math.all(projectsOnFace) && fractionA < fractionB)
                        {
                            // Add the two contacts from the possibly clipped segment
                            var clippedSegmentA = rayStart + fractionA * rayDisplacement;
                            var aDistance       = mathex.SignedDistance(bPlane, clippedSegmentA) * distanceScalarAlongContactNormalB;
                            result.Add(math.transform(aTransform, clippedSegmentA + aLocalContactNormal * aDistance), aDistance);
                            needsClosestPoint &= aDistance > distanceResult.distance + 1e-4f;
                            if (fractionB < 1f)  // Avoid duplication when vertex is not clipped
                            {
                                var clippedSegmentB = rayStart + fractionB * rayDisplacement;
                                var bDistance       = mathex.SignedDistance(bPlane, clippedSegmentB) * distanceScalarAlongContactNormalB;
                                result.Add(math.transform(aTransform, clippedSegmentB + aLocalContactNormal * bDistance), bDistance);
                                needsClosestPoint &= bDistance > distanceResult.distance + 1e-4f;
                            }
                        }
                        aVertices = aVertices.bcaa;
                    }

                    // Project vertices of B onto the face of A
                    var distanceScalarAlongContactNormalA = math.rcp(math.dot(aLocalContactNormal, aPlane.normal));
                    for (int i = 0; i < 3; i++)
                    {
                        var vertex = bVertices[i];
                        if (math.all(simd.dot(aEdgePlaneNormals, vertex) < aEdgePlaneDistances))
                        {
                            var distance = mathex.SignedDistance(aPlane, vertex) * distanceScalarAlongContactNormalA;
                            result.Add(math.transform(aTransform, vertex), distance);
                            needsClosestPoint &= distance > distanceResult.distance + 1e-4f;
                        }
                    }
                }
                else if (math.abs(math.dot(aPlane.normal, aLocalContactNormal)) > 0.05f)
                {
                    var distanceScalarAlongContactNormalA = math.rcp(math.dot(aLocalContactNormal, aPlane.normal));

                    // Project and clip edges of B onto the face of A.
                    for (int edgeIndex = 0; edgeIndex < 3; edgeIndex++)
                    {
                        var rayStart          = bVertices.a;
                        var rayDisplacement   = bVertices.b - rayStart;
                        var rayRelativeStarts = simd.dot(rayStart, aEdgePlaneNormals) - aEdgePlaneDistances;
                        var relativeDiffs     = simd.dot(rayDisplacement, aEdgePlaneNormals);
                        var rayRelativeEnds   = rayRelativeStarts + relativeDiffs;
                        var rayFractions      = math.select(-rayRelativeStarts / relativeDiffs, float4.zero, relativeDiffs == float4.zero);
                        var startsInside      = rayRelativeStarts <= 0f;
                        var endsInside        = rayRelativeEnds <= 0f;
                        var projectsOnFace    = startsInside | endsInside;
                        var enterFractions    = math.select(float4.zero, rayFractions, !startsInside & rayFractions > float4.zero);
                        var exitFractions     = math.select(1f, rayFractions, !endsInside & rayFractions < 1f);
                        var fractionA         = math.cmax(enterFractions);
                        var fractionB         = math.cmin(exitFractions);

                        if (math.all(projectsOnFace) && fractionA < fractionB)
                        {
                            // Add the two contacts from the possibly clipped segment
                            var clippedSegmentA = rayStart + fractionA * rayDisplacement;
                            var aDistance       = mathex.SignedDistance(aPlane, clippedSegmentA) * distanceScalarAlongContactNormalA;
                            result.Add(math.transform(aTransform, clippedSegmentA), aDistance);
                            needsClosestPoint &= aDistance > distanceResult.distance + 1e-4f;
                            if (fractionB < 1f)  // Avoid duplication when vertex is not clipped
                            {
                                var clippedSegmentB = rayStart + fractionB * rayDisplacement;
                                var bDistance       = mathex.SignedDistance(aPlane, clippedSegmentB) * distanceScalarAlongContactNormalA;
                                result.Add(math.transform(aTransform, clippedSegmentB), bDistance);
                                needsClosestPoint &= bDistance > distanceResult.distance + 1e-4f;
                            }
                        }
                        bVertices = bVertices.bcaa;
                    }
                }

                if (!needsClosestPoint)
                {
                    return result;
                }
            }

            result.Add(distanceResult.hitpointB, distanceResult.distance);
            return result;
        }

        static class SAT
        {
            public unsafe struct SatResult
            {
                fixed float axes[12];  // aPlane is at index 3 and bPlane is at index 7. 11 repeats 7.
                public float this[int index]
                {
                    get => axes[index];
                    set => axes[index] = value;
                }

                public void LargestAxisAndIndex(out float separation, out int index)
                {
                    float4 a           = new float4(axes[0], axes[1], axes[2], axes[3]);
                    float4 b           = new float4(axes[4], axes[5], axes[6], axes[7]);
                    float4 c           = new float4(axes[8], axes[9], axes[10], axes[11]);
                    int4   ai          = new int4(0, 1, 2, 3);
                    int4   bi          = new int4(4, 5, 6, 7);
                    int4   ci          = new int4(8, 9, 10, 11);
                    bool4  bBeatsA     = b > a;
                    float4 bestAB      = math.select(a, b, bBeatsA);
                    int4   bestIndexAB = math.select(ai, bi, bBeatsA);
                    bool4  cBeatsAb    = c > bestAB;
                    float4 best4       = math.select(bestAB, c, cBeatsAb);
                    int4   bestIndex4  = math.select(bestIndexAB, ci, cBeatsAb);
                    separation         = math.cmax(best4);
                    index              = bestIndex4[math.tzcnt(math.bitmask(separation == best4))];
                }
            }

            public static SatResult TestAllAxes(in simdFloat3 triPointsA, in simdFloat3 triPointsB)
            {
                static void Assign(ref SatResult result, int offset, float4 axes)
                {
                    result[offset]     = axes.x;
                    result[offset + 1] = axes.y;
                    result[offset + 2] = axes.z;
                    result[offset + 3] = axes.w;
                }
                static float4 ScaleValidate(float4 satResult, in simdFloat3 axes)
                {
                    float4 axesLengthSq  = simd.lengthsq(axes);
                    bool4  valid         = axesLengthSq > PointRaySphere.kUnmeasurableLengthSqThreshold;
                    satResult           *= math.rsqrt(axesLengthSq);
                    return math.select(float.MinValue, satResult, valid);
                }

                simdFloat3 triEdgesA  = triPointsA.bcab - triPointsA;
                simdFloat3 triEdgesB  = triPointsB.bcab - triPointsB;
                float3     triNormalA = PointRayTriangle.PlaneUnnormalHighPrecisionFromPoints(in triPointsA);
                float3     triNormalB = PointRayTriangle.PlaneUnnormalHighPrecisionFromPoints(in triPointsB);
                SatResult  result     = default;
                simdFloat3 axes03     = simd.cross(triEdgesA.a, triEdgesB);
                axes03.d              = triNormalA;
                Assign(ref result, 0, ScaleValidate(SatAxes(in axes03, in triPointsA, in triPointsB), in axes03));
                simdFloat3 axes47 = simd.cross(triEdgesA.b, triEdgesB);
                axes47.d          = triNormalB;
                Assign(ref result, 4, ScaleValidate(SatAxes(in axes47, in triPointsA, in triPointsB), in axes47));
                simdFloat3 axes811 = simd.cross(triEdgesA.c, triEdgesB);
                Assign(ref result, 8, ScaleValidate(SatAxes(in axes811, in triPointsA, in triPointsB), in axes811));
                result[11] = result[7];
                return result;
            }

            public static bool AreOverlapping(in simdFloat3 triPointsA, in simdFloat3 triPointsB)
            {
                simdFloat3 triEdgesA  = triPointsA.bcab - triPointsA;
                simdFloat3 triEdgesB  = triPointsB.bcab - triPointsB;
                float3     triNormalA = PointRayTriangle.PlaneUnnormalHighPrecisionFromPoints(in triPointsA);
                float3     triNormalB = PointRayTriangle.PlaneUnnormalHighPrecisionFromPoints(in triPointsB);
                simdFloat3 axes03     = simd.cross(triEdgesA.a, triEdgesB);
                axes03.d              = triNormalA;
                float4 results03      = SatAxes(in axes03, in triPointsA, in triPointsB);
                if (math.any(results03 > 0f))
                    return false;
                simdFloat3 axes47 = simd.cross(triEdgesA.b, triEdgesB);
                axes47.d          = triNormalB;
                float4 results47  = SatAxes(in axes47, in triPointsA, in triPointsB);
                if (math.any(results47 > 0f))
                    return false;
                simdFloat3 axes811    = simd.cross(triEdgesA.c, triEdgesB);
                float4     results811 = SatAxes(in axes811, in triPointsA, in triPointsB);
                if (math.any(results811 > 0f))
                    return false;

                // Todo: Find an early-out that can rule out non-coplanar triangles here.

                // Triangles may be coplanar. Test planes formed by each edge normal.
                simdFloat3 edgeNormalsA = simd.cross(triNormalA, triEdgesA);
                if (math.any(SatAxes(in edgeNormalsA, in triPointsA, in triPointsB) > 0f))
                    return false;
                simdFloat3 edgeNormalsB = simd.cross(triNormalB, triEdgesB);
                return !math.any(SatAxes(in edgeNormalsB, in triPointsA, in triPointsB) > 0f);
            }

            public static float3 GetSeparationAxis(int axisIndex, in simdFloat3 triPointsA, in simdFloat3 triPointsB)
            {
                float3 axis;
                if ((axisIndex & 3) == 3)
                {
                    simdFloat3 points = axisIndex == 3 ? triPointsA : triPointsB;
                    axis              = PointRayTriangle.PlaneUnnormalHighPrecisionFromPoints(in points);
                }
                else
                {
                    int    aEdgeIndex = axisIndex / 4;
                    int    bEdgeIndex = axisIndex % 4;  // Assume this cannot be 3 due to branch above.
                    float3 aEdge      = triPointsA[aEdgeIndex + 1] - triPointsA[aEdgeIndex];
                    float3 bEdge      = triPointsB[bEdgeIndex + 1] - triPointsB[bEdgeIndex];
                    axis              = math.cross(aEdge, bEdge);
                }
                axis = math.normalize(axis);
                // Point the axis in the separating direction
                float4 dotsA = simd.dot(triPointsA, axis);
                float4 dotsB = simd.dot(triPointsB, axis);
                return math.select(-axis, axis, math.cmin(dotsB) - math.cmax(dotsA) >= math.cmin(dotsA) - math.cmax(dotsB));
            }

            static float4 SatAxes(in simdFloat3 axes, in simdFloat3 triPointsA, in simdFloat3 triPointsB)
            {
                float4 dotsAPointA = simd.dot(axes, triPointsA.a);
                float4 dotsAPointB = simd.dot(axes, triPointsA.b);
                float4 dotsAPointC = simd.dot(axes, triPointsA.c);
                float4 minDotsA    = math.min(math.min(dotsAPointA, dotsAPointB), dotsAPointC);
                float4 maxDotsA    = math.max(math.max(dotsAPointA, dotsAPointB), dotsAPointC);
                float4 dotsBPointA = simd.dot(axes, triPointsB.a);
                float4 dotsBPointB = simd.dot(axes, triPointsB.b);
                float4 dotsBPointC = simd.dot(axes, triPointsB.c);
                float4 minDotsB    = math.min(math.min(dotsBPointA, dotsBPointB), dotsBPointC);
                float4 maxDotsB    = math.max(math.max(dotsBPointA, dotsBPointB), dotsBPointC);
                return math.max(minDotsB - maxDotsA, minDotsA - maxDotsB);
            }

            // The concept here is similar to BoxTriangle casted SAT where we solve for the point in which at least one axis is 0 and no axis is positive.
            public static bool CastAllAxes(in simdFloat3 triPointsA, in simdFloat3 triPointsB, float3 castDisplacement, out float fraction)
            {
                simdFloat3 triEdgesA  = triPointsA.bcab - triPointsA;
                simdFloat3 triEdgesB  = triPointsB.bcab - triPointsB;
                float3     triNormalA = PointRayTriangle.PlaneUnnormalHighPrecisionFromPoints(in triPointsA);
                float3     triNormalB = PointRayTriangle.PlaneUnnormalHighPrecisionFromPoints(in triPointsB);
                simdFloat3 axes03     = simd.cross(triEdgesA.a, triEdgesB);
                axes03.d              = triNormalA;
                SatCastAxes(in axes03,  in triPointsA, in triPointsB, castDisplacement, out float4 minFraction03,  out float4 maxFraction03);
                simdFloat3 axes47 = simd.cross(triEdgesA.b, triEdgesB);
                axes47.d          = triNormalB;
                SatCastAxes(in axes47,  in triPointsA, in triPointsB, castDisplacement, out float4 minFraction47,  out float4 maxFraction47);
                simdFloat3 axes811 = simd.cross(triEdgesA.c, triEdgesB);
                SatCastAxes(in axes811, in triPointsA, in triPointsB, castDisplacement, out float4 minFraction811, out float4 maxFraction811);
                if (true)  // Todo: Define a possibly-coplanar metric here.
                {
                    // Triangles may be coplanar. Test planes formed by each edge normal.
                    simdFloat3 edgeNormalsA = simd.cross(triNormalA, triEdgesA);
                    SatCastAxes(in edgeNormalsA, in triPointsA, in triPointsB, castDisplacement, out float4 minFractionEdgesA, out float4 maxFractionEdgesA);
                    simdFloat3 edgeNormalsB = simd.cross(triNormalB, triEdgesB);
                    SatCastAxes(in edgeNormalsB, in triPointsA, in triPointsB, castDisplacement, out float4 minFractionEdgesB, out float4 maxFractionEdgesB);
                    minFraction811 = math.max(math.max(minFractionEdgesA, minFractionEdgesB), minFraction811);
                    maxFraction811 = math.min(math.min(maxFractionEdgesA, maxFractionEdgesB), maxFraction811);
                }
                float min = math.cmax(math.max(math.max(minFraction03, minFraction47), minFraction811));
                float max = math.cmin(math.min(math.min(maxFraction03, maxFraction47), maxFraction811));
                fraction  = min;
                return min > 0f && min <= math.min(max, 1f);
            }

            static void SatCastAxes(in simdFloat3 axes, in simdFloat3 triPointsA, in simdFloat3 triPointsB, float3 castDisplacement, out float4 minFraction, out float4 maxFraction)
            {
                float4 dotsAPointA        = simd.dot(axes, triPointsA.a);
                float4 dotsAPointB        = simd.dot(axes, triPointsA.b);
                float4 dotsAPointC        = simd.dot(axes, triPointsA.c);
                float4 minDotsA           = math.min(math.min(dotsAPointA, dotsAPointB), dotsAPointC);
                float4 maxDotsA           = math.max(math.max(dotsAPointA, dotsAPointB), dotsAPointC);
                float4 dotsBPointA        = simd.dot(axes, triPointsB.a);
                float4 dotsBPointB        = simd.dot(axes, triPointsB.b);
                float4 dotsBPointC        = simd.dot(axes, triPointsB.c);
                float4 minDotsB           = math.min(math.min(dotsBPointA, dotsBPointB), dotsBPointC);
                float4 maxDotsB           = math.max(math.max(dotsBPointA, dotsBPointB), dotsBPointC);
                float4 castProjections    = simd.dot(axes, castDisplacement);
                float4 maxAToMinB         = (minDotsB - maxDotsA) / castProjections;
                float4 minAToMaxB         = (maxDotsB - minDotsA) / castProjections;
                bool4  castOrthogonal     = castProjections == 0f;
                float4 orthogonalFraction = math.select(float.MaxValue, float.MinValue, (minDotsB <= maxDotsA) & (maxDotsB >= minDotsA));
                minFraction               = math.select(math.min(minAToMaxB, maxAToMinB), orthogonalFraction, castOrthogonal);
                maxFraction               = math.select(math.max(minAToMaxB, maxAToMinB), -orthogonalFraction, castOrthogonal);
            }
        }

        // We use this separated path both to handle overlapping and separated queries. For overlapping, we use the SAT to separate them first, then run this algorithm.
        private static bool TriangleTriangleDistanceSeparated(in simdFloat3 triPointsA,
                                                              simdFloat3 triPointsB,
                                                              float maxDistance,
                                                              out ColliderDistanceResultInternal result,
                                                              bool distanceOnly = false)
        {
            simdFloat3 triEdgesB = triPointsB.bcab - triPointsB;

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            float4 EdgeEdgeDistanceSqs(float3 startA, float3 edgeA, float3 nonEdgeVertexA, out bool absoluteClosestFound)
            {
                // Optimized implementation of SegmentSegment that filters out endpoints and doesn't bother with normal directions.
                simdFloat3 axis                 = simd.cross(edgeA, triEdgesB);
                float4     axisLengthSq         = simd.lengthsq(axis);
                simdFloat3 startAToStartB       = triPointsB - startA;
                float4     fractionAlongAScaled = simd.dot(simd.cross(startAToStartB, triEdgesB), axis);
                // Unlike SegmentSegment, we assume that there was no clamping. So we can just find edgeB's intersection against edgeA x axis plane.
                float4 fractionAlongBScaled  = simd.dot(simd.cross(startAToStartB, edgeA), axis);
                float4 separation            = simd.dot(startAToStartB, axis);
                bool4  isValid               = axisLengthSq > PointRaySphere.kUnmeasurableLengthSqThreshold;
                isValid                     &= (fractionAlongAScaled > 0f) & (fractionAlongAScaled < axisLengthSq);
                isValid                     &= (fractionAlongBScaled > 0f) & (fractionAlongBScaled < axisLengthSq);

                // The cross product axis can have some amount of tilt error, which is especially prominent when the edges are nearly parallel.
                // The easy-to-reason-about error is that the tilt will underestimate by 1 - cos(tiltError).
                // However, we are projecting the startAToStartB onto the axis, which only accurately reflects the separation when the axis is truly perpendicular
                // to both edges. When there's a tilt error, the edges leak into this projection by a factor of (distanceAlongA + distanceAlongB) * sin(tiltError).
                // The leak produces a much larger error. The derivative of sin(x) at x = 0 is 1, and the tiltError will be small because it is an error. Thus we
                // can approximate this error as (distanceAlongA + distanceAlongB) * tiltError. However, we can simply project those edges on the tilted axis
                // along the distances to get the error. And since that's the error, that's also the correction needed for the squared distance.
                float4 axisDotEdgeA     = simd.dot(axis, edgeA);
                float4 axisDotEdgeB     = simd.dot(axis, triEdgesB);
                float4 scaledTiltError  = fractionAlongAScaled * axisDotEdgeA - fractionAlongBScaled * axisDotEdgeB;
                separation             -= scaledTiltError / axisLengthSq;
                float4 distanceSq       = separation * separation / axisLengthSq;

                float  edgeALengthSq               = math.lengthsq(edgeA);
                float4 edgeBLengthSq               = simd.lengthsq(triEdgesB);
                float4 parallelRefinementThreshold = 2f * math.EPSILON * edgeALengthSq * edgeBLengthSq;
                bool4  needsRefinement             = axisLengthSq < parallelRefinementThreshold;
                if (Hint.Unlikely(math.any(needsRefinement & isValid)))
                {
                    simdFloat3 edgeAWide      = new simdFloat3(edgeA);
                    simdFloat3 closestOnA     = startA + edgeAWide * (fractionAlongAScaled / axisLengthSq);
                    float4     fractionAlongB = math.saturate(simd.dot(closestOnA - triPointsB, triEdgesB) / edgeBLengthSq);
                    simdFloat3 closestOnB     = triPointsB + triEdgesB * fractionAlongB;
                    float4     fractionAlongA = math.saturate(simd.dot(closestOnB - startA, edgeAWide) / edgeALengthSq);
                    closestOnA                = startA + edgeAWide * fractionAlongA;
                    distanceSq                = math.select(distanceSq, simd.distancesq(closestOnA, closestOnB), needsRefinement);
                }

                bool4 possiblyClosestFound = isValid & !needsRefinement & (separation != 0f);
                absoluteClosestFound       = false;
                if (math.any(possiblyClosestFound))
                {
                    // Because of the possible axis error, we compare how much each nonEdgeVertex swings via the axis error along the axis direction
                    // vs how far away the nonEdgeVertex is from the edge along the axis direction.
                    simdFloat3 edgeBStartsToNonEdgeVertex  = triPointsB.cabc - triPointsB;
                    float4     nonEdgeVertexAAlongAxis     = math.chgsign(simd.dot(axis, nonEdgeVertexA - startA), separation);
                    float4     nonEdgeVertexBAlongAxis     = math.chgsign(simd.dot(axis, edgeBStartsToNonEdgeVertex), separation);
                    float      nonEdgeVertexAAlongEdgeA    = math.dot(edgeA, nonEdgeVertexA - startA);
                    float4     nonEdgeVertexBAlongEdgeB    = simd.dot(triEdgesB, edgeBStartsToNonEdgeVertex);
                    bool4      nonEdgeVertexAIsAway        = math.abs(nonEdgeVertexAAlongEdgeA * axisDotEdgeA) < math.abs(nonEdgeVertexAAlongAxis) * edgeALengthSq;
                    bool4      nonEdgeVertexBIsAway        = math.abs(nonEdgeVertexBAlongEdgeB * axisDotEdgeB) < math.abs(nonEdgeVertexBAlongAxis) * edgeBLengthSq;
                    bool4      closestFound                = (nonEdgeVertexAAlongAxis <= 0f) & (nonEdgeVertexBAlongAxis >= 0f);
                    closestFound                          &= nonEdgeVertexAIsAway & nonEdgeVertexBIsAway & possiblyClosestFound;
                    absoluteClosestFound                   = math.any(closestFound);
                }

                return math.select(float.MaxValue, distanceSq, isValid);
            }

            // Test and reduce edge pairs
            float4 edgeDistSqAB = EdgeEdgeDistanceSqs(triPointsA.a, triPointsA.b - triPointsA.a, triPointsA.c, out bool absoluteClosestFoundAB);
            float4 edgeDistSqBC = EdgeEdgeDistanceSqs(triPointsA.b, triPointsA.c - triPointsA.b, triPointsA.a, out bool absoluteClosestFoundBC);
            float4 edgeDistSqCA = EdgeEdgeDistanceSqs(triPointsA.c, triPointsA.a - triPointsA.c, triPointsA.b, out bool absoluteClosestFoundCA);

            bool4  bcBeatsAb       = edgeDistSqBC < edgeDistSqAB;
            float4 edgesBestDistSq = math.select(edgeDistSqAB, edgeDistSqBC, bcBeatsAb);
            int4   edgesBestCodes  = math.select(int4.zero, 4, bcBeatsAb);
            bool4  caWins          = edgeDistSqCA < edgesBestDistSq;
            edgesBestDistSq = math.select(edgesBestDistSq, edgeDistSqCA, caWins);
            edgesBestCodes  = math.select(edgesBestCodes, 8, caWins);
            float bestEdgeDistSq             = math.cmin(edgesBestDistSq);
            bool  absoluteClosestFoundIsEdge = absoluteClosestFoundAB | absoluteClosestFoundBC | absoluteClosestFoundCA;

            // Vertices against opposing shapes unless we know we have found the edge already.
            float      bestVertexDistSq     = float.MaxValue;
            float4     verticesBestDistSq   = float.MaxValue;
            simdFloat3 verticesClosestA     = default;
            simdFloat3 verticesClosestB     = default;
            int4       verticesFeatureCodeA = default;
            int4       verticesFeatureCodeB = default;
            if (!absoluteClosestFoundIsEdge)
            {
                float4 pointsAOnBDistSq =
                    PointRayTriangle.Points4TriangleDistanceSqNonDenegerate(in triPointsA, in triPointsB, out simdFloat3 hitpointsOnB, out int4 featureCodesB);
                float4 pointsBOnADistSq =
                    PointRayTriangle.Points4TriangleDistanceSqNonDenegerate(in triPointsB, in triPointsA, out simdFloat3 hitpointsOnA, out int4 featureCodesA);
                bool4 bOnAIsBetter = pointsBOnADistSq <= pointsAOnBDistSq;
                verticesBestDistSq   = math.select(pointsAOnBDistSq, pointsBOnADistSq, bOnAIsBetter);
                verticesClosestA     = simd.select(triPointsA, hitpointsOnA, bOnAIsBetter);
                verticesClosestB     = simd.select(hitpointsOnB, triPointsB, bOnAIsBetter);
                verticesFeatureCodeA = math.select(new int4(0, 1, 2, 0), featureCodesA, bOnAIsBetter);
                verticesFeatureCodeB = math.select(featureCodesB, new int4(0, 1, 2, 0), bOnAIsBetter);

                bestVertexDistSq = math.cmin(verticesBestDistSq);
            }

            // If we couldn't find a good result, return early. Note that the vertex path can detect penetration if its squared distance is 0, so we have to ensure it is above that.
            if (math.min(bestEdgeDistSq, bestVertexDistSq) > math.max(0, maxDistance * math.abs(maxDistance)))
            {
                result = default;
                return false;
            }

            float  distSq;
            float3 closestOnA, closestOnB;
            ushort featureCodeA, featureCodeB;

            if (bestVertexDistSq <= bestEdgeDistSq)
            {
                distSq = bestVertexDistSq;
                if (distanceOnly)
                {
                    result          = default;
                    result.distance = math.sqrt(distSq);
                    return result.distance <= maxDistance;
                }
                int bestLane = math.tzcnt(math.bitmask(bestVertexDistSq == verticesBestDistSq));

                closestOnA   = verticesClosestA[bestLane];
                closestOnB   = verticesClosestB[bestLane];
                featureCodeA = (ushort)verticesFeatureCodeA[bestLane];
                featureCodeB = (ushort)verticesFeatureCodeB[bestLane];
            }
            else
            {
                distSq = bestEdgeDistSq;
                if (distanceOnly)
                {
                    result          = default;
                    result.distance = math.sqrt(distSq);
                    return result.distance <= maxDistance;
                }

                int bLane = math.tzcnt(math.bitmask(bestEdgeDistSq == edgesBestDistSq));
                int aLane = edgesBestCodes[bLane] / 4;
                featureCodeA = (ushort)(0x4000 + aLane);
                featureCodeB = (ushort)(0x4000 + bLane);
                float3 startA               = triPointsA[aLane];
                float3 endA                 = triPointsA[aLane + 1];
                float3 edgeA                = endA - startA;
                float3 startB               = triPointsB[bLane];
                float3 endB                 = triPointsB[bLane + 1];
                float3 edgeB                = endB - startB;
                float3 axis                 = math.cross(edgeA, edgeB);
                float  axisLengthSq         = math.lengthsq(axis);
                float3 startAToStartB       = startB - startA;
                float  fractionAlongAScaled = math.dot(math.cross(startAToStartB, edgeB), axis);
                closestOnA = startA + edgeA * (fractionAlongAScaled / axisLengthSq);
                float                         edgeBLengthSq  = math.lengthsq(edgeB);
                float                         fractionAlongB = math.saturate(math.dot(closestOnA - startB, edgeB) / edgeBLengthSq);
                closestOnB = startB + edgeB * fractionAlongB;
                float                         edgeALengthSq  = math.lengthsq(edgeA);
                float                         fractionAlongA = math.saturate(math.dot(closestOnB - startA, edgeA) / edgeALengthSq);
                closestOnA = startA + edgeA * fractionAlongA;
            }

            result = new ColliderDistanceResultInternal
            {
                hitpointA    = closestOnA,
                hitpointB    = closestOnB,
                distance     = math.sqrt(distSq),
                featureCodeA = featureCodeA,
                featureCodeB = featureCodeB,
            };
            return result.distance <= maxDistance;
        }
    }
}

