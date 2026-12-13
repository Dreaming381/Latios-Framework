using System.Runtime.CompilerServices;
using Latios.Calci;
using Unity.Burst;
using Unity.Burst.CompilerServices;
using Unity.Mathematics;

namespace Latios.Psyshock
{
    internal static class BoxTriangle
    {
        public static bool AreOverlapping(in TriangleCollider triangle,
                                          in RigidTransform triangleTransform,
                                          in BoxCollider box,
                                          in RigidTransform boxTransform)
        {
            var shiftedBoxTransform  = boxTransform;
            shiftedBoxTransform.pos += math.rotate(boxTransform.rot, box.center);
            var triangleInBoxSpace   = math.InverseTransformFast(in shiftedBoxTransform, in triangleTransform);
            var triPointsInBoxSpace  = simd.transform(triangleInBoxSpace, triangle.AsSimdFloat3());
            return SAT.AreOverlapping(box.halfSize, in triPointsInBoxSpace);
        }

        public static bool WithinDistance(in TriangleCollider triangle,
                                          in RigidTransform triangleTransform,
                                          in BoxCollider box,
                                          in RigidTransform boxTransform,
                                          float maxDistance)
        {
            var triPoints = triangle.AsSimdFloat3();
            if (PointRayTriangle.TryGetDegenerateSegmentAndFeatureCodes(in triPoints, out var segment, out _))
                return CapsuleBox.WithinDistance(in box, in boxTransform, in segment, in triangleTransform, maxDistance);

            var shiftedBoxTransform  = boxTransform;
            shiftedBoxTransform.pos += math.rotate(boxTransform.rot, box.center);
            var triangleInBoxSpace   = math.InverseTransformFast(in shiftedBoxTransform, in triangleTransform);
            var triPointsInBoxSpace  = simd.transform(triangleInBoxSpace, triPoints);

            var sat = SAT.TestAllAxes(box.halfSize, in triPointsInBoxSpace);
            sat.LargestAxisAndIndex(out float separation, out int separationAxisIndex);
            if (separation > maxDistance)
                return false;
            if (separation >= 0f)
                return BoxTriangleDistanceSeparated(box.halfSize, triPointsInBoxSpace, maxDistance, out _, true);

            var separationAxis = SAT.GetSeparationAxis(separationAxisIndex, box.halfSize, in triPointsInBoxSpace);
            var triShift       = -separation * separationAxis;
            BoxTriangleDistanceSeparated(box.halfSize, triPointsInBoxSpace + triShift, float.MaxValue, out var localResult, true);
            return localResult.distance + separation <= maxDistance;
        }

        public static bool DistanceBetween(in TriangleCollider triangle,
                                           in RigidTransform triangleTransform,
                                           in BoxCollider box,
                                           in RigidTransform boxTransform,
                                           float maxDistance,
                                           out ColliderDistanceResult result)
        {
            var triPoints = triangle.AsSimdFloat3();
            if (PointRayTriangle.TryGetDegenerateSegmentAndFeatureCodes(in triPoints, out var segment, out var segmentToTriangleFeatureCodes))
            {
                bool segmentHit     = CapsuleBox.DistanceBetween(in box, in boxTransform, in segment, in triangleTransform, maxDistance, out result);
                result              = result.ToFlipped();
                result.featureCodeA = (ushort)segmentToTriangleFeatureCodes[math.min(result.featureCodeA, 2)];
                return segmentHit;
            }

            var shiftedBoxTransform  = boxTransform;
            shiftedBoxTransform.pos += math.rotate(boxTransform.rot, box.center);
            var triangleInBoxSpace   = math.InverseTransformFast(in shiftedBoxTransform, in triangleTransform);
            var triPointsInBoxSpace  = simd.transform(triangleInBoxSpace, triangle.AsSimdFloat3());

            var sat = SAT.TestAllAxes(box.halfSize, triPointsInBoxSpace);
            sat.LargestAxisAndIndex(out float separation, out int separationAxisIndex);
            if (separation > maxDistance)
            {
                result = default;
                return false;
            }
            ColliderDistanceResultInternal localResult;
            if (separation >= 0f)
            {
                bool hit = BoxTriangleDistanceSeparated(box.halfSize, triPointsInBoxSpace, maxDistance, out localResult);
                if (!hit)
                {
                    result = default;
                    return false;
                }
            }
            else
            {
                var separationAxis = SAT.GetSeparationAxis(separationAxisIndex, box.halfSize, in triPointsInBoxSpace);
                var triShift       = -separation * separationAxis;
                BoxTriangleDistanceSeparated(box.halfSize, triPointsInBoxSpace + triShift, float.MaxValue, out localResult);
                localResult.hitpointA -= triShift;
                localResult.distance  += separation;
            }
            // The csoOutwardDirection is only used to pick the face normal, which is only relevant when a box corner is closest to the triangle face.
            // And it is only used for a dot product to check the sign. The box corner normal and the triangle face normal aligned with it cannot diverge
            // by more than 45 degrees on each axis (54.7 total), and therefore we can use that as the csoOutwardDirection.
            float3 cornerNormalInTriSpace  = math.InverseRotateFast(triangleInBoxSpace.rot, -localResult.normalB);
            float3 triNormalInTriSpace     = PointRayTriangle.TriangleNormalFromFeatureCode(localResult.featureCodeA, in triPoints, cornerNormalInTriSpace);
            localResult.normalA            = math.rotate(triangleInBoxSpace, triNormalInTriSpace);
            localResult.hitpointA         += box.center;
            localResult.hitpointB         += box.center;
            result                         = InternalQueryTypeUtilities.BinAResultToWorld(in localResult, boxTransform);
            return localResult.distance <= maxDistance;
        }

