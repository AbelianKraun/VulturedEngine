namespace Vultured.Player;

internal static class PrimitiveMeshes
{
    public static MeshData PrimitiveMesh(string key) => key switch
    {
        "builtin:Cube" => MeshData.Cube(),
        "builtin:Sphere" => MeshData.Sphere(),
        "builtin:Plane" => MeshData.Plane(),
        "builtin:Cylinder" => MeshData.Cylinder(),
        "builtin:Cone" => MeshData.Cone(),
        "builtin:Capsule" => MeshData.Capsule(),
        "builtin:Conifer" => VegetationMeshes.Conifer(),
        "builtin:Broadleaf" => VegetationMeshes.Broadleaf(),
        "builtin:Bush" => VegetationMeshes.Bush(),
        _ => throw new InvalidDataException($"Unknown primitive mesh '{key}'."),
    };
}
