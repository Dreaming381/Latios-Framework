using System;
using System.Diagnostics;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Rendering;

namespace Latios.Kinemation
{
    #region All Meshes
    /// <summary>
    /// QVVS Transforms: An optional matrix that is applied after computing the final WorldTransform.
    /// It can be used for additional squash, stretch, and shear effects on a renderer.
    ///
    /// Unity Transforms: This component is ignored.
    /// </summary>
    /// <remarks>
    /// If you remove this component from an entity which also has a PreviousPostProcessMatrix,
    /// you may also want to set PreviousPostProcessMatrix to this value via an ECB obtained
    /// from latiosWorldUnmanaged.syncPoint. Otherwise, there may be motion vector artifacts for
    /// a frame.
    /// </remarks>
    public struct PostProcessMatrix : IComponentData
    {
        public float3x4 postProcessMatrix;
    }

    /// <summary>
    /// The previous frame's PostProcessMatrix used for rendering motion vectors.
    /// </summary>
    public struct PreviousPostProcessMatrix : IComponentData
    {
        public float3x4 postProcessMatrix;
    }

    /// <summary>
    /// An offset applied to the transparency sorting position during rendering.
    /// </summary>
    public struct SortingOffset : IComponentData
    {
        public float3 offset;
    }

    /// <summary>
    /// When present on an entity with a MaterialMeshInfo that uses ranges, every mesh instance
    /// in the range will be replaced with the mesh specified directly by the MaterialMeshInfo.
    /// This allows you to render multiple materials in a single entity using a runtime-generated mesh.
    /// </summary>
    public struct OverrideMeshInRangeTag : IComponentData { }

    /// <summary>
    /// An optional component which specifies the equivalent of Renderer.rendererPriority, which dictates
    /// the rendering order within a Material/Shader RenderQueue. If not present, the value is assumed to be 0.
    /// Usage: Add/Write as needed
    /// </summary>
    /// <remarks>In Unity 6.0 HDRP, this value is only used for transparent objects and user-defined passes that request it.
    /// In Unity 6.0 URP, this is only used in user-defined passes that request it.</remarks>
    public struct RendererPriority : IComponentData
    {
        public int priority;
    }

    /// <summary></summary>
    /// An optional flag which specifies when a deformed mesh needs to be rebound
    /// Usage: Add/Enable this component whenever binding needs to occur.
    /// Binding must occur whenever the presence or value of any of the following changes:
    /// - BindSkeletonRoot
    /// - MeshDeformDataBlobReference
    /// - MeshBindingPathsBlobReference
    /// - OverrideSkinningBoneIndex
    /// An initial attempt at binding will be made when the KinemationBindingReactiveSystem
    /// first processes a mesh entity, even without this flag component.
    /// However, if the flag component is present but disabled, no binding
    /// attempt will be made.
    /// </summary>
    public struct NeedsBindingFlag : IComponentData, IEnableableComponent
    {
    }

    /// <summary>
    /// The deformable mesh's deform data to be used for skinning, blend shapes, or other operations on the GPU
    /// Usage: Typically Read Only (Add/Write for procedural meshes)
    /// After binding, if this component is removed, the mesh is assumed to be destroyed.
    /// </summary>
    public struct MeshDeformDataBlobReference : IComponentData
    {
        public BlobAssetReference<MeshDeformDataBlob> blob;
    }

    /// <summary>
    /// An additional offset to the bounds to account for vertex shader effects
    /// Usage: Add/Write to apply additional bounds inflation for a mesh
    /// that modifies vertex positions in its shader (aside from skinning)
    /// </summary>
    public struct ShaderEffectRadialBounds : IComponentData
    {
        public float radialBounds;
    }

    /// <summary>
    /// Instructs this entity to reuse deform data from another entity with the
    /// same mesh rather than perform its own deformations
    /// Usage: Add to share a deformation from another entity.
    /// This is used when an authored Deforming Mesh is decomposed into multiple
    /// RenderMesh instances with different submesh indices.
    /// Entities with this component also inherit the frustum culling status of
    /// their reference.
    /// </summary>
    public struct CopyDeformFromEntity : IComponentData
    {
        public EntityWith<MeshDeformDataBlobReference> sourceDeformedEntity;
    }
    #endregion

    #region Skinned Meshes
    /// <summary>
    /// The skeleton entity this skinned mesh should be bound to
    /// Usage: Add/Write to attach a skinned mesh to a skeleton.
    /// </summary>
    public struct BindSkeletonRoot : IComponentData
    {
        public EntityWith<SkeletonRootTag> root;
    }

    /// <summary>
    /// Authored binding paths used to help a skinned mesh find the correct bones
    /// in the skeleton to bind to
    /// Usage: Typically Read Only (Add/Write for procedural meshes)
    /// After binding, this component can be safely removed.
    /// </summary>
    public struct MeshBindingPathsBlobReference : IComponentData
    {
        public BlobAssetReference<MeshBindingPathsBlob> blob;
    }

    /// <summary>
    /// This buffer allows for manual binding of bone indices with the skeleton
    /// Usage: Add/Write to create a custom mapping from mesh bone indices to
    /// skeleton bone indices. The length of this buffer must match the length
    /// of MeshSkinningBlob.bindPoses.
    /// After binding, this buffer can be safely removed.
    /// </summary>
    public struct OverrideSkinningBoneIndex : IBufferElementData
    {
        public short boneOffset;
    }

