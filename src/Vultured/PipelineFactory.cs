using Silk.NET.Core.Native;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;

namespace Vultured;

internal enum BlendMode
{
    /// <summary>Source replaces destination.</summary>
    Opaque,
    /// <summary>Source over destination, weighted by source alpha.</summary>
    Alpha,
    /// <summary>Source is added to destination.</summary>
    Additive,
    /// <summary>Colour is added and alpha multiplied by 1 - source alpha (weighted_transparency.glsl).</summary>
    WeightedTransparency,
}

/// <summary>What the vertex shader reads from the mesh vertex buffer.</summary>
internal enum VertexInput
{
    None,
    /// <summary>Only the position of a mesh <see cref="Vertex"/>.</summary>
    PositionOnly,
    /// <summary>Every field of a mesh <see cref="Vertex"/>.</summary>
    Full,
    /// <summary><see cref="Full"/> without the vertex colour.</summary>
    Surface,
    FullWithPreviousPosition,
    FullWithPreviousSurface,
    PositionNormalUv,
    /// <summary><see cref="PositionNormalUv"/> and the vertex colour, at location 6.</summary>
    PositionNormalUvColor,
    /// <summary>Position and tangent of a mesh <see cref="Vertex"/>, at locations 0 and 3.</summary>
    PositionTangent,
    /// <summary>Position and texture coordinate of a mesh <see cref="Vertex"/>, at locations 0 and 2.</summary>
    PositionUv,
    /// <summary>Dear ImGui's vertex: 2D position, texture coordinate, packed colour.</summary>
    ImGui,
    /// <summary>Per-instance particle data (centre and size, colour, rotation, softness, stretch) at binding 0.</summary>
    ParticleInstance,
    Trail,
    ElectricInstance,
    /// <summary>Per-instance world text glyph at binding 0.</summary>
    WorldTextInstance,
    /// <summary>One quad per sprite piece (<see cref="Vultured.SpriteInstance"/>), no vertices of its own.</summary>
    SpriteInstance,
    /// <summary>Vertex of a sprite rig (<see cref="Vultured.SpriteSkinVertex"/>): position, texture coordinate, four bones and weights, and its part.</summary>
    SpriteSkin,
    /// <summary>One edge of a 2D shadow caster (<see cref="Vultured.ShadowEdge2D"/>) per instance.</summary>
    ShadowEdge2D,
    /// <summary>Per-instance grass blade (base position, packed variation bits) at binding 0.</summary>
    GrassInstance,
    GrassFieldInstance,
    /// <summary>Mesh position, normal and texture coordinate at binding 0, plus a 24-byte per-instance record at binding 1.</summary>
    InstancedMesh,
    /// <summary>Mesh position only at binding 0, plus the same per-instance record at binding 1.</summary>
    InstancedMeshPositionOnly,
    /// <summary>Debug line vertex (<see cref="DebugVertex"/>): position and packed RGBA8 colour.</summary>
    DebugLine,
}

/// <param name="ColorFormat">Format of the colour target, or null for a depth-only pipeline.</param>
/// <param name="DepthCompare">Depth test, or null when the pass has no depth target.</param>
/// <param name="FragmentVariant">Specialization constant 0 of the fragment shader.</param>
/// <param name="DebugView">Specialization constant 1 of the surface shaders (surface_lighting.glsl).</param>
/// <param name="Wireframe">Draws edges instead of filled triangles; needs <see cref="GraphicsDevice.SupportsWireframe"/>.</param>
/// <param name="DepthPull">Moves the depth towards the camera, for edges over the surface they belong to.</param>
internal readonly record struct PipelineOptions(
    string VertexShader,
    string? FragmentShader,
    VertexInput VertexInput,
    Format? ColorFormat,
    SampleCountFlags Samples = SampleCountFlags.Count1Bit,
    CompareOp? DepthCompare = null,
    bool DepthWrite = false,
    CullModeFlags CullMode = CullModeFlags.None,
    bool DepthBias = false,
    BlendMode Blend = BlendMode.Opaque,
    PrimitiveTopology Topology = PrimitiveTopology.TriangleList,
    Format? SecondaryColorFormat = null,
    int? FragmentVariant = null,
    string? TessellationEvaluation = null,
    string TessellationControl = "displacement.tesc",
    DebugView DebugView = DebugView.Lit,
    bool Wireframe = false,
    bool DepthPull = false);

