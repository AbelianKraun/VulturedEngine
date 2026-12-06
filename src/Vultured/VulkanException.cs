using Silk.NET.Vulkan;

namespace Vultured;

public sealed class VulkanException(string message) : Exception(message);

internal static class ResultExtensions
{
    public static void ThrowOnError(this Result result, string operation)
    {
        if (result != Result.Success)
            throw new VulkanException($"{operation} failed: {result}");
    }
}