        public static bool ColliderCast(in BoxCollider boxToCast,
                                        in RigidTransform castStart,
                                        float3 castEnd,
                                        in TriangleCollider targetTriangle,
                                        in RigidTransform targetTriangleTransform,
                                        out ColliderCastResult result)
        {
            var shiftedBoxTransform  = castStart;
            shiftedBoxTransform.pos += math.rotate(castStart.rot, boxToCast.center);
            var triangleInBoxSpace   = math.InverseTransformFast(in shiftedBoxTransform, in targetTriangleTransform);
            var triPointsInBoxSpace  = simd.transform(triangleInBoxSpace, targetTriangle.AsSimdFloat3());
            var castDisplacement     = castEnd - castStart.pos;
            // The box moving by castDisplacement is the triangle moving the opposite way in the box's space.
            var triCastDisplacement = -math.InverseRotateFast(castStart.rot, castDisplacement);

            if (!SAT.CastAllAxes(boxToCast.halfSize, in triPointsInBoxSpace, triCastDisplacement, out float fraction))
            {
                result = default;
                return false;
            }

            var casterHitTransform  = castStart;
            casterHitTransform.pos += castDisplacement * fraction;
            DistanceBetween(in targetTriangle, in targetTriangleTransform, in boxToCast, in casterHitTransform, float.MaxValue, out var distanceResult);

            result = new ColliderCastResult
            {
                distance                 = fraction * math.length(castDisplacement),
                hitpoint                 = distanceResult.hitpointB,
                normalOnCaster           = distanceResult.normalB,
                normalOnTarget           = distanceResult.normalA,
                subColliderIndexOnCaster = 0,
                subColliderIndexOnTarget = 0
            };
            return true;
        }