    /// <summary>
    /// An entity that becomes the parent target for all skinned mesh entities
    /// which failed to bind to their intended skeleton target
    /// Usage: Query to get the entity where all children are failed bindings.
    /// Currently the transform system (including framework variants) will
    /// crash if a Parent has a Null entity value.
    /// For performance reasons, all bound entities have Parent and LocalToParent
    /// components added even if the bindings failed. So entities with failed
    /// bindings are parented to a singleton entity with this tag instead.
    /// </summary>
    public struct FailedBindingsRootTag : IComponentData { }

    /// <summary>
    /// When an entity is deformed via a "Deform" shader as opposed to a "VertexSkinning"
    /// shader, this tag specifies that skinning should be performed using the
    /// Dual Quaternion Skinning algorithm. The presence of this tag is evaluated every
    /// frame and does not require rebinding.
    /// Usage: Add to an entity to make it use Dual Quaternion Skinning. Remove to return
    /// to matrix skinning.
    /// </summary>
    public struct DualQuaternionSkinningDeformTag : IComponentData { }

    /// <summary>
    /// A component used to track the binding of a skinned mesh to a skeleton.
    /// Usage: ReadOnly, do not modify in any way.
    /// </summary>
    public struct SkeletonDependent : ICleanupComponentData
    {
        /// <summary>
        /// The Skeleton entity this skinned mesh is currently bound to
        /// </summary>
        public EntityWith<SkeletonRootTag> root;
        /// <summary>
        /// The binding paths that the mesh used, for ref-counting purposes
        /// </summary>
        public BlobAssetReference<MeshBindingPathsBlob> meshBindingBlob;
        /// <summary>
        /// The binding paths of the skeleton bound to, for ref-counting purposes
        /// </summary>
        public BlobAssetReference<SkeletonBindingPathsBlob> skeletonBindingBlob;
        /// <summary>
        /// The index into an internal table which defines the relationship between skeleton bones and mesh bone influences
        /// </summary>
        public int boneOffsetEntryIndex;
        /// <summary>
        /// The index of this mesh in the skeleton's DynamicBuffer<DependentSkinnedMesh>
        /// </summary>
        public int indexInDependentSkinnedMeshesBuffer;
    }
    #endregion

    #region Other Mesh Deformations
    /// <summary>
    /// A buffer of vertices for meshes that need to be procedurally deformed on the CPU.
    /// The buffer is actually triple-buffered.
    /// Usage: Prefer to use the DynamicMeshAspect instead of this component directly.
    /// </summary>
    public struct DynamicMeshVertex : IBufferElementData
    {
        public float3 position;
        public float3 normal;
        public float3 tangent;
    }

    /// <summary>
    /// The control state for a DynamicMesh. The state keeps track of the rotation of the
    /// triple buffering as well as whether anything modified the mesh.
    /// Usage: Prefer to use the DynamicMeshAspect instead of this component directly.
    /// </summary>
    public struct DynamicMeshState : IComponentData
    {
        public enum Flags : byte
        {
            RotationMask = 0x07,
            WasPreviousDirty = 0x04,
            IsDirty = 0x20,
        }

        public Flags state;

        // mask & 3 == current write set
        // mask & 4 == wasPreviousDirty
        // mask != 3
        internal static readonly int[] CurrentFromMask  = { 0, 1, 2, 0, 0, 1, 2 };
        internal static readonly int[] PreviousFromMask = { 2, 0, 1, 2, 2, 0, 1 };
        internal static readonly int[] TwoAgoFromMask   = { 2, 0, 1, 1, 1, 2, 0 };
    }

    /// <summary>
    /// Specifies the maximum distance any vertex in the dynamic mesh traveled relative to
    /// the source mesh. This value is used to compute bounds for culling. It may be sufficient
    /// to specify a constant overestimate rather than computing this value each frame.
    /// Usage: You must write to the component for dynamic mesh entities to ensure correct culling.
    /// </summary>
    public struct DynamicMeshMaxVertexDisplacement : IComponentData
    {
        public float maxDisplacement;
    }

    /// <summary>
    /// Specifies that compute shader operations (aside from uploading the DynamicMesh)
    /// should be skipped. Add this if you need to perform skinning or other built-in
    /// compute shader operations on the CPU.
    /// </summary>
    public struct DisableComputeShaderProcessingTag : IComponentData { }

    /// <summary>
    /// A buffer of weights by blend shape. This buffer is actually triple-buffered.
    /// Usage: Prefer to use the BlendShapeAspect instead of this component directly.
    /// </summary>
    public struct BlendShapeWeight : IBufferElementData
    {
        public float weight;
    }

    /// <summary>
    /// The control state for Blend Shapes. The state keeps track of the rotation of the
    /// triple buffering as well as whether anything modified the mesh.
    /// Usage: Prefer to use the BlendShapeAspect instead of this component directly.
    /// </summary>
    public struct BlendShapeState : IComponentData
    {
        public enum Flags : byte
        {
            RotationMask = 0x07,
            WasPreviousDirty = 0x04,
            IsDirty = 0x20,
        }

        public Flags state;

        // mask & 3 == current write set
        // mask & 4 == wasPreviousDirty
        // mask != 3
        internal static readonly int[] CurrentFromMask  = { 0, 1, 2, 0, 0, 1, 2 };
        internal static readonly int[] PreviousFromMask = { 2, 0, 1, 2, 2, 0, 1 };
        internal static readonly int[] TwoAgoFromMask   = { 2, 0, 1, 1, 1, 2, 0 };
    }

    #endregion

    #region Unique Meshes
    /// <summary>
    /// When present, this component specifies that this entity has a UniqueMesh.
    /// Enable this component to mark the mesh as dirty. In the editor, this component will be enabled
    /// for all entities in the chunk in which one entity had at least one UniqueMesh component or buffer
    /// modification, or experienced any kind of archetype change.
    /// </summary>
    public struct UniqueMeshConfig : IComponentData, IEnableableComponent
    {
        internal byte packed;

