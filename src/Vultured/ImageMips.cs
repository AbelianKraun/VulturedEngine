using Silk.NET.Vulkan;

namespace Vultured;

internal static unsafe class ImageMips
{
    /// <summary>
    /// Fills mip levels 1 and up from level 0 by blitting, then leaves every level readable by fragment shaders.
    /// Works on all array layers at once, so it serves cube maps too.
    /// </summary>
    public static void Generate(
        Vk vk, CommandBuffer cmd, Image image, uint width, uint height, uint mips, uint layers,
        ImageLayout level0Layout, PipelineStageFlags2 level0Stage, AccessFlags2 level0Access, PipelineStageFlags2 shaderStages = PipelineStageFlags2.FragmentShaderBit)
    {
        ImageSubresourceRange Levels(uint first, uint count) => new(ImageAspectFlags.ColorBit, first, count, 0, layers);

        ImageCommands.Transition(vk, cmd, image, Levels(0, 1), level0Layout, ImageLayout.TransferSrcOptimal,
            level0Stage, level0Access, PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferReadBit);
        if (mips > 1)
            // Earlier frames may still be sampling the old contents.
            ImageCommands.Transition(vk, cmd, image, Levels(1, mips - 1), ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
                shaderStages, AccessFlags2.None,
                PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit);

        int w = (int)width, h = (int)height;
        for (uint level = 1; level < mips; level++)
        {
            int nextW = Math.Max(1, w / 2), nextH = Math.Max(1, h / 2);
            var blit = new ImageBlit
            {
                SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, level - 1, 0, layers),
                DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, level, 0, layers),
            };
            blit.SrcOffsets[1] = new Offset3D(w, h, 1);
            blit.DstOffsets[1] = new Offset3D(nextW, nextH, 1);
            vk.CmdBlitImage(cmd, image, ImageLayout.TransferSrcOptimal, image, ImageLayout.TransferDstOptimal,
                1, in blit, Filter.Linear);
            ImageCommands.Transition(vk, cmd, image, Levels(level, 1),
                ImageLayout.TransferDstOptimal, ImageLayout.TransferSrcOptimal,
                PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit,
                PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferReadBit);
            (w, h) = (nextW, nextH);
        }

        ImageCommands.Transition(vk, cmd, image, Levels(0, mips),
            ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal,
            PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferReadBit,
            shaderStages, AccessFlags2.ShaderReadBit);
    }
}