        public static bool ColliderCast(in TriangleCollider triangleToCast,
                                        in RigidTransform castStart,
                                        float3 castEnd,
                                        in BoxCollider targetBox,
                                        in RigidTransform targetBoxTransform,
                                        out ColliderCastResult result)
        {
            var shiftedBoxTransform  = targetBoxTransform;
            shiftedBoxTransform.pos += math.rotate(targetBoxTransform.rot, targetBox.center);
            var triangleInBoxSpace   = math.InverseTransformFast(in shiftedBoxTransform, in castStart);
            var triPointsInBoxSpace  = simd.transform(triangleInBoxSpace, triangleToCast.AsSimdFloat3());
            var castDisplacement     = castEnd - castStart.pos;
            var triCastDisplacement  = math.InverseRotateFast(shiftedBoxTransform.rot, castDisplacement);

            if (!SAT.CastAllAxes(targetBox.halfSize, in triPointsInBoxSpace, triCastDisplacement, out float fraction))
            {
                result = default;
                return false;
            }

            var casterHitTransform  = castStart;
            casterHitTransform.pos += castDisplacement * fraction;
            DistanceBetween(in triangleToCast, in casterHitTransform, in targetBox, in targetBoxTransform, float.MaxValue, out var distanceResult);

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

        public static UnitySim.ContactsBetweenResult UnityContactsBetween(in TriangleCollider triangle,
                                                                          in RigidTransform triangleTransform,
                                                                          in BoxCollider box,
                                                                          in RigidTransform boxTransform,
                                                                          in ColliderDistanceResult distanceResult)
        {
            UnitySim.ContactsBetweenResult result = default;

            var aInBTransform = math.mul(math.inverse(boxTransform), triangleTransform);
            var triangleInB   =
                new TriangleCollider(math.transform(aInBTransform, triangle.pointA), math.transform(aInBTransform, triangle.pointB),
                                     math.transform(aInBTransform, triangle.pointC));

            // Unity Physics prefers to use the SAT axes for the contact normal if it can.
            // We attempt to recover the best SAT axis here.
            var featureTypes  = (distanceResult.featureCodeA >> 12) & 0x0c;
            featureTypes     |= distanceResult.featureCodeB >> 14;
            float3 aContactNormalInBSpace;
            bool   usesContactDir = false;
            switch (featureTypes)
            {
                case 0:  // A point and B point
                case 1:  // A point and B edge
                case 4:  // A edge and B point
                {
                    // In the case of a point and an edge, I believe only one of three things will happen:
                    // 1) The SAT axis is between two edges, and the planes won't project onto each other at all.
                    // 2) The SAT axis will be a face axis, in which the closest point will be clipped off.
                    // 3) The SAT axis is identical to the direction between the closest points.
                    //
                    // The first two options in Unity Physics will trigger the FaceFace() method to fail.
                    // The failure will result in Unity completely nuking its in-progress manifold and using
                    // the general-purpose algorithm that relies on GJK, which uses a contact normal based on
                    // the axis between the closest points. The last option is effectively the same result.
                    aContactNormalInBSpace =
                        math.normalizesafe((distanceResult.hitpointB - distanceResult.hitpointA) * math.select(1f, -1f, distanceResult.distance < 0f), float3.zero);
                    // Yes, normalizesafe has produced "valid" normals on floating point errors before. The result can get pretty noisy, so the tolerance is high.
                    aContactNormalInBSpace = math.select(aContactNormalInBSpace, float3.zero, math.abs(distanceResult.distance) < 1e-3f);
                    if (aContactNormalInBSpace.Equals(float3.zero))
                    {
                        aContactNormalInBSpace = math.normalize(distanceResult.normalA - distanceResult.normalB);
                    }
                    aContactNormalInBSpace = math.InverseRotateFast(boxTransform.rot, aContactNormalInBSpace);
                    usesContactDir         = true;
                    break;
                }
                case 5:  // A edge and B edge
                {
                    var edgeDirectionIndexA = (distanceResult.featureCodeA) & 0xff;
                    var edgeDirectionA      = edgeDirectionIndexA switch
                    {
                        0 => math.normalize(triangleInB.pointB - triangleInB.pointA),
                        1 => math.normalize(triangleInB.pointC - triangleInB.pointB),
                        2 => math.normalize(triangleInB.pointA - triangleInB.pointC),
                        _ => default
                    };
                    var edgeDirectionIndexB = (distanceResult.featureCodeB >> 2) & 0xff;
                    var edgeDirectionB      = edgeDirectionIndexB switch
                    {
                        0 => new float3(1f, 0f, 0f),
                        1 => new float3(0f, 1f, 0f),
                        2 => new float3(0f, 0f, 1f),
                        _ => default
                    };
                    aContactNormalInBSpace = math.normalize(math.cross(edgeDirectionA, edgeDirectionB));
                    aContactNormalInBSpace = math.select(aContactNormalInBSpace,
                                                         -aContactNormalInBSpace,
                                                         math.dot(math.rotate(boxTransform.rot, aContactNormalInBSpace), distanceResult.normalB) > 0f);
                    break;
                }
                case 2:  // A point and B face
                case 6:  // A edge and B face
                case 10:  // A face and B face
                {
                    // For A edge and face, this can only happen due to some bizarre precision issues.
                    // But we'll handle it anyways by just using the face normal of B.
                    var faceIndex          = distanceResult.featureCodeB & 0xff;
                    aContactNormalInBSpace = faceIndex switch
                    {
                        0 => new float3(1f, 0f, 0f),
                        1 => new float3(0f, 1f, 0f),
                        2 => new float3(0f, 0f, 1f),
                        3 => new float3(-1f, 0f, 0f),
                        4 => new float3(0f, -1f, 0f),
                        5 => new float3(0f, 0f, -1f),
                        _ => default
                    };
                    aContactNormalInBSpace = -aContactNormalInBSpace;
                    break;
                }
                case 8:  // A face and B point
                case 9:  // A face and B edge
                {
                    // For B edge, this can only happen due to some bizarre precision issues.
                    // But we'll handle it anyways by just using the face normal of A.
                    aContactNormalInBSpace = math.normalize(math.cross(triangleInB.pointB - triangleInB.pointA, triangleInB.pointC - triangleInB.pointA));
                    aContactNormalInBSpace = math.select(aContactNormalInBSpace,
                                                         -aContactNormalInBSpace,
                                                         math.dot(math.rotate(boxTransform.rot, aContactNormalInBSpace), distanceResult.normalA) < 0f);
                    break;
                }
                default:
                    aContactNormalInBSpace = default;
                    break;
            }

            for (int iteration = math.select(0, 1, usesContactDir); iteration < 2; iteration++)
            {
                result.contactNormal = math.rotate(boxTransform, -aContactNormalInBSpace);

                var bLocalContactNormal = -aContactNormalInBSpace;
                PointRayTriangle.BestFacePlanesAndVertices(in triangleInB,
                                                           aContactNormalInBSpace,
                                                           out var aEdgePlaneNormals,
                                                           out var aEdgePlaneDistances,
                                                           out var aPlane,
                                                           out var aVertices);
                PointRayBox.BestFacePlanesAndVertices(in box, bLocalContactNormal, out var bEdgePlaneNormals, out var bEdgePlaneDistances, out var bPlane, out var bVertices);
                bool needsClosestPoint                 = true;
                var  distanceScalarAlongContactNormalB = math.rcp(math.dot(-aContactNormalInBSpace, bPlane.normal));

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
                        result.Add(math.transform(boxTransform, clippedSegmentA + aContactNormalInBSpace * aDistance), aDistance);
                        needsClosestPoint &= aDistance > distanceResult.distance + 1e-4f;
                        if (fractionB < 1f)  // Avoid duplication when vertex is not clipped
                        {
                            var clippedSegmentB = rayStart + fractionB * rayDisplacement;
                            var bDistance       = mathex.SignedDistance(bPlane, clippedSegmentB) * distanceScalarAlongContactNormalB;
                            result.Add(math.transform(boxTransform, clippedSegmentB + aContactNormalInBSpace * bDistance), bDistance);
                            needsClosestPoint &= bDistance > distanceResult.distance + 1e-4f;
                        }
                    }
                    aVertices = aVertices.bcaa;
                }

                // Project vertices of B onto the face of A
                if (math.abs(math.dot(aPlane.normal, aContactNormalInBSpace)) > 0.05f)
                {
                    var distanceScalarAlongContactNormalA = math.rcp(math.dot(aContactNormalInBSpace, aPlane.normal));
                    for (int i = 0; i < 4; i++)
                    {
                        var vertex = bVertices[i];
                        if (math.all(simd.dot(aEdgePlaneNormals, vertex) < aEdgePlaneDistances))
                        {
                            var distance = mathex.SignedDistance(aPlane, vertex) * distanceScalarAlongContactNormalA;
                            result.Add(math.transform(boxTransform, vertex), distance);
                            needsClosestPoint &= distance > distanceResult.distance + 1e-4f;
                        }
                    }
                }

                if (!needsClosestPoint)
                {
                    return result;
                }
                else if (iteration == 0)
                {
                    // We missed using the SAT axis. Unity falls back to a more generalized algorithm,
                    // but it effectively simplifies to the same loop except using a contact normal based
                    // on the axis of the closest points.
                    aContactNormalInBSpace =
                        math.normalizesafe((distanceResult.hitpointB - distanceResult.hitpointA) * math.select(1f, -1f, distanceResult.distance < 0f), float3.zero);
                    if (aContactNormalInBSpace.Equals(float3.zero))
                    {
                        aContactNormalInBSpace = math.normalize(distanceResult.normalA - distanceResult.normalB);
                    }
                    aContactNormalInBSpace = math.select(aContactNormalInBSpace, -aContactNormalInBSpace, math.dot(aContactNormalInBSpace, distanceResult.normalB) > 0f);
                    aContactNormalInBSpace = math.InverseRotateFast(boxTransform.rot, aContactNormalInBSpace);
                    result                 = default;
                }
            }