        /// <summary>
        /// Commands Kinemation to automatically recalculate normals. The UniqueMeshNormal buffer does not need to be present,
        /// but if it is, it will be overwritten with the result of this calculation. This operation will fail if the mesh does
        /// not contain position elements.
        /// </summary>
        internal bool calculateNormals
        {
            get => Bits.GetBit(packed, 0);
            set => Bits.SetBit(ref packed, 0, value);
        }
        /// <summary>
        /// Commands Kinemation to automatically recalculate tangents. The UniqueMeshTangent buffer does not need to be present,
        /// but if it is, it will be overwritten with the result of this calculation. This operation will fail if the mesh does
        /// not contain position and Uv0xy elements, and it will also fail if it does not contain normals and calculateNormals is false.
        /// </summary>
        internal bool calculateTangents
        {
            get => Bits.GetBit(packed, 1);
            set => Bits.SetBit(ref packed, 1, value);
        }
        /// <summary>
        /// Commands Kinemation to clear and deallocate all Unique Mesh dynamic buffers after writing to the backing Mesh object.
        /// This can be used to save memory. This setting is ignored if the mesh is determined to be invalid or if it is live baked.
        /// </summary>
        public bool reclaimDynamicBufferMemoryAfterUpload
        {
            get => Bits.GetBit(packed, 2);
            set => Bits.SetBit(ref packed, 2, value);
        }
    }
    /// <summary>
    /// Specifies the vertex positions of the unique mesh. The RenderBounds will NOT be automatically updated.
    /// It is the responsibility of the writer of the positions to update the RenderBounds (or some other system
    /// if the positions are written to in DispatchRoundRobinEarlyExtensionsSuperSystem).
    /// </summary>
    [InternalBufferCapacity(0)]
    public struct UniqueMeshPosition : IBufferElementData
    {
        public float3 position;
    }

    /// <summary>
    /// Specifies the vertex normals of the unique mesh
    /// </summary>
    [InternalBufferCapacity(0)]
    public struct UniqueMeshNormal : IBufferElementData
    {
        public float3 normal;
    }

    /// <summary>
    /// Specifies the vertex tangents of the unique mesh
    /// </summary>
    [InternalBufferCapacity(0)]
    public struct UniqueMeshTangent : IBufferElementData
    {
        public float4 tangent;
    }

    /// <summary>
    /// Specifies the vertex colors of the unique mesh
    /// </summary>
    [InternalBufferCapacity(0)]
    public struct UniqueMeshColor : IBufferElementData
    {
        public float4 color;
    }

    /// <summary>
    /// Specifies the x and y components of UV0 of the unique mesh.
    /// These UV values are typically used for sampling textures.
    /// </summary>
    [InternalBufferCapacity(0)]
    public struct UniqueMeshUv0xy : IBufferElementData
    {
        public float2 uv;
    }

    /// <summary>
    /// Specifies the x, y, and z components of UV3 of the unique mesh.
    /// A typically use case for these would be as an input to custom motion vectors in shader graph
    /// in the case the mesh is animated.
    /// </summary>
    [InternalBufferCapacity(0)]
    public struct UniqueMeshUv3xyz : IBufferElementData
    {
        public float3 uv;
    }

    /// <summary>
    /// Specifies the vertex indices used to define primitives in submeshes.
    /// Typically, it is best to call `Reinterpret<int3>(4)` on the buffer to specify triangles.
    /// If not present, the indices used will be a sequential count of the vertices. (0, 1, 2, 3, 4, ...)
    /// </summary>
    [InternalBufferCapacity(0)]
    public struct UniqueMeshIndex : IBufferElementData
    {
        public int index;
    }

    /// <summary>
    /// Specifies the submeshes that compose the mesh.
    /// If not present, it is assumed there is a single submesh using the entire mesh rendered as triangles.
    /// </summary>
    [InternalBufferCapacity(1)]
    public struct UniqueMeshSubmesh : IBufferElementData
    {
        internal int packedA;
        internal int packedB;

        /// <summary>
        /// The first index in the submesh
        /// </summary>
        public int indexStart
        {
            get => Bits.GetBits(packedA, 0, 28);
            set => Bits.SetBits(ref packedA, 0, 28, value);
        }

        /// <summary>
        /// The number of indices in the submesh
        /// </summary>
        public int indexCount
        {
            get => Bits.GetBits(packedB, 0, 28);
            set => Bits.SetBits(ref packedB, 0, 28, value);
        }

        public enum Topology : byte
        {
            Triangles = 0,
            Lines = 1,
            LineStrip = 2,
            Points = 3
        }

        /// <summary>
        /// The topology of the submesh
        /// </summary>
        public Topology topology
        {
            get => (Topology)Bits.GetBits(packedA, 28, 2);
            set => Bits.SetBits(ref packedA, 28, 2, (int)value);
        }

        public enum NormalHint : byte
        {
            PositiveX,
            PositiveY,
            PositiveZ,
            NegativeX,
            NegativeY,
            NegativeZ,
        }

        /// <summary>
        /// A hint for the normal direction when not using Triangle topology
        /// </summary>
        public NormalHint normalHint
        {
            get => (NormalHint)Bits.GetBits(packedB, 28, 3);
            set => Bits.SetBits(ref packedB, 28, 3, (int)value);
        }
    }

    /// <summary>
    /// A buffer of raw vertex data. When this buffer and UniqueMeshVertexRawLayout are present,
    /// then this buffer is the definitive defintion of vertex data, and all other vertex-related
    /// Unique Mesh dynamic buffers are ignored. UniqueMeshIndex and UniqueMeshSubmesh are still
    /// compatible with this representation.
    /// </summary>
    [InternalBufferCapacity(0)]
    public struct UniqueMeshVertexRawData : IBufferElementData
    {
        public byte dataByte;
    }