internal static unsafe class PipelineFactory
{
    public static Pipeline CreateCompute(GraphicsDevice gd, PipelineLayout layout, string shader)
    {
        var module = ShaderCompiler.CompileEmbedded(gd, shader, ShaderKind.ComputeShader);
        var entryPoint = (byte*)SilkMarshal.StringToPtr("main");
        try
        {
            var info = new ComputePipelineCreateInfo
            {
                SType = StructureType.ComputePipelineCreateInfo,
                Layout = layout,
                Stage = new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo,
                    Stage = ShaderStageFlags.ComputeBit,
                    Module = module,
                    PName = entryPoint,
                },
            };
            gd.Vk.CreateComputePipelines(gd.Device, gd.PipelineCache, 1, in info, null, out var pipeline)
                .ThrowOnError("vkCreateComputePipelines");
            gd.SetName(pipeline, $"Pipeline {shader}");
            gd.Objects.Add(pipeline, shader);
            return pipeline;
        }
        finally
        {
            SilkMarshal.Free((nint)entryPoint);
            gd.Vk.DestroyShaderModule(gd.Device, module, null);
        }
    }

    /// <param name="name">Debug name; defaults to the shader names.</param>
    public static Pipeline Create(GraphicsDevice gd, PipelineLayout layout, in PipelineOptions options, string? name = null)
    {
        var vert = ShaderCompiler.CompileEmbedded(gd, options.VertexShader, ShaderKind.VertexShader);
        ShaderModule frag = default, control = default, evaluation = default;
        try
        {
            if (options.FragmentShader is { } shader)
                frag = ShaderCompiler.CompileEmbedded(gd, shader, ShaderKind.FragmentShader);
            if (options.TessellationEvaluation is { } tessellation)
            {
                control = ShaderCompiler.CompileEmbedded(gd, options.TessellationControl, ShaderKind.TessControlShader);
                evaluation = ShaderCompiler.CompileEmbedded(gd, tessellation, ShaderKind.TessEvaluationShader);
            }
            return Create(gd, layout, options, vert, frag, name, control, evaluation);
        }
        finally
        {
            gd.Vk.DestroyShaderModule(gd.Device, vert, null);
            if (evaluation.Handle != 0) gd.Vk.DestroyShaderModule(gd.Device, evaluation, null);
            if (control.Handle != 0) gd.Vk.DestroyShaderModule(gd.Device, control, null);
            if (frag.Handle != 0) gd.Vk.DestroyShaderModule(gd.Device, frag, null);
        }
    }

    internal static Pipeline Create(GraphicsDevice gd, PipelineLayout layout, in PipelineOptions options,
        ShaderModule vert, ShaderModule frag, string? name, ShaderModule control = default, ShaderModule evaluation = default)
    {
        var vk = gd.Vk;
        var entryPoint = (byte*)SilkMarshal.StringToPtr("main");
        try
        {
            var stages = stackalloc PipelineShaderStageCreateInfo[4];
            stages[0] = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.VertexBit,
                Module = vert,
                PName = entryPoint,
            };
            stages[1] = new PipelineShaderStageCreateInfo
            {
                SType = StructureType.PipelineShaderStageCreateInfo,
                Stage = ShaderStageFlags.FragmentBit,
                Module = frag,
                PName = entryPoint,
            };

            var constants = stackalloc int[] { options.FragmentVariant.GetValueOrDefault(), (int)options.DebugView };
            var constantEntries = stackalloc SpecializationMapEntry[] { new(0, 0, sizeof(int)), new(1, sizeof(int), sizeof(int)) };
            var specialization = new SpecializationInfo(2, constantEntries, 2 * sizeof(int), constants);
            if (options.FragmentVariant.HasValue || options.DebugView != DebugView.Lit) stages[1].PSpecializationInfo = &specialization;

            var stageCount = frag.Handle == 0 ? 1u : 2u;
            var tessellated = evaluation.Handle != 0;
            if (tessellated)
            {
                stages[stageCount++] = new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.TessellationControlBit,
                    Module = control, PName = entryPoint,
                };
                stages[stageCount++] = new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.TessellationEvaluationBit,
                    Module = evaluation, PName = entryPoint,
                };
            }
            var tessellationState = new PipelineTessellationStateCreateInfo
            {
                SType = StructureType.PipelineTessellationStateCreateInfo,
                PatchControlPoints = 3,
            };

            // Offsets follow the field order of Vertex: position, normal, texture coordinate, tangent, colour.
            var binding = new VertexInputBindingDescription(0, (uint)sizeof(Vertex), VertexInputRate.Vertex);
            var attributes = stackalloc VertexInputAttributeDescription[]
            {
                new(0, 0, Format.R32G32B32Sfloat, 0),
                new(1, 0, Format.R32G32B32Sfloat, 12),
                new(2, 0, Format.R32G32Sfloat, 24),
                new(3, 0, Format.R32G32B32A32Sfloat, 32),
                new(6, 0, Format.R8G8B8A8Unorm, 48),
                new(4, 1, Format.R32G32B32Sfloat, 0),
                new(5, 1, Format.R32G32B32Sfloat, 12),
            };
            var vertexInput = new PipelineVertexInputStateCreateInfo
            {
                SType = StructureType.PipelineVertexInputStateCreateInfo,
            };
            var uiBinding = new VertexInputBindingDescription(0, 20, VertexInputRate.Vertex);
            var uiAttributes = stackalloc VertexInputAttributeDescription[]
            {
                new(0, 0, Format.R32G32Sfloat, 0),
                new(1, 0, Format.R32G32Sfloat, 8),
                new(2, 0, Format.R8G8B8A8Unorm, 16),
            };
            var particleBinding = new VertexInputBindingDescription(0, (uint)sizeof(ParticleInstance), VertexInputRate.Instance);
            var trailBinding = new VertexInputBindingDescription(0, (uint)sizeof(Splines.TrailVertex), VertexInputRate.Vertex);
            var trailAttributes = stackalloc VertexInputAttributeDescription[]
            {
                new(0, 0, Format.R32G32B32Sfloat, 0),
                new(1, 0, Format.R32G32B32A32Sfloat, 12),
                new(2, 0, Format.R32G32Sfloat, 28),
            };
            var particleAttributes = stackalloc VertexInputAttributeDescription[]
            {
                new(0, 0, Format.R32G32B32A32Sfloat, 0),
                new(1, 0, Format.R32G32B32A32Sfloat, 16),
                new(2, 0, Format.R32G32Sfloat, 32),
                new(3, 0, Format.R32G32B32Sfloat, 40),
            };
            var lineBinding = new VertexInputBindingDescription(0, 16, VertexInputRate.Vertex);
            var lineAttributes = stackalloc VertexInputAttributeDescription[]
            {
                new(0, 0, Format.R32G32B32Sfloat, 0),
                new(1, 0, Format.R8G8B8A8Unorm, 12),
            };
            var grassBinding = new VertexInputBindingDescription(0, 16, VertexInputRate.Instance);
            var grassAttributes = stackalloc VertexInputAttributeDescription[]
            {
                new(0, 0, Format.R32G32B32Sfloat, 0),
                new(1, 0, Format.R32Uint, 12),
            };
            var instancedBindings = stackalloc VertexInputBindingDescription[]
            {
                binding,
                new(1, 24, VertexInputRate.Instance),
            };
            var instancedAttributes = stackalloc VertexInputAttributeDescription[]
            {
                new(0, 0, Format.R32G32B32Sfloat, 0),
                new(1, 0, Format.R32G32B32Sfloat, 12),
                new(2, 0, Format.R32G32Sfloat, 24),
                new(4, 1, Format.R32G32B32A32Sfloat, 0),
                new(5, 1, Format.R32G32Sfloat, 16),
            };
            var motionBindings = stackalloc VertexInputBindingDescription[]
            {
                binding,
                new(1, (uint)sizeof(Vertex), VertexInputRate.Vertex),
            };
            if (options.VertexInput is VertexInput.FullWithPreviousPosition or VertexInput.FullWithPreviousSurface)
            {
                vertexInput.VertexBindingDescriptionCount = 2;
                vertexInput.PVertexBindingDescriptions = motionBindings;
                vertexInput.VertexAttributeDescriptionCount = options.VertexInput == VertexInput.FullWithPreviousSurface ? 7u : 6u;
                vertexInput.PVertexAttributeDescriptions = attributes;
            }
            else if (options.VertexInput is VertexInput.InstancedMesh or VertexInput.InstancedMeshPositionOnly)
            {
                vertexInput.VertexBindingDescriptionCount = 2;
                vertexInput.PVertexBindingDescriptions = instancedBindings;
                if (options.VertexInput == VertexInput.InstancedMesh)
                {
                    vertexInput.VertexAttributeDescriptionCount = 5;
                    vertexInput.PVertexAttributeDescriptions = instancedAttributes;
                }
                else
                {
                    // Position only: reuse the slot of the texture coordinate for it, ahead of the instance attributes.
                    instancedAttributes[2] = instancedAttributes[0];
                    vertexInput.VertexAttributeDescriptionCount = 3;
                    vertexInput.PVertexAttributeDescriptions = instancedAttributes + 2;
                }
            }
            else if (options.VertexInput is VertexInput.WorldTextInstance or VertexInput.SpriteInstance or VertexInput.ShadowEdge2D)
            {
                // Only vec4 fields, in shader location order.
                var stride = (uint)(options.VertexInput switch
                {
                    VertexInput.SpriteInstance => sizeof(SpriteInstance),
                    VertexInput.ShadowEdge2D => sizeof(ShadowEdge2D),
                    _ => sizeof(WorldTextBatcher.GlyphInstance),
                });
                var fields = stride / 16;
                var glyphBinding = new VertexInputBindingDescription(0, stride, VertexInputRate.Instance);
                var glyphAttributes = stackalloc VertexInputAttributeDescription[(int)fields];
                for (uint location = 0; location < fields; location++)
                    glyphAttributes[location] = new(location, 0, Format.R32G32B32A32Sfloat, location * 16);
                vertexInput.VertexBindingDescriptionCount = 1;
                vertexInput.PVertexBindingDescriptions = &glyphBinding;
                vertexInput.VertexAttributeDescriptionCount = fields;
                vertexInput.PVertexAttributeDescriptions = glyphAttributes;
            }
            else if (options.VertexInput == VertexInput.SpriteSkin)
            {
                var skinBinding = new VertexInputBindingDescription(0, (uint)sizeof(SpriteSkinVertex), VertexInputRate.Vertex);
                var skinAttributes = stackalloc VertexInputAttributeDescription[]
                {
                    new(0, 0, Format.R32G32Sfloat, 0), new(1, 0, Format.R32G32Sfloat, 8), new(2, 0, Format.R8G8B8A8Uint, 16),
                    new(3, 0, Format.R16G16B16A16Unorm, 20), new(4, 0, Format.R32Uint, 28),
                };
                vertexInput.VertexBindingDescriptionCount = 1;
                vertexInput.PVertexBindingDescriptions = &skinBinding;
                vertexInput.VertexAttributeDescriptionCount = 5;
                vertexInput.PVertexAttributeDescriptions = skinAttributes;
            }
            else if (options.VertexInput == VertexInput.GrassInstance)
            {
                vertexInput.VertexBindingDescriptionCount = 1;
                vertexInput.PVertexBindingDescriptions = &grassBinding;
                vertexInput.VertexAttributeDescriptionCount = 2;
                vertexInput.PVertexAttributeDescriptions = grassAttributes;
            }
            else if (options.VertexInput == VertexInput.GrassFieldInstance)
            {
                var bladeBinding = new VertexInputBindingDescription(0, 24, VertexInputRate.Instance);
                var bladeAttributes = stackalloc VertexInputAttributeDescription[]
                {
                    new(0, 0, Format.R32G32B32Sfloat, 0),
                    new(1, 0, Format.R32Uint, 12),
                    new(2, 0, Format.R32Uint, 16),
                    new(3, 0, Format.R32Uint, 20),
                };
                vertexInput.VertexBindingDescriptionCount = 1;
                vertexInput.PVertexBindingDescriptions = &bladeBinding;
                vertexInput.VertexAttributeDescriptionCount = 4;
                vertexInput.PVertexAttributeDescriptions = bladeAttributes;
            }
            else if (options.VertexInput == VertexInput.DebugLine)
            {
                vertexInput.VertexBindingDescriptionCount = 1;
                vertexInput.PVertexBindingDescriptions = &lineBinding;
                vertexInput.VertexAttributeDescriptionCount = 2;
                vertexInput.PVertexAttributeDescriptions = lineAttributes;
            }
            else if (options.VertexInput == VertexInput.ElectricInstance)
            {
                var electricBinding = new VertexInputBindingDescription(0, (uint)sizeof(Renderer.ElectricInstance), VertexInputRate.Instance);
                var electricAttributes = stackalloc VertexInputAttributeDescription[]
                {
                    new(0, 0, Format.R32G32B32A32Sfloat, 0),
                    new(1, 0, Format.R32G32B32A32Sfloat, 16),
                    new(2, 0, Format.R32G32B32A32Sfloat, 32),
                };
                vertexInput.VertexBindingDescriptionCount = 1;
                vertexInput.PVertexBindingDescriptions = &electricBinding;
                vertexInput.VertexAttributeDescriptionCount = 3;
                vertexInput.PVertexAttributeDescriptions = electricAttributes;
            }
            else if (options.VertexInput == VertexInput.Trail)
            {
                vertexInput.VertexBindingDescriptionCount = 1;
                vertexInput.PVertexBindingDescriptions = &trailBinding;
                vertexInput.VertexAttributeDescriptionCount = 3;
                vertexInput.PVertexAttributeDescriptions = trailAttributes;
            }
            else if (options.VertexInput == VertexInput.ParticleInstance)
            {
                vertexInput.VertexBindingDescriptionCount = 1;
                vertexInput.PVertexBindingDescriptions = &particleBinding;
                vertexInput.VertexAttributeDescriptionCount = 4;
                vertexInput.PVertexAttributeDescriptions = particleAttributes;
            }
            else if (options.VertexInput == VertexInput.ImGui)
            {
                vertexInput.VertexBindingDescriptionCount = 1;
                vertexInput.PVertexBindingDescriptions = &uiBinding;
                vertexInput.VertexAttributeDescriptionCount = 3;
                vertexInput.PVertexAttributeDescriptions = uiAttributes;
            }
            else if (options.VertexInput != VertexInput.None)
            {
                vertexInput.VertexBindingDescriptionCount = 1;
                vertexInput.PVertexBindingDescriptions = &binding;
                vertexInput.VertexAttributeDescriptionCount = options.VertexInput switch
                {
                    VertexInput.Full => 5u,
                    VertexInput.PositionNormalUvColor or VertexInput.Surface => 4u,
                    VertexInput.PositionNormalUv => 3u,
                    _ => 1u,
                };
                vertexInput.PVertexAttributeDescriptions = attributes;
                if (options.VertexInput == VertexInput.PositionNormalUvColor) attributes[3] = attributes[4];
                if (options.VertexInput is VertexInput.PositionUv or VertexInput.PositionTangent)
                {
                    attributes[1] = attributes[options.VertexInput == VertexInput.PositionUv ? 2 : 3];
                    vertexInput.VertexAttributeDescriptionCount = 2;
                }
            }

            var depthStencil = new PipelineDepthStencilStateCreateInfo
            {
                SType = StructureType.PipelineDepthStencilStateCreateInfo,
                DepthTestEnable = options.DepthCompare is not null,
                DepthWriteEnable = options.DepthWrite,
                DepthCompareOp = options.DepthCompare ?? CompareOp.Always,
            };
            var inputAssembly = new PipelineInputAssemblyStateCreateInfo
            {
                SType = StructureType.PipelineInputAssemblyStateCreateInfo,
                Topology = tessellated ? PrimitiveTopology.PatchList : options.Topology,
            };
            var viewportState = new PipelineViewportStateCreateInfo
            {
                SType = StructureType.PipelineViewportStateCreateInfo,
                ViewportCount = 1,
                ScissorCount = 1,
            };
            var rasterization = new PipelineRasterizationStateCreateInfo
            {
                SType = StructureType.PipelineRasterizationStateCreateInfo,
                PolygonMode = options.Wireframe ? PolygonMode.Line : PolygonMode.Fill,
                CullMode = options.CullMode,
                FrontFace = FrontFace.CounterClockwise,
                LineWidth = 1,
                // Pushes shadow casters away from the light so surfaces don't shadow themselves.
                DepthBiasEnable = options.DepthBias || options.DepthPull,
                DepthBiasConstantFactor = options.DepthPull ? -2f : 1.5f,
                DepthBiasSlopeFactor = options.DepthPull ? -1f : 2f,
            };
            var multisample = new PipelineMultisampleStateCreateInfo
            {
                SType = StructureType.PipelineMultisampleStateCreateInfo,
                RasterizationSamples = options.Samples,
            };

            var blendAttachment = new PipelineColorBlendAttachmentState
            {
                ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit
                    | ColorComponentFlags.BBit | ColorComponentFlags.ABit,
                BlendEnable = options.Blend != BlendMode.Opaque,
                ColorBlendOp = BlendOp.Add,
                AlphaBlendOp = BlendOp.Add,
                SrcColorBlendFactor = options.Blend == BlendMode.Alpha ? BlendFactor.SrcAlpha : BlendFactor.One,
                DstColorBlendFactor = options.Blend == BlendMode.Alpha ? BlendFactor.OneMinusSrcAlpha : BlendFactor.One,
                SrcAlphaBlendFactor = options.Blend == BlendMode.WeightedTransparency ? BlendFactor.Zero : BlendFactor.One,
                DstAlphaBlendFactor = options.Blend is BlendMode.Alpha or BlendMode.WeightedTransparency
                    ? BlendFactor.OneMinusSrcAlpha : BlendFactor.One,
            };
            var colorCount = options.SecondaryColorFormat is not null ? 2u : options.ColorFormat is not null ? 1u : 0u;
            var attachments = stackalloc PipelineColorBlendAttachmentState[] { blendAttachment, blendAttachment };
            var blend = new PipelineColorBlendStateCreateInfo
            {
                SType = StructureType.PipelineColorBlendStateCreateInfo,
                AttachmentCount = colorCount,
                PAttachments = attachments,
            };
            var dynamicStates = stackalloc DynamicState[] { DynamicState.Viewport, DynamicState.Scissor };
            var dynamic = new PipelineDynamicStateCreateInfo
            {
                SType = StructureType.PipelineDynamicStateCreateInfo,
                DynamicStateCount = 2,
                PDynamicStates = dynamicStates,
            };
            var colorFormats = stackalloc Format[]
            {
                options.ColorFormat ?? Format.Undefined,
                options.SecondaryColorFormat ?? Format.Undefined,
            };
            var rendering = new PipelineRenderingCreateInfo
            {
                SType = StructureType.PipelineRenderingCreateInfo,
                ColorAttachmentCount = colorCount,
                PColorAttachmentFormats = colorFormats,
                DepthAttachmentFormat = options.DepthCompare is null ? Format.Undefined : RenderTarget.DepthFormat,
            };
            var pipelineInfo = new GraphicsPipelineCreateInfo
            {
                SType = StructureType.GraphicsPipelineCreateInfo,
                PNext = &rendering,
                StageCount = stageCount,
                PTessellationState = tessellated ? &tessellationState : null,
                PStages = stages,
                PVertexInputState = &vertexInput,
                PInputAssemblyState = &inputAssembly,
                PViewportState = &viewportState,
                PRasterizationState = &rasterization,
                PMultisampleState = &multisample,
                PDepthStencilState = &depthStencil,
                PColorBlendState = &blend,
                PDynamicState = &dynamic,
                Layout = layout,
            };
            vk.CreateGraphicsPipelines(gd.Device, gd.PipelineCache, 1, in pipelineInfo, null, out var pipeline)
                .ThrowOnError("vkCreateGraphicsPipelines");
            gd.SetName(pipeline, name ?? $"Pipeline {options.VertexShader} + {options.FragmentShader ?? "none"}");
            gd.Objects.Add(pipeline, name ?? (options.FragmentShader is null ? options.VertexShader : $"{options.VertexShader} + {options.FragmentShader}"), options);
            return pipeline;
        }
        finally
        {
            SilkMarshal.Free((nint)entryPoint);
        }
    }
}