            result.Add(distanceResult.hitpointB, distanceResult.distance);
            return result;
        }

        static class SAT
        {
            public unsafe struct SatResult
            {
                fixed float axes[16];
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
                    float4 d           = new float4(axes[12], axes[13], axes[14], axes[15]);
                    int4   ai          = new int4(0, 1, 2, 3);
                    int4   bi          = new int4(4, 5, 6, 7);
                    int4   ci          = new int4(8, 9, 10, 11);
                    int4   di          = new int4(12, 13, 14, 15);
                    bool4  bBeatsA     = b > a;
                    float4 bestAB      = math.select(a, b, bBeatsA);
                    int4   bestIndexAB = math.select(ai, bi, bBeatsA);
                    bool4  dBeatsC     = d > c;
                    float4 bestCD      = math.select(c, d, dBeatsC);
                    int4   bestIndexCD = math.select(ci, di, dBeatsC);
                    bool4  cdBeatsAb   = bestCD > bestAB;
                    float4 best4       = math.select(bestAB, bestCD, cdBeatsAb);
                    int4   bestIndex4  = math.select(bestIndexAB, bestIndexCD, cdBeatsAb);
                    separation         = math.cmax(best4);
                    index              = bestIndex4[math.tzcnt(math.bitmask(separation == best4))];
                }
            }

            public static SatResult TestAllAxes(float3 halfSize, in simdFloat3 triPoints)
            {
                static void Assign(ref SatResult result, int offset, float4 axes)
                {
                    result[offset]     = axes.x;
                    result[offset + 1] = axes.y;
                    result[offset + 2] = axes.z;
                    result[offset + 3] = axes.w;
                }
                static float4 ScaleValidate(float4 satResult, float4 axesLengthSq)
                {
                    bool4 valid  = axesLengthSq > PointRaySphere.kUnmeasurableLengthSqThreshold;
                    satResult   *= math.rsqrt(axesLengthSq);
                    return math.select(float.MinValue, satResult, valid);
                }
                static float4 EdgeEdgeAxisLengthSq(float4 triEdgeFirstComponent, float4 triEdgeSecondComponent)
                {
                    return triEdgeFirstComponent * triEdgeFirstComponent + triEdgeSecondComponent * triEdgeSecondComponent;
                }

                simdFloat3 triEdges  = triPoints.bcab - triPoints;
                float3     triNormal = PointRayTriangle.PlaneUnnormalHighPrecisionFromPoints(in triPoints);
                SatResult  result    = default;
                Assign(ref result, 0,  ScaleValidate(SatFaces(halfSize, in triPoints, triNormal), new float4(1f, 1f, 1f, math.lengthsq(triNormal))));
                // cross(x, edge) = (0, -edge.z, edge.y), cross(y, edge) = (edge.z, 0, -edge.x), cross(z, edge) = (-edge.y, edge.x, 0).
                Assign(ref result, 4,  ScaleValidate(SatEdges(-triEdges.z, triEdges.y, triPoints.y, triPoints.z, halfSize.yz), EdgeEdgeAxisLengthSq(triEdges.y, triEdges.z)));
                Assign(ref result, 8,  ScaleValidate(SatEdges(triEdges.z, -triEdges.x, triPoints.x, triPoints.z, halfSize.xz), EdgeEdgeAxisLengthSq(triEdges.x, triEdges.z)));
                Assign(ref result, 12, ScaleValidate(SatEdges(-triEdges.y, triEdges.x, triPoints.x, triPoints.y, halfSize.xy), EdgeEdgeAxisLengthSq(triEdges.x, triEdges.y)));
                return result;
            }

            public static bool AreOverlapping(float3 halfSize, in simdFloat3 triPoints)
            {
                simdFloat3 triEdges  = triPoints.bcab - triPoints;
                float3     triNormal = PointRayTriangle.PlaneUnnormalHighPrecisionFromPoints(in triPoints);
                if (math.any(SatFaces(halfSize, in triPoints, triNormal) > 0f))
                    return false;
                if (math.any(SatEdges(-triEdges.z, triEdges.y, triPoints.y, triPoints.z, halfSize.yz) > 0f))
                    return false;
                if (math.any(SatEdges(triEdges.z, -triEdges.x, triPoints.x, triPoints.z, halfSize.xz) > 0f))
                    return false;
                return !math.any(SatEdges(-triEdges.y, triEdges.x, triPoints.x, triPoints.y, halfSize.xy) > 0f);
            }