    /// <summary>
    /// A vertex attribute layout description supporting up to 12 attributes.
    /// Used in combination with UniqueMeshVertexRawData to specify the vertex buffer directly.
    /// </summary>
    public struct UniqueMeshVertexRawLayout : IComponentData
    {
        /// <summary>
        /// A vertex attribute descriptor.
        /// </summary>
        public struct Descriptor
        {
            public UnityEngine.Rendering.VertexAttribute       attribute;
            public UnityEngine.Rendering.VertexAttributeFormat format;
            public int                                         dimension;
        }

        /// <summary>
        /// Add a new descriptor. Order added should reflect the same order as the raw data.
        /// </summary>
        public void Add(Descriptor descriptor)
        {
            if (m_length >= 12)
                return;
            var index = m_length;
            WriteAtIndex(descriptor, index);
            m_length++;
        }

        /// <summary>
        /// Removes all descriptors
        /// </summary>
        public void Clear() => m_length = 0;

        /// <summary>
        /// Gets or sets the attribute descriptor at the specified index
        /// </summary>
        public Descriptor this[int index]
        {
            get
            {
                CheckIndexInRange(index);
                return ReadAtIndex(index);
            }
            set
            {
                CheckIndexInRange(index);
                WriteAtIndex(value, index);
            }
        }

        /// <summary>
        /// The number of attributes in the layout description
        /// </summary>
        public int length => m_length;

        /// <summary>
        /// The number of bytes a single vertex occupies, which is the sum of the sizes of all the
        /// attributes. The UniqueMeshVertexRawData buffer length must be a multiple of this.
        /// </summary>
        public int SizeOfVertex()
        {
            var count = m_length;
            var total = 0;
            for (int i = 0; i < count; i++)
            {
                var descriptor  = ReadAtIndex(i);
                total          += SizeOfFormat(descriptor.format) * descriptor.dimension;
            }
            return total;
        }

        /// <summary>
        /// The number of bytes a single component within an attribute of the specified format occupies.
        /// </summary>
        public static int SizeOfFormat(UnityEngine.Rendering.VertexAttributeFormat format)
        {
            switch (format)
            {
                case UnityEngine.Rendering.VertexAttributeFormat.Float16:
                case UnityEngine.Rendering.VertexAttributeFormat.UNorm16:
                case UnityEngine.Rendering.VertexAttributeFormat.SNorm16:
                case UnityEngine.Rendering.VertexAttributeFormat.UInt16:
                case UnityEngine.Rendering.VertexAttributeFormat.SInt16:
                    return 2;
                case UnityEngine.Rendering.VertexAttributeFormat.UNorm8:
                case UnityEngine.Rendering.VertexAttributeFormat.SNorm8:
                case UnityEngine.Rendering.VertexAttributeFormat.UInt8:
                case UnityEngine.Rendering.VertexAttributeFormat.SInt8:
                    return 1;
                default:
                    return 4;
            }
        }

        uint m_packedHeader;
        int m_length
        {
            get => (int)Bits.GetBits(m_packedHeader, 0, 4);
            set => Bits.SetBits(ref m_packedHeader, 0, 4, (byte)value);
        }
        uint m_enums03;
        uint m_enums47;
        uint m_enums811;

