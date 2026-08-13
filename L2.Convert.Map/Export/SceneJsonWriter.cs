using System.Text.Json;
using System.Text.Json.Serialization;

namespace L2.Convert.Map;

public static class SceneJsonWriter
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static void WriteScene(string path, MapSceneDto scene)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(scene, Options));
    }

    /// <summary>Gawric-compatible StaticMeshActor.json (UE cm positions + raw rotator).</summary>
    public static void WriteGawricStaticMeshes(string path, MapSceneDto scene)
    {
        var root = new Dictionary<string, object?>
        {
            ["x"] = scene.OriginUe?.X ?? 0,
            ["y"] = scene.OriginUe?.Y ?? 0,
            ["z"] = scene.OriginUe?.Z ?? 0,
            ["staticMeshes"] = scene.StaticMeshes.Select(a =>
            {
                var d = new Dictionary<string, object?>
                {
                    ["staticMesh"] = a.StaticMesh,
                    ["actorClass"] = a.ActorClass,
                    ["x"] = a.LocationUe.X,
                    ["y"] = a.LocationUe.Y,
                    ["z"] = a.LocationUe.Z,
                    ["pitch"] = a.Pitch,
                    ["yaw"] = a.Yaw,
                    ["roll"] = a.Roll,
                    ["name"] = a.Name,
                };
                if (Math.Abs(a.DrawScale - 1f) > 0.0001f)
                    d["scale"] = a.DrawScale;
                if (a.Skins.Count > 0)
                    d["skins"] = a.Skins;
                return d;
            }).ToList(),
        };

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(root, Options));
    }
}