            public static float3 GetSeparationAxis(int axisIndex, float3 halfSize, in simdFloat3 triPoints)
            {
                if (axisIndex < 3)
                {
                    float3 faceAxis = math.select(0f, 1f, axisIndex == new int3(0, 1, 2));
                    float4 dots     = axisIndex switch
                    {
                        0 => triPoints.x,
                        1 => triPoints.y,
                        2 => triPoints.z,
                        _ => default
                    };
                    float dotsMin   = math.cmin(dots);
                    float dotsMax   = math.cmax(dots);
                    float boxRadius = halfSize[axisIndex];
                    return math.select(-faceAxis, faceAxis, dotsMin - boxRadius >= -boxRadius - dotsMax);
                }
                else
                {
                    float3 axis;
                    if (axisIndex == 3)
                        axis = PointRayTriangle.PlaneUnnormalHighPrecisionFromPoints(in triPoints);
                    else
                    {
                        int    boxAxisIndex = axisIndex / 4 - 1;
                        int    triAxisIndex = axisIndex % 4;  // Assume this cannot be 3 as a tie between 0 and 3 goes to 0.
                        float3 boxAxis      = math.select(0f, 1f, boxAxisIndex == new int3(0, 1, 2));
                        float3 triEdge      = triPoints[triAxisIndex + 1] - triPoints[triAxisIndex];
                        axis                = math.cross(boxAxis, triEdge);
                    }
                    float4 dots      = simd.dot(axis, triPoints);
                    float  dotsMin   = math.cmin(dots);
                    float  dotsMax   = math.cmax(dots);
                    float  boxRadius = math.dot(math.abs(axis), halfSize);
                    axis             = math.normalize(axis);
                    return math.select(-axis, axis, dotsMin - boxRadius >= -boxRadius - dotsMax);
                }
            }

            static float4 SatFaces(float3 halfSize, in simdFloat3 triPoints, float3 triNormal)
            {
                // Each column is a dot product with one of the 4 face axes and all three points, with w duplicating x.
                // We then transpose that so that each column contains all 4 axes dot products with one of the triangle vertices
                // which we can min and max trivially.
                // Todo: Is the following better?
                //float4x3 dotsAxesRowTriColumns = math.transpose(new float3x4(triPoints.x.xyz, triPoints.y.xyz, triPoints.z.xyz, simd.dot(triPoints, triNormal).xyz));
                float4x4 dotsAxesRowTriColumns = math.transpose(new float4x4(triPoints.x, triPoints.y, triPoints.z, simd.dot(triPoints, triNormal)));
                float4   minDot                = math.min(dotsAxesRowTriColumns.c0, math.min(dotsAxesRowTriColumns.c1, dotsAxesRowTriColumns.c2));
                float4   maxDot                = math.max(dotsAxesRowTriColumns.c0, math.max(dotsAxesRowTriColumns.c1, dotsAxesRowTriColumns.c2));
                float4   boxRadius             = new float4(halfSize, math.dot(math.abs(triNormal), halfSize));
                return math.max(minDot - boxRadius, -boxRadius - maxDot);
            }

            // Takes in parameters that exclude the box edge axis, since that's just a bunch of zeros.
            static float4 SatEdges(float4 firstCrossComponent,
                                   float4 secondCrossComponent,
                                   float4 firstTriPointsComponent,
                                   float4 secondTriPointsComponent,
                                   float2 halfSizeComponents)
            {
                // While technically we only need the dot product of the triangle edge and the dot product of the excluded vertex since the edge is perpendicular to the axis,
                // rounding can differ between the two edge endpoints, so we take the dot product for all 3 vertices.
                float4 pointADot = firstCrossComponent * firstTriPointsComponent.x + secondCrossComponent * secondTriPointsComponent.x;
                float4 pointBDot = firstCrossComponent * firstTriPointsComponent.y + secondCrossComponent * secondTriPointsComponent.y;
                float4 pointCDot = firstCrossComponent * firstTriPointsComponent.z + secondCrossComponent * secondTriPointsComponent.z;
                float4 minDot    = math.min(pointADot, math.min(pointBDot, pointCDot));
                float4 maxDot    = math.max(pointADot, math.max(pointBDot, pointCDot));
                float4 boxRadius = math.abs(firstCrossComponent) * halfSizeComponents.x + math.abs(secondCrossComponent) * halfSizeComponents.y;
                return math.max(minDot - boxRadius, -boxRadius - maxDot);
            }

            // The concept here is similar to BoxBox casted SAT where we solve for the point in which at least one axis is 0 and no axis is positive.
            public static bool CastAllAxes(float3 halfSize, in simdFloat3 triPoints, float3 castDisplacement, out float fraction)
            {
                simdFloat3 triEdges  = triPoints.bcab - triPoints;
                float3     triNormal = PointRayTriangle.PlaneUnnormalHighPrecisionFromPoints(in triPoints);
                SatCastFaces(halfSize, in triPoints, triNormal, castDisplacement, out var minFractionFaces, out var maxFractionFaces);
                SatCastEdges(-triEdges.z, triEdges.y,  triPoints.y, triPoints.z, halfSize.yz, castDisplacement.yz, out var minFractionX, out var maxFractionX);
                SatCastEdges(triEdges.z,  -triEdges.x, triPoints.x, triPoints.z, halfSize.xz, castDisplacement.xz, out var minFractionY, out var maxFractionY);
                SatCastEdges(-triEdges.y, triEdges.x,  triPoints.x, triPoints.y, halfSize.xy, castDisplacement.xy, out var minFractionZ, out var maxFractionZ);
                float min = math.cmax(math.max(math.max(minFractionFaces, minFractionX), math.max(minFractionY, minFractionZ)));
                float max = math.cmin(math.min(math.min(maxFractionFaces, maxFractionX), math.min(maxFractionY, maxFractionZ)));
                fraction  = min;
                return min > 0f && min <= math.min(max, 1f);
            }

            static void GetCastInterval(float4 castProjections, float4 triMinProjected, float4 triMaxProjected, float4 boxRadius, out float4 minFraction, out float4 maxFraction)
            {
                float4 triMaxToMinusRadius = (-boxRadius - triMaxProjected) / castProjections;
                float4 triMinToPlusRadius  = (boxRadius - triMinProjected) / castProjections;
                bool4  castOrthogonal      = castProjections == 0f;
                float4 orthogonalFraction  = math.select(float.MaxValue, float.MinValue, (triMinProjected <= boxRadius) & (triMaxProjected >= -boxRadius));
                minFraction                = math.select(math.min(triMaxToMinusRadius, triMinToPlusRadius), orthogonalFraction, castOrthogonal);
                maxFraction                = math.select(math.max(triMaxToMinusRadius, triMinToPlusRadius), -orthogonalFraction, castOrthogonal);
            }