        unsafe void WriteAtIndex(Descriptor descriptor, int index)
        {
            CheckDimensionInRange(descriptor.dimension);
            var dimensionOffset = 8 + index * 2;
            // Valid dimensions are [1, 4], but we store [0, 3], hence the -1 and +1 offsets
            Bits.SetBits(ref m_packedHeader, dimensionOffset, 2, (byte)(descriptor.dimension - 1));
            fixed (uint* uintPtr = &m_enums03)
            {
                var bytePtr = (byte*)uintPtr;
                Bits.SetBits(ref bytePtr[index], 0, 4, (byte)descriptor.attribute);
                Bits.SetBits(ref bytePtr[index], 4, 4, (byte)descriptor.format);
            }
        }
        unsafe Descriptor ReadAtIndex(int index)
        {
            Descriptor descriptor;
            var        dimensionOffset = 8 + index * 2;
            descriptor.dimension       = (int)Bits.GetBits(m_packedHeader, dimensionOffset, 2) + 1;
            fixed (uint* uintPtr       = &m_enums03)
            {
                var bytePtr          = (byte*)uintPtr;
                descriptor.attribute = (UnityEngine.Rendering.VertexAttribute)Bits.GetBits(bytePtr[index], 0, 4);
                descriptor.format    = (UnityEngine.Rendering.VertexAttributeFormat)Bits.GetBits(bytePtr[index], 4, 4);
            }
            return descriptor;
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        void CheckIndexInRange(int index)
        {
            if (index < 0 || index >= m_length)
                throw new ArgumentOutOfRangeException($"index {index} is outside the range of [0, {m_length})");
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        static void CheckDimensionInRange(int dimension)
        {
            if (dimension < 1 || dimension > 4)
                throw new ArgumentOutOfRangeException($"dimension {dimension} is outside the supported range of [1, 4]");
        }
    }

    /// <summary>
    /// When this tag is present, the mesh is treated as operating in world-space, with its
    /// vertex positions relative to the entity's transform. PostProcessMatrix is ignored.
    /// The entity is rendered with an identity matrix except for the position offset.
    /// RenderBounds should also encapsulate the mesh within this position-relative world-space.
    /// </summary>
    public struct UniqueMeshWorldPositionRelativeTag : IComponentData { }

    /// <summary>
    /// An ICollectionAspect that allows you to interact with the UniqueMesh pool of meshes.
    /// </summary>
    public struct UniqueMeshPoolAspect : ICollectionAspect<UniqueMeshPoolAspect>
    {
        UniqueMeshPool       pool;
        LatiosWorldUnmanaged latiosWorld;
        Entity               entity;

        public FluentQuery AppendToQuery(FluentQuery query)
        {
            return query.With<UniqueMeshPool.ExistComponent>(true);
        }

        public UniqueMeshPoolAspect CreateCollectionAspect(LatiosWorldUnmanaged latiosWorld, EntityManager entityManager, Entity entity)
        {
            pool        = latiosWorld.worldBlackboardEntity.GetCollectionComponent<UniqueMeshPool>(false);
            this.entity = entity;
            return this;
        }

        /// <summary>
        /// Destroys all unique meshes in the pool that are not assigned to any entity. You must call CompleteDependency() first if accessed from within a system.
        /// </summary>
        public void DestroyAllUnusedMeshes()
        {
            if (pool.unusedMeshes.Length == 0) // Todo: IsEmpty does not check safety in some versions of Unity.
                return;
            GraphicsUnmanaged.ClearMeshes(pool.unusedMeshes.AsArray());
            pool.unusedMeshes.Clear();
        }

        /// <summary>
        /// Specifies that you are done interacting with the pool on the main thread when not accessed from a system.
        /// </summary>
        public void UpdateAfterMainThreadAccess() => latiosWorld.UpdateCollectionComponentMainThreadAccess<UniqueMeshPool>(entity, false);
    }

    #endregion

    #region Material Properties
    [MaterialProperty("_latiosCurrentVertexSkinningMatrixBase")]
    public struct CurrentMatrixVertexSkinningShaderIndex : IComponentData
    {
        public uint firstMatrixIndex;
    }

    [MaterialProperty("_latiosPreviousVertexSkinningMatrixBase")]
    public struct PreviousMatrixVertexSkinningShaderIndex : IComponentData
    {
        public uint firstMatrixIndex;
    }

    [MaterialProperty("_latiosTwoAgoVertexSkinningMatrixBase")]
    public struct TwoAgoMatrixVertexSkinningShaderIndex : IComponentData
    {
        public uint firstMatrixIndex;
    }

    [MaterialProperty("_latiosCurrentVertexSkinningDqsBase")]
    public struct CurrentDqsVertexSkinningShaderIndex : IComponentData
    {
        public uint firstDqsWorldIndex;
        public uint firstDqsBindposeIndex;
    }

    [MaterialProperty("_latiosPreviousVertexSkinningDqsBase")]
    public struct PreviousDqsVertexSkinningShaderIndex : IComponentData
    {
        public uint firstDqsWorldIndex;
        public uint firstDqsBindposeIndex;
    }

    [MaterialProperty("_latiosTwoAgoVertexSkinningDqsBase")]
    public struct TwoAgoDqsVertexSkinningShaderIndex : IComponentData
    {
        public uint firstDqsWorldIndex;
        public uint firstDqsBindposeIndex;
    }

    [MaterialProperty("_latiosCurrentDeformBase")]
    public struct CurrentDeformShaderIndex : IComponentData
    {
        public uint firstVertexIndex;
    }

    [MaterialProperty("_latiosPreviousDeformBase")]
    public struct PreviousDeformShaderIndex : IComponentData
    {
        public uint firstVertexIndex;
    }

    [MaterialProperty("_latiosTwoAgoDeformBase")]
    public struct TwoAgoDeformShaderIndex : IComponentData
    {
        public uint firstVertexIndex;
    }
    #endregion

    #region BlobData
    /// <summary>
    /// A specialized data structure for compute skinning.
    /// The technique employed was invented for the Latios Framework.
    /// </summary>
    /// <remarks>
    /// Bone transforms are accessed by multiple vertices for a single mesh.
    /// Therefore, they area good candidate to cache in groupshared memory.
    /// Because of this, a single threadgroup is responsible for an entire mesh.
    /// Vertices are packed in batches of 1024. At the start of each batch is
    /// a "fake" header bone weight that specifies the offset to the next batch.
    /// The header also includes the number of vertices in the mesh.
    /// Then follows the first bone weight for each of the 1024 vertices in the batch.
    /// Each bone weight contains the weight and and a packed integer.
    /// The last two bytes of the packed integer contain the bone index.
    /// The first 10 bits of the packed integer contain the offset to the next
    /// bone weight for that index. If the weight is negative, then the bone
    /// weight is the last for the vertex. For debugging and possibly other purposes,
    /// the MeshSkinningBlob has boneWeightBatchStarts which contain the indices
    /// of the header bone weights. The array is not uploaded or used by the GPU.
    /// This algorithm is 50% faster and uses less buffers and mememory compared to
    /// more traditional bone compute skinning algorithms that use a start and count
    /// per vertex.
    /// </remarks>
    public struct BoneWeightLinkedList
    {
        public float weight;
        public uint  next10Lds7Bone15;
    }

    public struct BindPoseDqs
    {
        public quaternion real;
        public quaternion dual;
        public float4     scale;
    }

    /// <summary>
    /// Blob data specific to skinning
    /// </summary>
    public struct MeshSkinningBlob
    {
        public BlobArray<float3x4>             bindPoses;
        public BlobArray<BindPoseDqs>          bindPosesDQ;
        public BlobArray<float>                maxRadialOffsetsInBoneSpaceByBone;
        public BlobArray<BoneWeightLinkedList> boneWeights;
        public BlobArray<uint>                 boneWeightBatchStarts;

        public bool hasBindPoses => bindPoses.Length > 0;
        public bool hasDeformBoneWeights => boneWeights.Length > 0;
    }

    /// <summary>
    /// A single displacement of a vertex in a blend shape
    /// </summary>
    public struct BlendShapeVertexDisplacement
    {
        public uint   targetVertexIndex;
        public float3 positionDisplacement;
        public float3 normalDisplacement;
        public float3 tangentDisplacement;
    }

    /// <summary>
    /// Contains metadata about a blend shape on the GPU.
    /// Blend shapes which target the exact same vertices
    /// in the exact same order share a permutationID.
    /// </summary>
    public struct BlendShapeVertexDisplacementShape
    {
        public uint start;
        public uint count;
        public uint permutationID;
    }

    /// <summary>
    /// Blob data specific to blend shapes
    /// </summary>
    public struct MeshBlendShapesBlob
    {
        public BlobArray<BlendShapeVertexDisplacementShape> shapes;
        public BlobArray<BlendShapeVertexDisplacement>      gpuData;
        public BlobArray<FixedString128Bytes>               shapeNames;
        public BlobArray<float>                             maxRadialOffsets;

        public bool hasBlendShapes => shapes.Length > 0;
    }

    /// <summary>
    /// Blob data specific to vertex normals and tangents and vertex duplication.
    /// Each vertex in a mesh contains multiple attributes, but sometimes a vertex
    /// requires two separate instances of a given attribute. In such cases, the
    /// vertex is duplicated for each divergence.
    /// Smoothing groups are a common example. Hard edges have duplicate vertices
    /// which share the same positions but have different normals and tangents.
    /// UV seams also duplicate vertices which not only create a different set of UVs.
    /// Tangents are computed based on a combination of the surrounding vertex normals
    /// in the same smoothing group and surrounding vertex UV0s in the same island.
    /// If a vertex is a hard edge or a UV0 seam, it will have split tangents.
    /// This complex data structure is designed to represent this complexity for
    /// complex deformation effects. It is typically not recommended you work with this
    /// data structure directly, but rather use the methods inside SkinningAlgorithms.
    /// </summary>
    public unsafe struct MeshNormalizationBlob
    {
        public enum IndicesPackMode : byte
        {
            Bits10,  // 3 indices per uint
            Bits16,  // 2 indices per uint
            Bits21,  // 3 indices per ulong
            Bits32  // 1 index per uint
        }

        /// <summary>
        /// Packed vertex indices triplets per triangle. Prefer to use GetIndicesForTriangle() and triangleCount to iterate.
        /// If any of the submesh topologies are not triangles, this will be empty.
        /// </summary>
        public BlobArray<uint> packedIndicesByTriangle;
        /// <summary>
        /// UV0s of the mesh, used to recalculate tangents. If the mesh does not have UV0s, this will be empty.
        /// </summary>
        public BlobArray<float2> uvs;
        /// <summary>
        /// A compact data structure used to mark which vertices are duplicates of a preceeding vertex's position.
        /// It also contains a prefix sum that combined with some bit math can be used to index
        /// packedPositionDuplicateReferencePairs. Prefer to use IsPositionDuplicate() and
        /// GetDuplicatePositionReferenceIndex() to sample. The "reference" vertex will not be marked.
        /// </summary>
        public BlobArray<BitFieldPrefixSumPair> positionDuplicates;
        /// <summary>
        /// A compact data structure containing pairs of vertex indices where the first in the pair is a
        /// duplicating vertex of position, and the second is a reference vertex with the same position
        /// preceeding in the mesh. Iterate with GetDuplicatePositionAtRawIndex() and duplicatePositionCount.
        /// </summary>
        public BlobArray<uint> packedPositionDuplicateReferencePairs;
        /// <summary>
        /// A compact data structure used to mark which vertices are duplicates of a prior vertex's position and normal.
        /// Such vertices typically belong to the same smoothing group. Prefer to use IsNormalDuplicate()
        /// and GetDuplicateNormalReferenceIndex() to sample. If IsNormalDuplicate() is true,
        /// IsPositionDuplicate() will also be true, though it may have a different reference index.
        /// </summary>
        public BlobArray<BitFieldPrefixSumPair> normalDuplicates;
        /// <summary>
        /// A compact data structure containing pairs of vertex indices where the first in the pair is a
        /// duplicating vertex of position and normal, and the second is a reference vertex with the same position
        /// and normal preceeding in the mesh. Iterate with GetDuplicateNormalAtRawIndex() and duplicateNormalCount.
        /// </summary>
        public BlobArray<uint> packedNormalDuplicateReferencePairs;
        /// <summary>
        /// A compact data structure used to mark which vertices are duplicates of a prior vertex's position, normal and tangent.
        /// Such vertices typically belong to the same smoothing group. Prefer to use IsTangentDuplicate()
        /// and GetDuplicateTangentReferenceIndex() to sample. If IsTangentDuplicate() is true,
        /// IsNormalDuplicate() will also be true, though it may have a different reference index.
        /// </summary>
        public BlobArray<BitFieldPrefixSumPair> tangentDuplicates;
        /// <summary>
        /// A compact data structure containing pairs of vertex indices where the first in the pair is a
        /// duplicating vertex of position, normal, and tangent, and the second is a reference vertex with the same
        /// position, normal, and tangent preceeding in the mesh. Iterate with GetDuplicateTangentAtRawIndex() and
        /// duplicateTangentCount.
        /// </summary>
        public BlobArray<uint> packedTangentDuplicateReferencePairs;
        /// <summary>
        /// The number of triangles whose vertex indices are packed into packedIndicesByTriangle.
        /// </summary>
        public int triangleCount;
        /// <summary>
        /// The number of duplicate index pairs packed into packedPositionDuplicateReferencePairs.
        /// </summary>
        public int duplicatePositionCount;
        /// <summary>
        /// The number of duplicate index pairs packed into packedNormalDuplicateReferencePairs.
        /// </summary>
        public int duplicateNormalCount;
        /// <summary>
        /// The number of duplicate index pairs packed into packedTangentDuplicateReferencePairs.
        /// </summary>
        public int duplicateTangentCount;
        /// <summary>
        /// How indices for triangles and duplicates are packed.
        /// </summary>
        public IndicesPackMode packMode;

        public bool hasMeshNormalizationData => triangleCount > 0;

        /// <summary>
        /// Gets the 3 vertex indices for a given triangle. Duplicates are NOT redirected.
        /// These indices match the source mesh, except base offsets are applied.
        /// </summary>
        /// <param name="triangleIndex">The index of the triangle.</param>
        /// <returns>Three vertex indices</returns>
        public int3 GetIndicesForTriangle(int triangleIndex)
        {
            CheckTriangleIndex(triangleIndex);
            int indexA                     = 0, indexB = 0, indexC = 0;
            var packedIndicesByTrianglePtr = packedIndicesByTriangle.GetUnsafePtr();
            switch (packMode)
            {
                case IndicesPackMode.Bits10:
                {
                    var indices = ((uint*)packedIndicesByTrianglePtr)[triangleIndex];
                    indexA      = (int)(indices & 0x3ff);
                    indexB      = (int)((indices >> 10) & 0x3ff);
                    indexC      = (int)((indices >> 20) & 0x3ff);
                    break;
                }
                case IndicesPackMode.Bits16:
                {
                    var indices = (ushort*)packedIndicesByTrianglePtr;
                    indexA      = indices[triangleIndex * 3];
                    indexB      = indices[triangleIndex * 3 + 1];
                    indexC      = indices[triangleIndex * 3 + 2];
                    break;
                }
                case IndicesPackMode.Bits21:
                {
                    var indices = (ulong*)packedIndicesByTrianglePtr;
                    indexA      = (int)(indices[triangleIndex] & 0x1fffff);
                    indexB      = (int)((indices[triangleIndex] >> 21) & 0x1fffff);
                    indexC      = (int)((indices[triangleIndex] >> 42) & 0x1fffff);
                    break;
                }
                case IndicesPackMode.Bits32:
                {
                    indexA = (int)((uint*)packedIndicesByTrianglePtr)[triangleIndex * 3];
                    indexB = (int)((uint*)packedIndicesByTrianglePtr)[triangleIndex * 3 + 1];
                    indexC = (int)((uint*)packedIndicesByTrianglePtr)[triangleIndex * 3 + 2];
                    break;
                }
            }
            return new int3(indexA, indexB, indexC);
        }
        /// <summary>
        /// True if the vertex is a duplicate of position and has a reference vertex.
        /// The reference vertex will return false for this.
        /// </summary>
        public bool IsPositionDuplicate(int vertexIndex) => positionDuplicates[vertexIndex >> 5].bitfield.IsSet(vertexIndex & 0x1f);
        /// <summary>
        /// True if the vertex is a duplicate of position and normal and has a reference vertex.
        /// The reference vertex will return false for this.
        /// </summary>
        public bool IsNormalDuplicate(int vertexIndex) => normalDuplicates[vertexIndex >> 5].bitfield.IsSet(vertexIndex & 0x1f);
        /// <summary>
        /// True if the vertex is a duplicate of position, normal, and tangent and has a reference vertex.
        /// The reference vertex will return false for this.
        /// </summary>
        public bool IsTangentDuplicate(int vertexIndex) => tangentDuplicates[vertexIndex >> 5].bitfield.IsSet(vertexIndex & 0x1f);
        /// <summary>
        /// Gets the duplicate position vertex index and its reference vertex for the pair specified by the raw pair index.
        /// </summary>
        /// <param name="rawIndex">The raw pair index less than duplicatePositionCount</param>
        /// <param name="duplicateIndex">The duplicate vertex index</param>
        /// <param name="referenceIndex">The reference vertex index</param>
        public void GetDuplicatePositionAtRawIndex(int rawIndex, out int duplicateIndex, out int referenceIndex)
        {
            CheckDuplicateIndex(rawIndex, duplicatePositionCount);
            GetDuplicateAtRawIndex(rawIndex, out duplicateIndex, out referenceIndex, ref packedPositionDuplicateReferencePairs);
        }
        /// <summary>
        /// Gets the duplicate position and normal vertex index and its reference vertex for the pair specified by the raw pair index.
        /// </summary>
        /// <param name="rawIndex">The raw pair index less than duplicateNormalCount</param>
        /// <param name="duplicateIndex">The duplicate vertex index</param>
        /// <param name="referenceIndex">The reference vertex index</param>
        public void GetDuplicateNormalAtRawIndex(int rawIndex, out int duplicateIndex, out int referenceIndex)
        {
            CheckDuplicateIndex(rawIndex, duplicateNormalCount);
            GetDuplicateAtRawIndex(rawIndex, out duplicateIndex, out referenceIndex, ref packedNormalDuplicateReferencePairs);
        }
        /// <summary>
        /// Gets the duplicate position, normal, and tangent vertex index and its reference vertex for the pair specified by the raw pair index.
        /// </summary>
        /// <param name="rawIndex">The raw pair index less than duplicateTangentCount</param>
        /// <param name="duplicateIndex">The duplicate vertex index</param>
        /// <param name="referenceIndex">The reference vertex index</param>
        public void GetDuplicateTangentAtRawIndex(int rawIndex, out int duplicateIndex, out int referenceIndex)
        {
            CheckDuplicateIndex(rawIndex, duplicateTangentCount);
            GetDuplicateAtRawIndex(rawIndex, out duplicateIndex, out referenceIndex, ref packedTangentDuplicateReferencePairs);
        }
        /// <summary>
        /// Gets the duplicate position vertex's reference vertex index.
        /// </summary>
        public int GetDuplicatePositionReferenceIndex(int positionDuplicatingVertex)
        {
            return GetDuplicateReferenceIndex(positionDuplicatingVertex, ref positionDuplicates, ref packedPositionDuplicateReferencePairs);
        }
        /// <summary>
        /// Gets the duplicate position and normal vertex's reference vertex index.
        /// </summary>
        public int GetDuplicateNormalReferenceIndex(int normalDuplicatingVertex)
        {
            return GetDuplicateReferenceIndex(normalDuplicatingVertex, ref normalDuplicates, ref packedNormalDuplicateReferencePairs);
        }
        /// <summary>
        /// Gets the duplicate position, normal, and tangent vertex's reference vertex index.
        /// </summary>
        public int GetDuplicateTangentReferenceIndex(int tangentDuplicatingVertex)
        {
            return GetDuplicateReferenceIndex(tangentDuplicatingVertex, ref tangentDuplicates, ref packedTangentDuplicateReferencePairs);
        }

        private void GetDuplicateAtRawIndex(int rawIndex, out int duplicateIndex, out int referenceIndex, ref BlobArray<uint> packed)
        {
            int2 i         = 2 * rawIndex;
            i.y            = i.x + 1;
            duplicateIndex = 0;
            referenceIndex = 0;
            switch (packMode)
            {
                case IndicesPackMode.Bits10:
                {
                    var loadIndex  = i / 3;
                    var shift      = 10 * (i % 3);
                    duplicateIndex = (int)(packed[loadIndex.x] >> shift.x) & 0x3ff;
                    referenceIndex = (int)(packed[loadIndex.y] >> shift.y) & 0x3ff;
                    break;
                }
                case IndicesPackMode.Bits16:
                {
                    duplicateIndex = ((ushort*)packed.GetUnsafePtr())[i.x];
                    referenceIndex = ((ushort*)packed.GetUnsafePtr())[i.y];
                    break;
                }
                case IndicesPackMode.Bits21:
                {
                    var loadIndex  = i / 3;
                    var shift      = 21 * (i % 3);
                    var ptr        = (ulong*)packed.GetUnsafePtr();
                    duplicateIndex = (int)(ptr[loadIndex.x] >> shift.x) & 0x1fffff;
                    referenceIndex = (int)(ptr[loadIndex.y] >> shift.y) & 0x1fffff;
                    break;
                }
                case IndicesPackMode.Bits32:
                {
                    duplicateIndex = (int)packed[i.x];
                    referenceIndex = (int)packed[i.y];
                    break;
                }
            }
        }
        private int GetDuplicateReferenceIndex(int duplicatingVertex, ref BlobArray<BitFieldPrefixSumPair> lookup, ref BlobArray<uint> packed)
        {
            var element  = lookup[duplicatingVertex >> 5];
            var bit      = duplicatingVertex & 0x1f;
            var mask     = math.select(0xffffffff >> 32 - bit, 0, bit == 0);
            var rawIndex = element.prefixSum + math.countbits(element.bitfield.Value & mask);
            GetDuplicateAtRawIndex(rawIndex, out _, out var result, ref packed);
            return result;
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        void CheckTriangleIndex(int triangleIndex)
        {
            if ((uint)triangleIndex >= triangleCount)
                throw new ArgumentOutOfRangeException($"Triangle index {triangleIndex} is out of range of MeshNormalizationBlob with {triangleCount} triangles.");
        }

        [Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS"), Conditional("UNITY_DOTS_DEBUG")]
        void CheckDuplicateIndex(int rawDuplicate, int duplicateCount)
        {
            if ((uint)rawDuplicate >= duplicateCount)
                throw new ArgumentOutOfRangeException($"Duplicate index {rawDuplicate} is out of range of MeshNormalizationBlob with {duplicateCount} duplicate vertices.");
        }

        public struct BitFieldPrefixSumPair
        {
            public BitField32 bitfield;
            public int        prefixSum;
        }
    }

    /// <summary>
    /// The original vertex data of a mesh prior to deformations.
    /// Used by both skinning and blend shapes.
    /// </summary>
    public struct UndeformedVertex
    {
        public float3 position;
        public float3 normal;
        public float3 tangent;
    }

    /// <summary>
    /// Combined skinning, blend shape, and other deformation blob data for a Mesh.
    /// Some values may not be present, depending on the MeshDeformDataFeatures specified during baking.
    /// </summary>
    public struct MeshDeformDataBlob
    {
        public BlobArray<UndeformedVertex> undeformedVertices;
        public MeshSkinningBlob            skinningData;
        public MeshBlendShapesBlob         blendShapesData;
        public MeshNormalizationBlob       normalizationData;
        public Psyshock.Aabb               undeformedAabb;
        public FixedString128Bytes         name;

        public int uniqueVertexPositionsCount => undeformedVertices.Length - normalizationData.duplicatePositionCount;

        public bool hasUndeformedVertices => undeformedVertices.Length > 0;
    }

    /// <summary>
    /// Contains bone path names for each bone the mesh is bound to
    /// </summary>
    public struct MeshBindingPathsBlob
    {
        // Todo: Make this a BlobArray<BlobString> once supported in Burst
        public BlobArray<BlobArray<byte> > pathsInReversedNotation;
    }
    #endregion
}