            static void SatCastFaces(float3 halfSize, in simdFloat3 triPoints, float3 triNormal, float3 castDisplacement, out float4 minFraction, out float4 maxFraction)
            {
                float4x4 dotsAxesRowTriColumns = math.transpose(new float4x4(triPoints.x, triPoints.y, triPoints.z, simd.dot(triPoints, triNormal)));
                float4   minDot                = math.min(dotsAxesRowTriColumns.c0, math.min(dotsAxesRowTriColumns.c1, dotsAxesRowTriColumns.c2));
                float4   maxDot                = math.max(dotsAxesRowTriColumns.c0, math.max(dotsAxesRowTriColumns.c1, dotsAxesRowTriColumns.c2));
                float4   boxRadius             = new float4(halfSize, math.dot(math.abs(triNormal), halfSize));
                float4   castProjection        = new float4(castDisplacement, math.dot(triNormal, castDisplacement));
                GetCastInterval(castProjection, minDot, maxDot, boxRadius, out minFraction, out maxFraction);
            }

            static void SatCastEdges(float4 firstCrossComponent,
                                     float4 secondCrossComponent,
                                     float4 firstTriPointsComponent,
                                     float4 secondTriPointsComponent,
                                     float2 halfSizeComponents,
                                     float2 castDisplacementComponents,
                                     out float4 minFraction,
                                     out float4 maxFraction)
            {
                float4 pointADot      = firstCrossComponent * firstTriPointsComponent.x + secondCrossComponent * secondTriPointsComponent.x;
                float4 pointBDot      = firstCrossComponent * firstTriPointsComponent.y + secondCrossComponent * secondTriPointsComponent.y;
                float4 pointCDot      = firstCrossComponent * firstTriPointsComponent.z + secondCrossComponent * secondTriPointsComponent.z;
                float4 minDot         = math.min(pointADot, math.min(pointBDot, pointCDot));
                float4 maxDot         = math.max(pointADot, math.max(pointBDot, pointCDot));
                float4 boxRadius      = math.abs(firstCrossComponent) * halfSizeComponents.x + math.abs(secondCrossComponent) * halfSizeComponents.y;
                float4 castProjection = firstCrossComponent * castDisplacementComponents.x + secondCrossComponent * castDisplacementComponents.y;
                GetCastInterval(castProjection, minDot, maxDot, boxRadius, out minFraction, out maxFraction);
            }
        }

        public static bool BoxTriangleDistanceSeparated(float3 halfSize,
                                                        simdFloat3 triPoints,
                                                        float maxDistance,
                                                        out ColliderDistanceResultInternal result,
                                                        bool distanceOnly = false)
        {
            // Swizzled rearranges the components so that z is the box axis
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            static void EdgeEdgeDistanceSqs(float4 crossX,
                                            float4 crossY,
                                            simdFloat3 triPointsSwizzled,
                                            simdFloat3 triEdgesSwizzled,
                                            float3 halfSizeSwizzled,
                                            out float4 supportDistanceSqs,
                                            out float4 altDistanceSqs,
                                            out bool absoluteClosestFound)
            {
                // The cross axis needs to point from the box center to the triangle edge
                float4 triEdgeStartDot = crossX * triPointsSwizzled.x + crossY * triPointsSwizzled.y;
                crossX                 = math.chgsign0Positive(crossX, triEdgeStartDot);
                crossY                 = math.chgsign0Positive(crossY, triEdgeStartDot);
                // Note: This is also the triangle edge lengthSq excluding the axis direction (because two triEdge components are passed into crossX and crossY).
                float4 crossAxisLengthSq = crossX * crossX + crossY * crossY;

                float4 supportCentersX = math.chgsign0Positive(halfSizeSwizzled.x, crossX);
                float4 supportCentersY = math.chgsign0Positive(halfSizeSwizzled.y, crossY);
                bool4  flipX           = math.abs(crossX) <= math.abs(crossY);
                float4 altCentersX     = math.select(supportCentersX, -supportCentersX, flipX);
                float4 altCentersY     = math.select(supportCentersY, -supportCentersY, !flipX);

                float4 DistanceSqs(float4 boxEdgeCenterX, float4 boxEdgeCenterY, out bool4 notEndpoints, out float4 separation)
                {
                    float4 boxCenterToTriEdgeStartX = triPointsSwizzled.x - boxEdgeCenterX;
                    float4 boxCenterToTriEdgeStartY = triPointsSwizzled.y - boxEdgeCenterY;
                    // Project triEdgeToBoxCenter along the triEdge to get the scaled nearest point on the triEdge.
                    float4 triFractionScaled = -(boxCenterToTriEdgeStartX * triEdgesSwizzled.x + boxCenterToTriEdgeStartY * triEdgesSwizzled.y);
                    // Project boxCenterToTriEdge along the separation axis to get the separation.
                    separation = crossX * boxCenterToTriEdgeStartX + crossY * boxCenterToTriEdgeStartY;
                    // The Z of the closest triangle point is the Z on the box edge.
                    float4 distanceAlongBoxScaled = triPointsSwizzled.z * crossAxisLengthSq + triEdgesSwizzled.z * triFractionScaled;
                    bool4  notDegenerate          = crossAxisLengthSq > PointRaySphere.kUnmeasurableLengthSqThreshold;
                    bool4  insideBoxEdge          = math.abs(distanceAlongBoxScaled) < halfSizeSwizzled.z * crossAxisLengthSq;
                    bool4  insideTriEdge          = (triFractionScaled > 0f) & (triFractionScaled < crossAxisLengthSq);
                    notEndpoints                  = notDegenerate & insideBoxEdge & insideTriEdge;
                    return math.select(float.MaxValue, separation * separation / crossAxisLengthSq, notEndpoints);
                }
                supportDistanceSqs = DistanceSqs(supportCentersX, supportCentersY, out bool4 notEndpoints, out float4 separation);
                altDistanceSqs     = DistanceSqs(altCentersX, altCentersY, out _, out _);

                // A triangle's edge is only closest if the non-edge vertex is not closer along the separation axis
                float4 triEdgeStartToNonEdgePointX = -triEdgesSwizzled.x.zxyz;
                float4 triEdgeStartToNonEdgePointY = -triEdgesSwizzled.y.zxyz;
                float4 nonEdgeProjection           = crossX * triEdgeStartToNonEdgePointX + crossY * triEdgeStartToNonEdgePointY;
                absoluteClosestFound               = math.any((notEndpoints & (separation > 0f) & (nonEdgeProjection >= 0f)).xyz);
            }
            simdFloat3 triEdges = triPoints.bcab - triPoints;
            EdgeEdgeDistanceSqs(-triEdges.z,
                                triEdges.y,
                                triPoints.yzx,
                                triEdges.yzx,
                                halfSize.yzx,
                                out float4 edgeEdgeXDistSq,
                                out float4 edgeEdgeXAltDistSq,
                                out bool absoluteClosestFoundX);
            EdgeEdgeDistanceSqs(triEdges.z,
                                -triEdges.x,
                                triPoints.xzy,
                                triEdges.xzy,
                                halfSize.xzy,
                                out float4 edgeEdgeYDistSq,
                                out float4 edgeEdgeYAltDistSq,
                                out bool absoluteClosestFoundY);
            EdgeEdgeDistanceSqs(-triEdges.y,
                                triEdges.x,
                                triPoints,
                                triEdges,
                                halfSize,
                                out float4 edgeEdgeZDistSq,
                                out float4 edgeEdgeZAltDistSq,
                                out bool absoluteClosestFoundZ);

            // Reduce edges
            bool4  altXWins    = edgeEdgeXAltDistSq < edgeEdgeXDistSq;
            float4 bestXDistSq = math.select(edgeEdgeXDistSq, edgeEdgeXAltDistSq, altXWins);
            bool4  altYWins    = edgeEdgeYAltDistSq < edgeEdgeYDistSq;
            float4 bestYDistSq = math.select(edgeEdgeYDistSq, edgeEdgeYAltDistSq, altYWins);
            bool4  altZWins    = edgeEdgeZAltDistSq < edgeEdgeZDistSq;
            float4 bestZDistSq = math.select(edgeEdgeZDistSq, edgeEdgeZAltDistSq, altZWins);

            bool4  yBeatsX         = bestYDistSq < bestXDistSq;
            float4 edgesBestDistSq = math.select(bestXDistSq, bestYDistSq, yBeatsX);
            int4   edgesBestCodes  = math.select(int4.zero, 4, yBeatsX);
            bool4  altIsBest       = math.select(altXWins, altYWins, yBeatsX);
            bool4  zWins           = bestZDistSq < edgesBestDistSq;
            edgesBestDistSq = math.select(edgesBestDistSq, bestZDistSq, zWins);
            edgesBestCodes  = math.select(edgesBestCodes, 8, zWins);
            altIsBest       = math.select(altIsBest, altZWins, zWins);
            edgesBestCodes += new int4(0, 1, 2, 3);

            float bestEdgeDistSq             = math.cmin(edgesBestDistSq);
            bool  absoluteClosestFoundIsEdge = absoluteClosestFoundX | absoluteClosestFoundY | absoluteClosestFoundZ;

            // Vertices against opposing shapes unless we know we have found the edge already.
            float      bestVertexDistSq        = float.MaxValue;
            float4     verticesBestDistSq      = float.MaxValue;
            simdFloat3 verticesClosestBox      = default;
            simdFloat3 verticesClosestTriangle = default;
            int4       verticesTriFeatureCode  = default;
            if (!absoluteClosestFoundIsEdge)
            {
                simdFloat3 clampedTriPoints = simd.clamp(triPoints, -halfSize, halfSize);
                float4     triDistanceSqs   = simd.distancesq(triPoints, clampedTriPoints);

                simdFloat3 boxVertices = new simdFloat3(halfSize);
                boxVertices.x = math.chgsign(boxVertices.x, new float4(1f, -1f, 1f, -1f));
                boxVertices.y = math.chgsign(boxVertices.y, new float4(1f, 1f, -1f, -1f));
                float4 box03DistanceSqs = PointRayTriangle.Points4TriangleDistanceSqNonDenegerate(in boxVertices,
                                                                                                  in triPoints,
                                                                                                  out simdFloat3 triHitpoints03,
                                                                                                  out int4 featureCodes03);
                boxVertices.z = -boxVertices.z;
                float4 box47DistanceSqs = PointRayTriangle.Points4TriangleDistanceSqNonDenegerate(in boxVertices,
                                                                                                  in triPoints,
                                                                                                  out simdFloat3 triHitpoints47,
                                                                                                  out int4 featureCodes47);
                bool4 box47Wins = box47DistanceSqs < box03DistanceSqs;
                verticesBestDistSq      = math.select(box03DistanceSqs, box47DistanceSqs, box47Wins);
                verticesClosestBox      = boxVertices;
                verticesClosestBox.z    = math.select(-verticesClosestBox.z, verticesClosestBox.z, box47Wins);
                verticesClosestTriangle = simd.select(triHitpoints03, triHitpoints47, box47Wins);
                verticesTriFeatureCode  = math.select(featureCodes03, featureCodes47, box47Wins);
                bool4 triPointWins = triDistanceSqs <= verticesBestDistSq;
                verticesBestDistSq      = math.select(verticesBestDistSq, triDistanceSqs, triPointWins);
                verticesClosestBox      = simd.select(verticesClosestBox, clampedTriPoints, triPointWins);
                verticesClosestTriangle = simd.select(verticesClosestTriangle, triPoints, triPointWins);
                verticesTriFeatureCode  = math.select(verticesTriFeatureCode, new int4(0, 1, 2, 0), triPointWins);

                bestVertexDistSq = math.cmin(verticesBestDistSq);
            }

            // If we couldn't find a good result, return early. Note that the vertex path can detect penetration if its squared distance is 0, so we have to ensure it is above that.
            if (math.min(bestEdgeDistSq, bestVertexDistSq) > math.max(0, maxDistance * math.abs(maxDistance)))
            {
                result = default;
                return false;
            }

            float  distSq;
            float3 closestOnBox, closestOnTriangle;
            float3 boxNormal;
            ushort boxFeatureCode, triangleFeatureCode;
            if (bestVertexDistSq <= bestEdgeDistSq)
            {
                int bestLane = math.tzcnt(math.bitmask(bestVertexDistSq == verticesBestDistSq));
                distSq              = bestVertexDistSq;
                closestOnBox        = verticesClosestBox[bestLane];
                closestOnTriangle   = verticesClosestTriangle[bestLane];
                triangleFeatureCode = (ushort)verticesTriFeatureCode[bestLane];
                if (Hint.Unlikely(distSq == 0f))
                {
                    // Zero distance could mean that a triangle vertex was unaffected by a clamp because it was inside the box.
                    // If that's the case, we need to push it out.
                    float3 depth = halfSize - math.abs(closestOnBox);
                    if (math.all(depth > 0f))
                    {
                        int axis = math.tzcnt(math.bitmask(new bool4(depth == math.cmin(depth), false)));
                        closestOnBox[axis] = math.chgsign(halfSize[axis], closestOnBox[axis]);
                        float         d = depth[axis];
                        distSq = -d * d;
                    }
                }
                if (distanceOnly)
                {
                    result          = default;
                    result.distance = math.chgsign(math.sqrt(math.abs(distSq)), distSq);
                    return result.distance <= maxDistance;
                }
                boxFeatureCode = PointRayBox.FeatureCodeAndNormalFromCenterRelativeSurfacePoint(closestOnBox, halfSize, out boxNormal);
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

                int    bestLane     = math.tzcnt(math.bitmask(bestEdgeDistSq == edgesBestDistSq));
                int    boxAxisIndex = edgesBestCodes[bestLane] / 4;
                bool3  boxAxisMask  = boxAxisIndex == new int3(0, 1, 2);
                float3 boxAxis      = math.select(0f, 1f, boxAxisMask);
                float3 triEdgeStart = triPoints[bestLane];
                float3 triEdge      = triEdges[bestLane];
                float3 crossAxis    = math.cross(boxAxis, triEdge);
                crossAxis = math.chgsign0Positive(crossAxis, math.dot(crossAxis, triEdgeStart));
                float3 boxEdgeCenter = math.select(math.chgsign0Positive(halfSize, crossAxis), 0f, boxAxisMask);
                if (altIsBest[bestLane])
                {
                    float3 altMagnitudes = math.select(math.abs(crossAxis), float.MaxValue, boxAxisMask);
                    bool   flipX         = altMagnitudes.x <= altMagnitudes.y & altMagnitudes.x <= altMagnitudes.z;
                    bool   flipY         = !flipX & altMagnitudes.y <= altMagnitudes.z;
                    bool   flipZ         = !flipX & !flipY;
                    boxEdgeCenter = math.select(boxEdgeCenter, -boxEdgeCenter, new bool3(flipX, flipY, flipZ));
                }
                float3 boxEdgeCenterToTriEdgeStart = math.select(triEdgeStart - boxEdgeCenter, 0f, boxAxisMask);
                float3 triEdge2D                   = math.select(triEdge, 0f, boxAxisMask);
                float  triFractionScaled           = -math.dot(boxEdgeCenterToTriEdgeStart, triEdge2D);
                float  crossAxisLengthSq           = math.lengthsq(crossAxis);
                closestOnTriangle   = triEdgeStart + triEdge * (triFractionScaled / crossAxisLengthSq);
                closestOnBox        = math.select(boxEdgeCenter, closestOnTriangle, boxAxisMask);
                triangleFeatureCode = (ushort)(0x4000 + bestLane);
                boxNormal           = math.select(math.chgsign(math.SQRT2 / 2f, boxEdgeCenter), 0f, boxAxisMask);
                boxFeatureCode      = PointRayBox.FeatureCodeFromBoxNormal(boxNormal);
            }

            result = new ColliderDistanceResultInternal
            {
                hitpointA    = closestOnTriangle,
                hitpointB    = closestOnBox,
                normalA      = math.normalizesafe(math.cross(triEdges.a, triEdges.c)),  // This will be patched at the callsite.
                normalB      = boxNormal,
                distance     = math.chgsign(math.sqrt(math.abs(distSq)), distSq),
                featureCodeA = triangleFeatureCode,
                featureCodeB = boxFeatureCode
            };
            return result.distance <= maxDistance;
        }
    }
}

