// -----------------------------------------------------------------------------
// File: Scene/BinarySceneFile.cs
// Purpose: Compact native binary scene save/load.
//
// The .lscene format is the fast/default project format.  It preserves editor
// objects, transforms, lights, materials, textures, hierarchy, and semantic
// primitives where possible.  XML remains available for manual editing, but this
// file avoids verbose triangle XML for normal saves.
// -----------------------------------------------------------------------------

using System.IO.Compression;
using System.Text;
using LightingShowcase.CameraSystem;
using LightingShowcase.Lighting;
using LightingShowcase.Math3D;

namespace LightingShowcase.SceneGraph;

/// <summary>Saves and loads the compact Lighting Showcase binary scene format.</summary>
public sealed class BinarySceneSaveOptions
{
    /// <summary>Embed decoded RGBA texture pixels in the scene file.</summary>
    public bool EmbedTexturePixels { get; init; } = true;

    /// <summary>Resolves a texture to a path relative to the scene file when pixels are external.</summary>
    public Func<TextureMap, string?>? TexturePathResolver { get; init; }
}

public static class BinarySceneFile
{
    private const string Magic = "LSCN";
    private const int Version = 17;

    private enum GeometryKind : byte
    {
        None = 0,
        Cuboid = 1,
        Rectangle = 2,
        ReadyMadePrimitive = 3,
        Mesh = 4
    }

    /// <summary>Saves the scene to a binary scene file with default options.</summary>
    public static void Save(Scene scene, string filePath) =>
        Save(scene, filePath, new BinarySceneSaveOptions());

    /// <summary>Saves the scene to a compressed binary scene file through a temporary file.</summary>
    public static void Save(Scene scene, string filePath, BinarySceneSaveOptions options)
    {
        if (scene == null) throw new ArgumentNullException(nameof(scene));
        if (options == null) throw new ArgumentNullException(nameof(options));
        if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("A save path is required.", nameof(filePath));

        string fullPath = Path.GetFullPath(filePath);
        string directory = Path.GetDirectoryName(fullPath) ?? Environment.CurrentDirectory;
        Directory.CreateDirectory(directory);

        // Write beside the destination and replace it only after the complete
        // scene has been flushed. A cancelled/crashed save therefore cannot
        // destroy the previous good file.
        string temporaryPath = Path.Combine(
            directory,
            $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            using (FileStream stream = new(
                       temporaryPath,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None,
                       bufferSize: 1024 * 1024,
                       options: FileOptions.SequentialScan))
            {
                // Keep the header writer's lifetime separate from the compressed body.
                using (BinaryWriter headerWriter = new(stream, Encoding.UTF8, leaveOpen: true))
                {
                    headerWriter.Write(Magic);
                    headerWriter.Write(Version);
                    headerWriter.Flush();
                }

                // SmallestSize made embedded-texture scenes appear to hang. The
                // fast mode still compresses the binary scene while keeping save
                // latency predictable for interactive editor use.
                using (DeflateStream compressedBody = new(stream, CompressionLevel.Fastest, leaveOpen: true))
                using (BinaryWriter writer = new(compressedBody, Encoding.UTF8, leaveOpen: true))
                {
                    writer.Write(scene.Description ?? string.Empty);

                    TextureWriteTable textureTable = TextureWriteTable.Build(scene);
                    MaterialWriteTable materialTable = MaterialWriteTable.Build(scene, textureTable);
                    WriteTextureTable(writer, textureTable, options);
                    WriteMaterialTable(writer, materialTable, textureTable);

                    writer.Write(scene.Lights.Count);
                    foreach (SceneLight light in scene.Lights)
                        WriteLight(writer, light);

                    writer.Write(scene.ObjectGroups.Count);
                    foreach (SceneObjectGroup group in scene.ObjectGroups)
                        WriteObject(writer, group, textureTable, materialTable);

                    writer.Write(scene.MaterialLibrary.Count);
                    foreach (SceneMaterialEntry entry in scene.MaterialLibrary)
                    {
                        writer.Write(entry.Name ?? string.Empty);
                        WriteMaterial(writer, entry.Material, textureTable);
                    }

                    writer.Write(scene.StudioCameras.Count);
                    foreach (SceneCamera camera in scene.StudioCameras)
                    {
                        writer.Write(camera.Id);
                        writer.Write(camera.Name ?? string.Empty);
                        WriteVec3(writer, camera.Definition.Position);
                        WriteVec3(writer, camera.Definition.Target);
                        WriteVec3(writer, camera.Definition.Up);
                        writer.Write(camera.Definition.FieldOfViewDegrees);
                        writer.Write(camera.Definition.NearPlane);
                        writer.Write(camera.Definition.FarPlane);
                    }

                    writer.Write(scene.StudioShots.Count);
                    foreach (StudioShot shot in scene.StudioShots)
                    {
                        writer.Write(shot.Name ?? string.Empty);
                        writer.Write(shot.CameraId);
                        writer.Write(shot.FrameCount);
                        writer.Write((byte)shot.Move);
                        writer.Write(shot.MoveAmount);
                    }

                    writer.Write(scene.MotionTracks.Count);
                    foreach (MotionTrack track in scene.MotionTracks)
                    {
                        writer.Write(track.ObjectId);
                        writer.Write(track.Keys.Count);
                        foreach (MotionKeyframe key in track.Keys)
                        {
                            writer.Write(key.Frame);
                            WriteVec3(writer, key.Position);
                            WriteVec3(writer, key.Rotation);
                            WriteVec3(writer, key.Scale);
                        }
                    }

                    writer.Write(scene.MovieSettings.Fps);
                    writer.Write(scene.MovieSettings.Width);
                    writer.Write(scene.MovieSettings.Height);
                    writer.Write((byte)scene.MovieSettings.Backend);
                    writer.Write(scene.MovieSettings.Samples);
                    writer.Write(scene.MovieSettings.Bounces);
                    writer.Write(scene.MovieSettings.Exposure);
                    writer.Write(scene.MovieSettings.OutputName ?? string.Empty);
                    writer.Write(scene.MotionScript ?? string.Empty);

                    writer.Flush();
                }

                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                try { File.Delete(temporaryPath); }
                catch { }
            }
        }
    }

    /// <summary>Loads a binary scene file into the scene and returns its description.</summary>
    public static string LoadIntoScene(Scene scene, string filePath)
    {
        if (scene == null) throw new ArgumentNullException(nameof(scene));
        if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("A load path is required.", nameof(filePath));

        using FileStream stream = File.OpenRead(filePath);
        using BinaryReader headerReader = new(stream, Encoding.UTF8, leaveOpen: true);

        string magic = headerReader.ReadString();
        if (!string.Equals(magic, Magic, StringComparison.Ordinal))
            throw new InvalidDataException("This is not a Lighting Showcase binary scene file.");

        int version = headerReader.ReadInt32();
        if (version < 1 || version > Version)
            throw new InvalidDataException($"Unsupported Lighting Showcase binary scene version: {version}.");

        Stream bodyStream = version >= 3
            ? new DeflateStream(stream, CompressionMode.Decompress, leaveOpen: true)
            : stream;

        using BinaryReader reader = version >= 3
            ? new BinaryReader(bodyStream, Encoding.UTF8, leaveOpen: false)
            : headerReader;

        scene.Clear();
        string description = reader.ReadString();
        TextureReadTable? textureTable = version >= 2 ? ReadTextureTable(reader, filePath, version) : null;
        MaterialReadTable? materialTable = version >= 3 ? ReadMaterialTable(reader, textureTable, version) : null;

        int lightCount = reader.ReadInt32();
        for (int i = 0; i < lightCount; i++)
            scene.Lights.Add(ReadLight(reader, version));

        int objectCount = reader.ReadInt32();
        for (int i = 0; i < objectCount; i++)
            ReadObject(reader, scene, parent: null, sceneFilePath: filePath, version: version, textureTable: textureTable, materialTable: materialTable);

        if (version >= 14)
        {
            int libraryCount = reader.ReadInt32();
            for (int i = 0; i < libraryCount; i++)
            {
                string name = reader.ReadString();
                Material material = ReadMaterial(reader, filePath, version, textureTable);
                scene.MaterialLibrary.Add(new SceneMaterialEntry(name, material));
            }
        }

        if (version >= 15)
        {
            int cameraCount = reader.ReadInt32();
            for (int i = 0; i < cameraCount; i++)
            {
                int id = reader.ReadInt32();
                string name = reader.ReadString();
                CameraDefinition definition = new()
                {
                    Position = ReadVec3(reader),
                    Target = ReadVec3(reader),
                    Up = ReadVec3(reader),
                    FieldOfViewDegrees = reader.ReadDouble(),
                    NearPlane = reader.ReadDouble(),
                    FarPlane = reader.ReadDouble()
                };
                scene.AddLoadedStudioCamera(new SceneCamera(id, name, definition));
            }

            int shotCount = reader.ReadInt32();
            for (int i = 0; i < shotCount; i++)
            {
                scene.StudioShots.Add(new StudioShot(
                    reader.ReadString(),
                    reader.ReadInt32(),
                    reader.ReadInt32(),
                    (StudioShotMove)reader.ReadByte(),
                    reader.ReadDouble()));
            }

            int trackCount = reader.ReadInt32();
            for (int i = 0; i < trackCount; i++)
            {
                MotionTrack track = new(reader.ReadInt32());
                int keyCount = reader.ReadInt32();
                List<MotionKeyframe> keys = new(keyCount);
                for (int k = 0; k < keyCount; k++)
                {
                    keys.Add(new MotionKeyframe(
                        reader.ReadInt32(),
                        ReadVec3(reader),
                        ReadVec3(reader),
                        ReadVec3(reader)));
                }
                if (version == 15)
                    keys = MotionTrack.ToRelative(keys);
                foreach (MotionKeyframe key in keys)
                    track.AddKey(key);
                scene.MotionTracks.Add(track);
            }
            scene.PruneMotionTracks();

            scene.MovieSettings = new MovieSettings
            {
                Fps = reader.ReadInt32(),
                Width = reader.ReadInt32(),
                Height = reader.ReadInt32(),
                Backend = (RenderBackend)reader.ReadByte(),
                Samples = reader.ReadInt32(),
                Bounces = reader.ReadInt32(),
                Exposure = reader.ReadDouble(),
                OutputName = reader.ReadString()
            };
            scene.MotionScript = version >= 17 ? reader.ReadString() : string.Empty;
        }

        if (version >= 15 && !string.IsNullOrWhiteSpace(scene.MotionScript))
        {
            try
            {
                scene.ExpandMotionScript();
            }
            catch (MotionScriptException)
            {
                // A broken embedded script must never break loading: keep the
                // stored tracks. The script editor surfaces the error on Apply.
            }
        }

        scene.RebuildWorldGeometry();
        return string.IsNullOrWhiteSpace(description) ? $"Binary scene: {Path.GetFileName(filePath)}" : description;
    }

    /// <summary>Writes one scene light to the binary writer.</summary>
    private static void WriteLight(BinaryWriter writer, SceneLight light)
    {
        writer.Write(light.Id ?? string.Empty);
        WriteVec3(writer, light.Position);
        WriteVec3(writer, light.Color);
        writer.Write(light.Intensity);
        writer.Write(light.Enabled);
        writer.Write((byte)light.Kind);
        WriteVec3(writer, light.Direction);
        writer.Write(light.Range);
        writer.Write(light.InnerConeAngle);
        writer.Write(light.OuterConeAngle);
    }

    /// <summary>Reads one scene light from the binary reader.</summary>
    private static SceneLight ReadLight(BinaryReader reader, int version)
    {
        string id = reader.ReadString();
        Vec3 position = ReadVec3(reader);
        Vec3 color = ReadVec3(reader);
        double intensity = reader.ReadDouble();
        bool enabled = reader.ReadBoolean();
        if (version < 4)
            return new SceneLight(id, position, color, intensity, enabled);

        SceneLightKind kind = (SceneLightKind)reader.ReadByte();
        Vec3 direction = ReadVec3(reader);
        double range = reader.ReadDouble();
        double innerConeAngle = reader.ReadDouble();
        double outerConeAngle = reader.ReadDouble();
        return new SceneLight(id, position, color, intensity, enabled, kind, direction, range, innerConeAngle, outerConeAngle);
    }

    /// <summary>Writes an object group with its geometry and children to the binary writer.</summary>
    private static void WriteObject(BinaryWriter writer, SceneObjectGroup group, TextureWriteTable textureTable, MaterialWriteTable materialTable)
    {
        writer.Write(group.Id);
        writer.Write(group.Name ?? string.Empty);
        writer.Write(group.IsSelectable);
        writer.Write(group.PrimitiveKind ?? string.Empty);
        writer.Write(group.PrimitiveSourceName ?? string.Empty);
        WritePrimitiveParameters(writer, group);
        WriteVec3(writer, group.Position);
        WriteVec3(writer, group.Rotation);
        WriteVec3(writer, group.Scale);
        WriteOptionalMaterial(writer, group.ColorOverride, textureTable, materialTable);

        List<GeometryRecord> records = CreateGeometryRecords(group).ToList();
        writer.Write(records.Count);
        foreach (GeometryRecord record in records)
            WriteGeometryRecord(writer, record, textureTable, materialTable);

        WriteLogicalFaceGroups(writer, group);

        writer.Write(group.Children.Count);
        foreach (SceneObjectGroup child in group.Children)
            WriteObject(writer, child, textureTable, materialTable);
    }

    /// <summary>Writes the primitive parameters of an object group.</summary>
    private static void WritePrimitiveParameters(BinaryWriter writer, SceneObjectGroup group)
    {
        writer.Write(group.PrimitiveParameters.Count);
        foreach (KeyValuePair<string, double> parameter in group.PrimitiveParameters.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            writer.Write(parameter.Key);
            writer.Write(parameter.Value);
        }
    }

    /// <summary>Reads primitive parameters, keeping only finite values with non-empty keys.</summary>
    private static Dictionary<string, double> ReadPrimitiveParameters(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        Dictionary<string, double> parameters = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < count; i++)
        {
            string key = reader.ReadString();
            double value = reader.ReadDouble();
            if (!string.IsNullOrWhiteSpace(key) && double.IsFinite(value))
                parameters[key] = value;
        }
        return parameters;
    }

    /// <summary>Writes explicit mesh logical-face topology, skipping reconstructible primitives.</summary>
    private static void WriteLogicalFaceGroups(BinaryWriter writer, SceneObjectGroup group)
    {
        // Procedural primitives can reconstruct their authored polygon topology
        // deterministically, so only persist explicit mesh topology.
        IReadOnlyList<int[]> groups = !group.HasParametricPrimitive && HasValidLogicalFacePartition(group)
            ? group.LogicalFaceTriangleGroups
            : Array.Empty<int[]>();
        writer.Write(groups.Count);
        foreach (int[] face in groups)
        {
            writer.Write(face.Length);
            foreach (int triangleIndex in face)
                writer.Write(triangleIndex);
        }
    }

    /// <summary>Reads logical-face triangle groups into the object group.</summary>
    private static void ReadLogicalFaceGroups(BinaryReader reader, SceneObjectGroup group)
    {
        int faceCount = reader.ReadInt32();
        if (faceCount < 0 || faceCount > 10_000_000)
            throw new InvalidDataException("Invalid logical face count.");

        List<int[]> groups = new(faceCount);
        for (int faceIndex = 0; faceIndex < faceCount; faceIndex++)
        {
            int triangleCount = reader.ReadInt32();
            if (triangleCount <= 0 || triangleCount > Math.Max(1, group.LocalTriangles.Count))
                throw new InvalidDataException("Invalid logical face triangle count.");
            int[] indices = new int[triangleCount];
            for (int i = 0; i < triangleCount; i++)
                indices[i] = reader.ReadInt32();
            groups.Add(indices);
        }
        group.SetLogicalFaceTriangleGroups(groups);
    }

    /// <summary>Returns true when the face groups partition the local triangles exactly once.</summary>
    private static bool HasValidLogicalFacePartition(SceneObjectGroup group)
    {
        if (!group.HasLogicalFaceTopology || group.LocalTriangles.Count == 0)
            return false;
        bool[] covered = new bool[group.LocalTriangles.Count];
        foreach (int[] face in group.LogicalFaceTriangleGroups)
        {
            if (face.Length == 0)
                return false;
            foreach (int triangleIndex in face)
            {
                if (triangleIndex < 0 || triangleIndex >= covered.Length || covered[triangleIndex])
                    return false;
                covered[triangleIndex] = true;
            }
        }
        return covered.All(value => value);
    }

    /// <summary>Reads an object group with its geometry and children into the scene.</summary>
    private static SceneObjectGroup ReadObject(BinaryReader reader, Scene scene, SceneObjectGroup? parent, string sceneFilePath, int version, TextureReadTable? textureTable, MaterialReadTable? materialTable)
    {
        int id = version >= 15 ? reader.ReadInt32() : -1;
        string name = reader.ReadString();
        bool selectable = reader.ReadBoolean();
        string primitiveKind = reader.ReadString();
        string primitiveSourceName = reader.ReadString();
        Dictionary<string, double> primitiveParameters = version >= 6 ? ReadPrimitiveParameters(reader) : new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        Vec3 position = ReadVec3(reader);
        Vec3 rotation = ReadVec3(reader);
        Vec3 scale = ReadVec3(reader);
        Material? colorOverride = ReadOptionalMaterial(reader, sceneFilePath, version, textureTable, materialTable);

        SceneObjectGroup group = id >= 0
            ? scene.AddImportedGroup(id, name, selectable)
            : scene.AddImportedGroup(name, selectable);
        if (parent != null)
        {
            scene.ObjectGroups.Remove(group);
            parent.AddChild(group);
        }

        if (!string.IsNullOrWhiteSpace(primitiveKind))
            group.PrimitiveKind = primitiveKind;
        if (!string.IsNullOrWhiteSpace(primitiveSourceName))
            group.PrimitiveSourceName = primitiveSourceName;
        foreach (KeyValuePair<string, double> parameter in primitiveParameters)
            group.PrimitiveParameters[parameter.Key] = parameter.Value;
        group.ColorOverride = colorOverride;

        int geometryCount = reader.ReadInt32();
        for (int i = 0; i < geometryCount; i++)
            ReadGeometryRecord(reader, scene, group, sceneFilePath, version, textureTable, materialTable);

        if (version >= 12)
            ReadLogicalFaceGroups(reader, group);

        int childCount = reader.ReadInt32();
        for (int i = 0; i < childCount; i++)
            ReadObject(reader, scene, group, sceneFilePath, version, textureTable, materialTable);

        if (group.PrimitiveParameters.Count > 0 && group.Children.Count == 0)
            scene.RebuildPrimitiveShadowGeometry(group);

        group.RecalculatePivot();
        group.Position = position;
        group.Rotation = rotation;
        group.Scale = scale;
        return group;
    }

    /// <summary>Creates compact geometry records for an object group from its triangles.</summary>
    private static IEnumerable<GeometryRecord> CreateGeometryRecords(SceneObjectGroup group)
    {
        if (group.LocalTriangles.Count == 0)
            yield break;

        // Logical-face metadata refers to the exact local triangle ordering. Do
        // not canonicalize an edited mesh back into cuboid/rectangle components
        // while saving, because that would invalidate those face indices.
        if (!group.HasParametricPrimitive && HasValidLogicalFacePartition(group))
        {
            yield return GeometryRecord.Mesh(group.LocalTriangles);
            yield break;
        }

        if (!string.IsNullOrWhiteSpace(group.PrimitiveKind) &&
            !string.Equals(group.PrimitiveKind, "rectangle", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(group.PrimitiveKind, "cuboid", StringComparison.OrdinalIgnoreCase))
        {
            yield return GeometryRecord.ReadyMade(group.PrimitiveKind!, group.PrimitiveSourceName, RepresentativeMaterial(group));
            yield break;
        }

        List<List<Triangle>> components = FindConnectedTriangleComponents(group.LocalTriangles);
        foreach (List<Triangle> component in components)
        {
            if (TryCreateCuboidRecord(component, out GeometryRecord cuboid))
            {
                yield return cuboid;
                continue;
            }

            if (TryCreateRectangleRecord(component, out GeometryRecord rectangle))
            {
                yield return rectangle;
                continue;
            }

            yield return GeometryRecord.Mesh(component);
        }
    }

    /// <summary>Writes one geometry record according to its geometry kind.</summary>
    private static void WriteGeometryRecord(BinaryWriter writer, GeometryRecord record, TextureWriteTable textureTable, MaterialWriteTable materialTable)
    {
        writer.Write((byte)record.Kind);
        writer.Write(record.Name ?? string.Empty);

        switch (record.Kind)
        {
            case GeometryKind.Cuboid:
                WriteVec3(writer, record.Min);
                WriteVec3(writer, record.Max);
                WriteMaterialRef(writer, record.Material ?? new Material(new Vec3(0.78, 0.76, 0.72)), materialTable);
                break;
            case GeometryKind.Rectangle:
                WriteVec3(writer, record.P0);
                WriteVec3(writer, record.P1);
                WriteVec3(writer, record.P2);
                WriteVec3(writer, record.P3);
                WriteMaterialRef(writer, record.Material ?? new Material(new Vec3(0.78, 0.76, 0.72)), materialTable);
                break;
            case GeometryKind.ReadyMadePrimitive:
                writer.Write(record.PrimitiveKind ?? string.Empty);
                writer.Write(record.PrimitiveSourceName ?? string.Empty);
                WriteMaterialRef(writer, record.Material ?? new Material(new Vec3(0.78, 0.76, 0.72)), materialTable);
                break;
            case GeometryKind.Mesh:
                WriteIndexedMesh(writer, record.Triangles, materialTable);
                break;
        }
    }

    /// <summary>Reads one geometry record and adds its triangles to the object group.</summary>
    private static void ReadGeometryRecord(BinaryReader reader, Scene scene, SceneObjectGroup group, string sceneFilePath, int version, TextureReadTable? textureTable, MaterialReadTable? materialTable)
    {
        GeometryKind kind = (GeometryKind)reader.ReadByte();
        _ = reader.ReadString(); // reserved per-part name for future object browser support

        switch (kind)
        {
            case GeometryKind.Cuboid:
            {
                Vec3 min = ReadVec3(reader);
                Vec3 max = ReadVec3(reader);
                Material material = ReadMaterialOrRef(reader, sceneFilePath, version, textureTable, materialTable);
                AddBox(group, min, max, material);
                group.PrimitiveKind ??= "cuboid";
                break;
            }
            case GeometryKind.Rectangle:
            {
                Vec3 p0 = ReadVec3(reader);
                Vec3 p1 = ReadVec3(reader);
                Vec3 p2 = ReadVec3(reader);
                Vec3 p3 = ReadVec3(reader);
                Material material = ReadMaterialOrRef(reader, sceneFilePath, version, textureTable, materialTable);
                AddQuad(group, p0, p1, p2, p3, material);
                group.PrimitiveKind ??= "rectangle";
                break;
            }
            case GeometryKind.ReadyMadePrimitive:
            {
                string primitiveKind = reader.ReadString();
                string sourceName = reader.ReadString();
                Material material = ReadMaterialOrRef(reader, sceneFilePath, version, textureTable, materialTable);
                string readyMadeName = ObjectLibraryRegistry.ReadyMadeNameForPrimitiveKind(primitiveKind, sourceName);
                SceneObjectGroup temporary = ObjectLibraryRegistry.Insert(scene, new SceneMaterials(), readyMadeName);
                // Restore the complete authored material, including base-color
                // texture/PBR values. ApplyColor() intentionally changes only the
                // color factor and would discard a saved texture on procedural objects.
                temporary.ApplyMaterial(material);
                scene.ObjectGroups.Remove(temporary);
                foreach (Triangle tri in temporary.LocalTriangles)
                    group.AddTriangle(tri.A, tri.B, tri.C, tri.UvA, tri.UvB, tri.UvC, tri.Material);
                foreach (SceneObjectGroup child in temporary.Children.ToList())
                {
                    temporary.RemoveChild(child);
                    group.AddChild(child);
                }
                group.PrimitiveKind = string.IsNullOrWhiteSpace(primitiveKind) ? ObjectLibraryRegistry.PrimitiveKindForReadyMade(readyMadeName) : primitiveKind;
                group.PrimitiveSourceName = readyMadeName;
                break;
            }
            case GeometryKind.Mesh:
            {
                if (version >= 3)
                    ReadIndexedMesh(reader, group, materialTable, version);
                else
                {
                    int triangleCount = reader.ReadInt32();
                    for (int i = 0; i < triangleCount; i++)
                        ReadTriangle(reader, group, sceneFilePath, version, textureTable);
                }
                break;
            }
            default:
                throw new InvalidDataException($"Unknown binary geometry record kind: {kind}.");
        }
    }

    private readonly record struct MeshVertex(Vec3 Position, Vec2 Uv, Vec3 Normal);

    /// <summary>Writes triangles as a deduplicated indexed mesh with per-face material ids.</summary>
    private static void WriteIndexedMesh(BinaryWriter writer, IReadOnlyList<Triangle> triangles, MaterialWriteTable materialTable)
    {
        Dictionary<string, int> indexByVertex = new(StringComparer.Ordinal);
        List<MeshVertex> vertices = new();
        List<(int A, int B, int C, int MaterialId)> faces = new(triangles.Count);

        foreach (Triangle triangle in triangles)
        {
            int a = AddMeshVertex(vertices, indexByVertex, triangle.A, triangle.UvA, triangle.NormalA);
            int b = AddMeshVertex(vertices, indexByVertex, triangle.B, triangle.UvB, triangle.NormalB);
            int c = AddMeshVertex(vertices, indexByVertex, triangle.C, triangle.UvC, triangle.NormalC);
            faces.Add((a, b, c, materialTable.IdFor(triangle.Material)));
        }

        writer.Write(vertices.Count);
        foreach (MeshVertex vertex in vertices)
        {
            WriteVec3Single(writer, vertex.Position);
            WriteVec2Single(writer, vertex.Uv);
            WriteVec3Single(writer, vertex.Normal);
        }

        writer.Write(faces.Count);
        foreach ((int a, int b, int c, int materialId) in faces)
        {
            WriteCompactInt(writer, a);
            WriteCompactInt(writer, b);
            WriteCompactInt(writer, c);
            WriteCompactInt(writer, materialId);
        }
    }

    /// <summary>Reads an indexed mesh and adds its faces to the object group.</summary>
    private static void ReadIndexedMesh(BinaryReader reader, SceneObjectGroup group, MaterialReadTable? materialTable, int version)
    {
        int vertexCount = reader.ReadInt32();
        MeshVertex[] vertices = new MeshVertex[Math.Max(0, vertexCount)];
        for (int i = 0; i < vertices.Length; i++)
        {
            Vec3 position = ReadVec3Single(reader);
            Vec2 uv = ReadVec2Single(reader);
            Vec3 normal = version >= 8 ? ReadVec3Single(reader) : Vec3.Zero;
            vertices[i] = new MeshVertex(position, uv, normal);
        }

        int faceCount = reader.ReadInt32();
        for (int i = 0; i < faceCount; i++)
        {
            int ia = ReadCompactInt(reader);
            int ib = ReadCompactInt(reader);
            int ic = ReadCompactInt(reader);
            int materialId = ReadCompactInt(reader);
            if ((uint)ia >= vertices.Length || (uint)ib >= vertices.Length || (uint)ic >= vertices.Length)
                throw new InvalidDataException("Mesh index is outside the vertex table.");

            Material material = materialTable?.ById(materialId) ?? new Material(new Vec3(0.78, 0.76, 0.72));
            MeshVertex a = vertices[ia];
            MeshVertex b = vertices[ib];
            MeshVertex c = vertices[ic];
            if (version >= 8)
                group.AddTriangle(a.Position, b.Position, c.Position, a.Uv, b.Uv, c.Uv, a.Normal, b.Normal, c.Normal, material);
            else
                group.AddTriangle(a.Position, b.Position, c.Position, a.Uv, b.Uv, c.Uv, material);
        }
    }

    /// <summary>Adds a mesh vertex to the table or returns its existing index.</summary>
    private static int AddMeshVertex(List<MeshVertex> vertices, Dictionary<string, int> indexByVertex, Vec3 position, Vec2 uv, Vec3 normal)
    {
        string key = MeshVertexKey(position, uv, normal);
        if (indexByVertex.TryGetValue(key, out int index))
            return index;

        index = vertices.Count;
        vertices.Add(new MeshVertex(position, uv, normal));
        indexByVertex[key] = index;
        return index;
    }

    /// <summary>Builds a deduplication key from a vertex position, UV, and normal.</summary>
    private static string MeshVertexKey(Vec3 position, Vec2 uv, Vec3 normal) =>
        $"{RoundKey(position.X)}|{RoundKey(position.Y)}|{RoundKey(position.Z)}|{RoundKey(uv.U)}|{RoundKey(uv.V)}|" +
        $"{RoundKey(normal.X)}|{RoundKey(normal.Y)}|{RoundKey(normal.Z)}";

    /// <summary>Formats a coordinate rounded to six decimals for vertex keys.</summary>
    private static string RoundKey(double value) => Math.Round(value, 6).ToString("G17", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Writes an integer using variable-length encoding.</summary>
    private static void WriteCompactInt(BinaryWriter writer, int value)
    {
        uint unsigned = (uint)value;
        while (unsigned >= 0x80)
        {
            writer.Write((byte)(unsigned | 0x80));
            unsigned >>= 7;
        }
        writer.Write((byte)unsigned);
    }

    /// <summary>Reads a variable-length encoded integer.</summary>
    private static int ReadCompactInt(BinaryReader reader)
    {
        uint result = 0;
        int shift = 0;
        while (shift < 35)
        {
            byte value = reader.ReadByte();
            result |= (uint)(value & 0x7F) << shift;
            if ((value & 0x80) == 0)
                return (int)result;
            shift += 7;
        }
        throw new InvalidDataException("Invalid compact integer in binary scene file.");
    }

    /// <summary>Writes one triangle with its material to the binary writer.</summary>
    private static void WriteTriangle(BinaryWriter writer, Triangle triangle, TextureWriteTable textureTable)
    {
        WriteVec3(writer, triangle.A);
        WriteVec3(writer, triangle.B);
        WriteVec3(writer, triangle.C);
        WriteVec2(writer, triangle.UvA);
        WriteVec2(writer, triangle.UvB);
        WriteVec2(writer, triangle.UvC);
        WriteMaterial(writer, triangle.Material, textureTable);
    }

    /// <summary>Reads one triangle with its material into the object group.</summary>
    private static void ReadTriangle(BinaryReader reader, SceneObjectGroup group, string sceneFilePath, int version, TextureReadTable? textureTable)
    {
        Vec3 a = ReadVec3(reader);
        Vec3 b = ReadVec3(reader);
        Vec3 c = ReadVec3(reader);
        Vec2 uvA = ReadVec2(reader);
        Vec2 uvB = ReadVec2(reader);
        Vec2 uvC = ReadVec2(reader);
        Material material = ReadMaterial(reader, sceneFilePath, version, textureTable);
        group.AddTriangle(a, b, c, uvA, uvB, uvC, material);
    }

    /// <summary>Writes a material preceded by a presence flag.</summary>
    private static void WriteOptionalMaterial(BinaryWriter writer, Material? material, TextureWriteTable textureTable, MaterialWriteTable materialTable)
    {
        writer.Write(material != null);
        if (material != null)
            WriteMaterialRef(writer, material, materialTable);
    }

    /// <summary>Reads a material written with a presence flag, or null when absent.</summary>
    private static Material? ReadOptionalMaterial(BinaryReader reader, string sceneFilePath, int version, TextureReadTable? textureTable, MaterialReadTable? materialTable) =>
        reader.ReadBoolean() ? ReadMaterialOrRef(reader, sceneFilePath, version, textureTable, materialTable) : null;

    /// <summary>Writes a reference to a material in the material table.</summary>
    private static void WriteMaterialRef(BinaryWriter writer, Material material, MaterialWriteTable materialTable)
    {
        WriteCompactInt(writer, materialTable.IdFor(material));
    }

    /// <summary>Reads a material table reference or a legacy inline material.</summary>
    private static Material ReadMaterialOrRef(BinaryReader reader, string sceneFilePath, int version, TextureReadTable? textureTable, MaterialReadTable? materialTable)
    {
        if (version >= 3)
            return materialTable?.ById(ReadCompactInt(reader)) ?? new Material(new Vec3(0.78, 0.76, 0.72));

        return ReadMaterial(reader, sceneFilePath, version, textureTable);
    }

    /// <summary>Writes a material with its color, PBR, and texture references.</summary>
    private static void WriteMaterial(BinaryWriter writer, Material material, TextureWriteTable textureTable)
    {
        WriteVec3(writer, material.Color);
        writer.Write(material.Emission);
        writer.Write(material.LightId ?? string.Empty);
        writer.Write(textureTable.IdFor(material.Texture));

        // Version 5 preserves the glTF/PBR material fields that can now be
        // edited from the Selection tab. Older readers will reject v5 rather
        // than silently losing these properties.
        WriteVec3(writer, material.EmissionColor);
        writer.Write(textureTable.IdFor(material.EmissiveTexture));
        writer.Write(material.Alpha);
        writer.Write(material.AlphaBlend);
        writer.Write(material.Metallic);
        writer.Write(material.Roughness);
        writer.Write(material.Transmission);
        writer.Write(textureTable.IdFor(material.MetallicRoughnessTexture));
        writer.Write(textureTable.IdFor(material.NormalTexture));

        // Version 8 preserves the remaining core glTF material controls.
        writer.Write(textureTable.IdFor(material.OcclusionTexture));
        writer.Write(material.NormalScale);
        writer.Write(material.OcclusionStrength);
        writer.Write((byte)material.AlphaMode);
        writer.Write(material.AlphaCutoff);
        writer.Write(material.DoubleSided);

        // Version 9 preserves transmission texture and the low-cost optical
        // extension parameters used by the Vulkan raster preview.
        writer.Write(textureTable.IdFor(material.TransmissionTexture));
        writer.Write(material.Ior);
        writer.Write(material.Thickness);
        WriteVec3(writer, material.AttenuationColor);
        writer.Write(material.AttenuationDistance);
        writer.Write(material.Clearcoat);
        writer.Write(material.ClearcoatRoughness);
        writer.Write(material.ClearcoatUsesTransmissionTexture);

        // Version 13 preserves the specular, sheen, anisotropy, and
        // iridescence extension parameters.
        writer.Write(material.Specular);
        WriteVec3(writer, material.SpecularColor);
        writer.Write(textureTable.IdFor(material.SpecularTexture));
        writer.Write(textureTable.IdFor(material.SpecularColorTexture));
        WriteVec3(writer, material.SheenColor);
        writer.Write(material.SheenRoughness);
        writer.Write(textureTable.IdFor(material.SheenColorTexture));
        writer.Write(textureTable.IdFor(material.SheenRoughnessTexture));
        writer.Write(material.Anisotropy);
        writer.Write(material.AnisotropyRotation);
        writer.Write(textureTable.IdFor(material.AnisotropyTexture));
        writer.Write(material.Iridescence);
        writer.Write(material.IridescenceIor);
        writer.Write(material.IridescenceThicknessMinimum);
        writer.Write(material.IridescenceThicknessMaximum);
        writer.Write(textureTable.IdFor(material.IridescenceTexture));
        writer.Write(textureTable.IdFor(material.IridescenceThicknessTexture));
    }

    /// <summary>Reads a material with version-appropriate defaults for newer fields.</summary>
    private static Material ReadMaterial(BinaryReader reader, string sceneFilePath, int version, TextureReadTable? textureTable)
    {
        Vec3 color = ReadVec3(reader);
        double emission = reader.ReadDouble();
        string lightId = reader.ReadString();
        TextureMap? texture = version >= 2
            ? textureTable?.ById(reader.ReadInt32())
            : ReadTextureV1(reader, sceneFilePath);

        if (version < 5)
            return new Material(color, emission, string.IsNullOrWhiteSpace(lightId) ? null : lightId, texture);

        Vec3 emissionColor = ReadVec3(reader);
        TextureMap? emissiveTexture = textureTable?.ById(reader.ReadInt32());
        double alpha = reader.ReadDouble();
        bool alphaBlend = reader.ReadBoolean();
        double metallic = reader.ReadDouble();
        double roughness = reader.ReadDouble();
        double transmission = reader.ReadDouble();
        TextureMap? metallicRoughnessTexture = textureTable?.ById(reader.ReadInt32());
        TextureMap? normalTexture = textureTable?.ById(reader.ReadInt32());
        TextureMap? occlusionTexture = version >= 8 ? textureTable?.ById(reader.ReadInt32()) : null;
        double normalScale = version >= 8 ? reader.ReadDouble() : 1.0;
        double occlusionStrength = version >= 8 ? reader.ReadDouble() : 1.0;
        MaterialAlphaMode alphaMode = version >= 8
            ? (MaterialAlphaMode)reader.ReadByte()
            : alphaBlend ? MaterialAlphaMode.Blend : MaterialAlphaMode.Opaque;
        double alphaCutoff = version >= 8 ? reader.ReadDouble() : 0.5;
        bool doubleSided = version >= 8 ? reader.ReadBoolean() : true;
        TextureMap? transmissionTexture = version >= 9 ? textureTable?.ById(reader.ReadInt32()) : null;
        double ior = version >= 9 ? reader.ReadDouble() : 1.5;
        double thickness = version >= 9 ? reader.ReadDouble() : 0.0;
        Vec3 attenuationColor = version >= 9 ? ReadVec3(reader) : new Vec3(1.0, 1.0, 1.0);
        double attenuationDistance = version >= 9 ? reader.ReadDouble() : 0.0;
        double clearcoat = version >= 9 ? reader.ReadDouble() : 0.0;
        double clearcoatRoughness = version >= 9 ? reader.ReadDouble() : 0.0;
        bool clearcoatUsesTransmissionTexture = version >= 9 && reader.ReadBoolean();
        double specular = version >= 13 ? reader.ReadDouble() : 1.0;
        Vec3 specularColor = version >= 13 ? ReadVec3(reader) : new Vec3(1.0, 1.0, 1.0);
        TextureMap? specularTexture = version >= 13 ? textureTable?.ById(reader.ReadInt32()) : null;
        TextureMap? specularColorTexture = version >= 13 ? textureTable?.ById(reader.ReadInt32()) : null;
        Vec3 sheenColor = version >= 13 ? ReadVec3(reader) : Vec3.Zero;
        double sheenRoughness = version >= 13 ? reader.ReadDouble() : 0.0;
        TextureMap? sheenColorTexture = version >= 13 ? textureTable?.ById(reader.ReadInt32()) : null;
        TextureMap? sheenRoughnessTexture = version >= 13 ? textureTable?.ById(reader.ReadInt32()) : null;
        double anisotropy = version >= 13 ? reader.ReadDouble() : 0.0;
        double anisotropyRotation = version >= 13 ? reader.ReadDouble() : 0.0;
        TextureMap? anisotropyTexture = version >= 13 ? textureTable?.ById(reader.ReadInt32()) : null;
        double iridescence = version >= 13 ? reader.ReadDouble() : 0.0;
        double iridescenceIor = version >= 13 ? reader.ReadDouble() : 1.3;
        double iridescenceThicknessMinimum = version >= 13 ? reader.ReadDouble() : 100.0;
        double iridescenceThicknessMaximum = version >= 13 ? reader.ReadDouble() : 400.0;
        TextureMap? iridescenceTexture = version >= 13 ? textureTable?.ById(reader.ReadInt32()) : null;
        TextureMap? iridescenceThicknessTexture = version >= 13 ? textureTable?.ById(reader.ReadInt32()) : null;

        return new Material(
            color,
            emission,
            string.IsNullOrWhiteSpace(lightId) ? null : lightId,
            texture,
            emissionColor,
            emissiveTexture,
            alpha,
            alphaBlend,
            metallic,
            roughness,
            transmission,
            metallicRoughnessTexture,
            normalTexture,
            occlusionTexture,
            normalScale,
            occlusionStrength,
            alphaMode,
            alphaCutoff,
            doubleSided,
            transmissionTexture,
            ior,
            thickness,
            attenuationColor,
            attenuationDistance,
            clearcoat,
            clearcoatRoughness,
            clearcoatUsesTransmissionTexture,
            specular,
            specularColor,
            specularTexture,
            specularColorTexture,
            sheenColor,
            sheenRoughness,
            sheenColorTexture,
            sheenRoughnessTexture,
            anisotropy,
            anisotropyRotation,
            anisotropyTexture,
            iridescence,
            iridescenceIor,
            iridescenceThicknessMinimum,
            iridescenceThicknessMaximum,
            iridescenceTexture,
            iridescenceThicknessTexture);
    }

    /// <summary>Writes the texture table records to the binary writer.</summary>
    private static void WriteTextureTable(BinaryWriter writer, TextureWriteTable textureTable, BinarySceneSaveOptions options)
    {
        writer.Write(textureTable.Textures.Count);
        foreach (TextureMap texture in textureTable.Textures)
            WriteTextureRecord(writer, texture, options);
    }

    /// <summary>Reads the texture table records into a lookup table.</summary>
    private static TextureReadTable ReadTextureTable(BinaryReader reader, string sceneFilePath, int version)
    {
        int count = reader.ReadInt32();
        TextureMap?[] textures = new TextureMap?[Math.Max(0, count)];
        for (int i = 0; i < textures.Length; i++)
            textures[i] = ReadTextureRecord(reader, sceneFilePath, version);
        return new TextureReadTable(textures);
    }

    /// <summary>Writes one texture record with addressing metadata and optional embedded pixels.</summary>
    private static void WriteTextureRecord(BinaryWriter writer, TextureMap texture, BinarySceneSaveOptions options)
    {
        string sourcePath = options.EmbedTexturePixels
            ? texture.SourcePath ?? string.Empty
            : options.TexturePathResolver?.Invoke(texture) ?? texture.SourcePath ?? string.Empty;

        writer.Write(texture.Name ?? string.Empty);
        writer.Write(texture.Width);
        writer.Write(texture.Height);
        writer.Write(sourcePath);
        writer.Write(texture.IsBuiltInChecker);
        writer.Write((int)texture.WrapU);
        writer.Write((int)texture.WrapV);
        writer.Write(texture.OffsetU);
        writer.Write(texture.OffsetV);
        writer.Write(texture.ScaleU);
        writer.Write(texture.ScaleV);
        writer.Write(texture.Rotation);

        writer.Write(options.EmbedTexturePixels);
        if (options.EmbedTexturePixels)
        {
            byte[] rgba = texture.ToRgbaBytes();
            writer.Write(rgba.Length);
            writer.Write(rgba);
        }
    }

    /// <summary>Reads one texture record, resolving embedded pixels or external files.</summary>
    private static TextureMap? ReadTextureRecord(BinaryReader reader, string sceneFilePath, int version)
    {
        string name = reader.ReadString();
        int width = Math.Max(version >= 10 ? 1 : 2, reader.ReadInt32());
        int height = Math.Max(version >= 10 ? 1 : 2, reader.ReadInt32());
        string sourcePath = reader.ReadString();
        bool checker = reader.ReadBoolean();
        TextureAddressMode wrapU = TextureAddressMode.Repeat;
        TextureAddressMode wrapV = TextureAddressMode.Repeat;
        double offsetU = 0.0;
        double offsetV = 0.0;
        double scaleU = 1.0;
        double scaleV = 1.0;
        double rotation = 0.0;
        if (version >= 7)
        {
            wrapU = ReadTextureAddressMode(reader.ReadInt32());
            wrapV = ReadTextureAddressMode(reader.ReadInt32());
            offsetU = reader.ReadDouble();
            offsetV = reader.ReadDouble();
            scaleU = reader.ReadDouble();
            scaleV = reader.ReadDouble();
            rotation = reader.ReadDouble();
        }

        if (version >= 11)
        {
            bool embeddedPixels = reader.ReadBoolean();
            if (!embeddedPixels)
                return ResolveTexture(name, width, height, sourcePath, checker, sceneFilePath, wrapU, wrapV, offsetU, offsetV, scaleU, scaleV, rotation);

            int expectedLength = checked(width * height * 4);
            int embeddedLength = reader.ReadInt32();
            if (embeddedLength != expectedLength)
                throw new InvalidDataException($"Embedded texture '{name}' has {embeddedLength} bytes; expected {expectedLength}.");
            byte[] rgba = reader.ReadBytes(embeddedLength);
            if (rgba.Length != embeddedLength)
                throw new EndOfStreamException($"Embedded texture '{name}' ended before all pixel bytes were read.");

            TextureMap embedded = TextureMap.FromRgbaBytes(name, width, height, rgba, sourcePath, checker);
            return ApplyTextureMetadata(embedded, wrapU, wrapV, offsetU, offsetV, scaleU, scaleV, rotation);
        }

        if (version >= 10)
        {
            int expectedLength = checked(width * height * 4);
            int embeddedLength = reader.ReadInt32();
            if (embeddedLength != expectedLength)
                throw new InvalidDataException($"Embedded texture '{name}' has {embeddedLength} bytes; expected {expectedLength}.");
            byte[] rgba = reader.ReadBytes(embeddedLength);
            if (rgba.Length != embeddedLength)
                throw new EndOfStreamException($"Embedded texture '{name}' ended before all pixel bytes were read.");

            TextureMap embedded = TextureMap.FromRgbaBytes(name, width, height, rgba, sourcePath, checker);
            return ApplyTextureMetadata(embedded, wrapU, wrapV, offsetU, offsetV, scaleU, scaleV, rotation);
        }

        return ResolveTexture(name, width, height, sourcePath, checker, sceneFilePath, wrapU, wrapV, offsetU, offsetV, scaleU, scaleV, rotation);
    }

    /// <summary>Reads a legacy version 1 texture record.</summary>
    private static TextureMap? ReadTextureV1(BinaryReader reader, string sceneFilePath)
    {
        if (!reader.ReadBoolean())
            return null;

        string name = reader.ReadString();
        int width = Math.Max(2, reader.ReadInt32());
        int height = Math.Max(2, reader.ReadInt32());
        string sourcePath = reader.ReadString();
        bool checker = reader.ReadBoolean();
        return ResolveTexture(name, width, height, sourcePath, checker, sceneFilePath);
    }

    /// <summary>Applies addressing and transform metadata to a texture.</summary>
    private static TextureMap ApplyTextureMetadata(
        TextureMap texture,
        TextureAddressMode wrapU,
        TextureAddressMode wrapV,
        double offsetU,
        double offsetV,
        double scaleU,
        double scaleV,
        double rotation) =>
        texture.WithAddressing(wrapU, wrapV).WithTextureTransform(offsetU, offsetV, scaleU, scaleV, rotation);

    /// <summary>Resolves a texture from a checker definition or an external file.</summary>
    private static TextureMap? ResolveTexture(
        string name,
        int width,
        int height,
        string sourcePath,
        bool checker,
        string sceneFilePath,
        TextureAddressMode wrapU = TextureAddressMode.Repeat,
        TextureAddressMode wrapV = TextureAddressMode.Repeat,
        double offsetU = 0.0,
        double offsetV = 0.0,
        double scaleU = 1.0,
        double scaleV = 1.0,
        double rotation = 0.0)
    {
        if (checker)
            return ApplyTextureMetadata(TextureMap.CreateChecker(string.IsNullOrWhiteSpace(name) ? "Built-in checker" : name, width, height), wrapU, wrapV, offsetU, offsetV, scaleU, scaleV, rotation);

        if (string.IsNullOrWhiteSpace(sourcePath))
            return null;

        string sceneDirectory = Path.GetDirectoryName(Path.GetFullPath(sceneFilePath)) ?? Environment.CurrentDirectory;
        string? candidate = TextureMap.ResolveFilePath(sourcePath, sceneDirectory);

        try
        {
            return candidate != null ? ApplyTextureMetadata(TextureMap.FromFile(candidate), wrapU, wrapV, offsetU, offsetV, scaleU, scaleV, rotation) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Converts a stored integer to a texture address mode, defaulting to repeat.</summary>
    private static TextureAddressMode ReadTextureAddressMode(int value) =>
        Enum.IsDefined(typeof(TextureAddressMode), value)
            ? (TextureAddressMode)value
            : TextureAddressMode.Repeat;

    /// <summary>Writes the material table records to the binary writer.</summary>
    private static void WriteMaterialTable(BinaryWriter writer, MaterialWriteTable materialTable, TextureWriteTable textureTable)
    {
        writer.Write(materialTable.Materials.Count);
        foreach (Material material in materialTable.Materials)
            WriteMaterial(writer, material, textureTable);
    }

    /// <summary>Reads the material table records into a lookup table.</summary>
    private static MaterialReadTable ReadMaterialTable(BinaryReader reader, TextureReadTable? textureTable, int version)
    {
        int count = reader.ReadInt32();
        Material[] materials = new Material[Math.Max(0, count)];
        for (int i = 0; i < materials.Length; i++)
            materials[i] = ReadMaterial(reader, string.Empty, version, textureTable);
        return new MaterialReadTable(materials);
    }

    private sealed class MaterialWriteTable
    {
        private readonly Dictionary<Material, int> idsByReference = new(ReferenceEqualityComparer.Instance);
        private readonly TextureWriteTable textureTable;

        public List<Material> Materials { get; } = new();

        /// <summary>Initializes a new material write table for the given texture table.</summary>
        private MaterialWriteTable(TextureWriteTable textureTable)
        {
            this.textureTable = textureTable;
        }

        /// <summary>Collects the distinct materials referenced by the scene.</summary>
        public static MaterialWriteTable Build(Scene scene, TextureWriteTable textureTable)
        {
            MaterialWriteTable table = new(textureTable);
            foreach (SceneObjectGroup group in scene.ObjectGroups)
                table.CollectGroup(group);
            return table;
        }

        /// <summary>Returns the table id for a material, adding it when first seen.</summary>
        public int IdFor(Material material)
        {
            if (idsByReference.TryGetValue(material, out int id))
                return id;

            id = Materials.Count;
            idsByReference[material] = id;
            Materials.Add(material);
            return id;
        }

        /// <summary>Collects materials from an object group and its children.</summary>
        private void CollectGroup(SceneObjectGroup group)
        {
            if (group.ColorOverride != null)
                IdFor(group.ColorOverride);
            foreach (Triangle triangle in group.LocalTriangles)
                IdFor(triangle.Material);
            foreach (SceneObjectGroup child in group.Children)
                CollectGroup(child);
        }

    }

    private sealed class MaterialReadTable
    {
        private readonly Material[] materials;

        /// <summary>Initializes a new material lookup table from the given materials.</summary>
        public MaterialReadTable(Material[] materials)
        {
            this.materials = materials;
        }

        /// <summary>Returns the material with the given id, or null when out of range.</summary>
        public Material? ById(int id) => id >= 0 && id < materials.Length ? materials[id] : null;
    }

    private sealed class TextureWriteTable
    {
        private readonly Dictionary<TextureMap, int> idsByReference = new(ReferenceEqualityComparer.Instance);

        public List<TextureMap> Textures { get; } = new();

        /// <summary>Collects the distinct textures referenced by the scene.</summary>
        public static TextureWriteTable Build(Scene scene)
        {
            TextureWriteTable table = new();
            foreach (SceneObjectGroup group in scene.ObjectGroups)
                table.CollectGroup(group);
            return table;
        }

        /// <summary>Returns the table id for a texture, adding it when first seen.</summary>
        public int IdFor(TextureMap? texture)
        {
            if (texture == null)
                return -1;

            if (idsByReference.TryGetValue(texture, out int id))
                return id;

            // Materials normally share TextureMap instances. Reference-based
            // lookup avoids recomputing a full pixel hash for every triangle.
            id = Textures.Count;
            idsByReference[texture] = id;
            Textures.Add(texture);
            return id;
        }

        /// <summary>Collects textures from an object group and its children.</summary>
        private void CollectGroup(SceneObjectGroup group)
        {
            CollectMaterial(group.ColorOverride);
            foreach (Triangle triangle in group.LocalTriangles)
                CollectMaterial(triangle.Material);
            foreach (SceneObjectGroup child in group.Children)
                CollectGroup(child);
        }

        /// <summary>Collects every texture slot referenced by a material.</summary>
        private void CollectMaterial(Material? material)
        {
            if (material == null)
                return;

            IdFor(material.Texture);
            IdFor(material.EmissiveTexture);
            IdFor(material.MetallicRoughnessTexture);
            IdFor(material.NormalTexture);
            IdFor(material.OcclusionTexture);
            IdFor(material.TransmissionTexture);
            IdFor(material.SpecularTexture);
            IdFor(material.SpecularColorTexture);
            IdFor(material.SheenColorTexture);
            IdFor(material.SheenRoughnessTexture);
            IdFor(material.AnisotropyTexture);
            IdFor(material.IridescenceTexture);
            IdFor(material.IridescenceThicknessTexture);
        }

    }

    private sealed class TextureReadTable
    {
        private readonly TextureMap?[] textures;

        /// <summary>Initializes a new texture lookup table from the given textures.</summary>
        public TextureReadTable(TextureMap?[] textures)
        {
            this.textures = textures;
        }

        /// <summary>Returns the texture with the given id, or null when out of range.</summary>
        public TextureMap? ById(int id)
        {
            return id >= 0 && id < textures.Length ? textures[id] : null;
        }
    }

    /// <summary>Creates a cuboid record when the triangles form a single-material box.</summary>
    private static bool TryCreateCuboidRecord(IReadOnlyList<Triangle> triangles, out GeometryRecord record)
    {
        record = default;
        if (triangles.Count != 12)
            return false;

        Aabb bounds = BoundsOf(triangles);
        List<Vec3> unique = UniqueVertices(triangles);
        if (unique.Count != 8)
            return false;

        foreach (Vec3 point in unique)
        {
            bool xOk = NearlyEqual(point.X, bounds.Min.X) || NearlyEqual(point.X, bounds.Max.X);
            bool yOk = NearlyEqual(point.Y, bounds.Min.Y) || NearlyEqual(point.Y, bounds.Max.Y);
            bool zOk = NearlyEqual(point.Z, bounds.Min.Z) || NearlyEqual(point.Z, bounds.Max.Z);
            if (!xOk || !yOk || !zOk)
                return false;
        }

        Material material = RepresentativeMaterial(triangles);
        if (!triangles.All(t => SameMaterial(material, t.Material)))
            return false;

        record = GeometryRecord.Cuboid(bounds.Min, bounds.Max, material);
        return true;
    }

    /// <summary>Creates a rectangle record when the triangles form one quad.</summary>
    private static bool TryCreateRectangleRecord(IReadOnlyList<Triangle> triangles, out GeometryRecord record)
    {
        record = default;
        if (triangles.Count != 2 || !IsRectanglePair(triangles[0], triangles[1]))
            return false;

        List<Vec3> unique = UniqueVertices(triangles);
        if (unique.Count != 4)
            return false;

        List<Vec3> ordered = OrderRectangleVertices(unique);
        record = GeometryRecord.Rectangle(ordered[0], ordered[1], ordered[2], ordered[3], triangles[0].Material);
        return true;
    }

    /// <summary>Orders four rectangle vertices around their center.</summary>
    private static List<Vec3> OrderRectangleVertices(List<Vec3> vertices)
    {
        Vec3 center = new(vertices.Average(p => p.X), vertices.Average(p => p.Y), vertices.Average(p => p.Z));
        Vec3 normal = (vertices[1] - vertices[0]).Cross(vertices[2] - vertices[0]).Normalize();
        Vec3 axisU = (vertices[0] - center).Normalize();
        if (axisU.Length() < 1e-8)
            axisU = (vertices[1] - center).Normalize();
        Vec3 axisV = normal.Cross(axisU).Normalize();

        return vertices
            .OrderBy(p => Math.Atan2((p - center).Dot(axisV), (p - center).Dot(axisU)))
            .ToList();
    }

    /// <summary>Groups triangles into components connected by shared vertices.</summary>
    private static List<List<Triangle>> FindConnectedTriangleComponents(IReadOnlyList<Triangle> triangles)
    {
        int count = triangles.Count;
        int[] parent = Enumerable.Range(0, count).ToArray();
        Dictionary<string, int> firstTriangleByVertex = new(StringComparer.Ordinal);

        for (int i = 0; i < count; i++)
        {
            foreach (Vec3 vertex in TriangleVertices(triangles[i]))
            {
                string key = VertexKey(vertex);
                if (firstTriangleByVertex.TryGetValue(key, out int previous))
                    Union(parent, previous, i);
                else
                    firstTriangleByVertex[key] = i;
            }
        }

        Dictionary<int, List<Triangle>> components = new();
        for (int i = 0; i < count; i++)
        {
            int root = Find(parent, i);
            if (!components.TryGetValue(root, out List<Triangle>? list))
            {
                list = new List<Triangle>();
                components[root] = list;
            }
            list.Add(triangles[i]);
        }
        return components.Values.ToList();
    }

    /// <summary>Finds the union-find set root for the given index.</summary>
    private static int Find(int[] parent, int value)
    {
        while (parent[value] != value)
        {
            parent[value] = parent[parent[value]];
            value = parent[value];
        }
        return value;
    }

    /// <summary>Merges the union-find sets containing the two indices.</summary>
    private static void Union(int[] parent, int a, int b)
    {
        int rootA = Find(parent, a);
        int rootB = Find(parent, b);
        if (rootA != rootB)
            parent[rootB] = rootA;
    }

    /// <summary>Builds a rounded-coordinate key for a vertex position.</summary>
    private static string VertexKey(Vec3 value) =>
        $"{Math.Round(value.X, 6):G17}|{Math.Round(value.Y, 6):G17}|{Math.Round(value.Z, 6):G17}";

    /// <summary>Computes the bounding box enclosing the given triangles.</summary>
    private static Aabb BoundsOf(IEnumerable<Triangle> triangles)
    {
        using IEnumerator<Vec3> points = triangles.SelectMany(TriangleVertices).GetEnumerator();
        if (!points.MoveNext())
            return new Aabb(Vec3.Zero, Vec3.Zero);

        Vec3 min = points.Current;
        Vec3 max = points.Current;
        while (points.MoveNext())
        {
            min = Min(min, points.Current);
            max = Max(max, points.Current);
        }
        return new Aabb(min, max);
    }

    /// <summary>Collects the distinct vertices of the given triangles.</summary>
    private static List<Vec3> UniqueVertices(IEnumerable<Triangle> triangles)
    {
        List<Vec3> unique = new();
        foreach (Vec3 point in triangles.SelectMany(TriangleVertices))
        {
            if (!unique.Any(existing => SamePoint(existing, point)))
                unique.Add(point);
        }
        return unique;
    }

    /// <summary>Returns true when two triangles form a single-material rectangle.</summary>
    private static bool IsRectanglePair(Triangle a, Triangle b)
    {
        if (CountSharedVertices(a, b) != 2)
            return false;

        if (Math.Abs(Math.Abs(a.Normal.Dot(b.Normal)) - 1.0) > 1e-5)
            return false;

        List<Vec3> unique = UniqueVertices(new[] { a, b });
        if (unique.Count != 4)
            return false;

        double[] squaredDistances = new double[6];
        int k = 0;
        for (int i = 0; i < unique.Count; i++)
        {
            for (int j = i + 1; j < unique.Count; j++)
            {
                Vec3 delta = unique[i] - unique[j];
                squaredDistances[k++] = delta.Dot(delta);
            }
        }
        Array.Sort(squaredDistances);

        return squaredDistances[0] > 1e-10 &&
               NearlyEqual(squaredDistances[0], squaredDistances[1]) &&
               NearlyEqual(squaredDistances[2], squaredDistances[3]) &&
               NearlyEqual(squaredDistances[4], squaredDistances[5]) &&
               NearlyEqual(squaredDistances[4], squaredDistances[0] + squaredDistances[2]) &&
               SameMaterial(a.Material, b.Material);
    }

    /// <summary>Counts the vertices shared by two triangles.</summary>
    private static int CountSharedVertices(Triangle a, Triangle b)
    {
        int count = 0;
        foreach (Vec3 pa in TriangleVertices(a))
        {
            foreach (Vec3 pb in TriangleVertices(b))
            {
                if (SamePoint(pa, pb))
                {
                    count++;
                    break;
                }
            }
        }
        return count;
    }

    /// <summary>Enumerates the three vertices of a triangle.</summary>
    private static IEnumerable<Vec3> TriangleVertices(Triangle triangle)
    {
        yield return triangle.A;
        yield return triangle.B;
        yield return triangle.C;
    }

    /// <summary>Returns the color override of a group or its first triangle material.</summary>
    private static Material RepresentativeMaterial(SceneObjectGroup group) =>
        group.ColorOverride ?? RepresentativeMaterial(group.LocalTriangles);

    /// <summary>Returns the first triangle material, or a default material when empty.</summary>
    private static Material RepresentativeMaterial(IReadOnlyList<Triangle> triangles) =>
        triangles.Count == 0 ? new Material(new Vec3(0.78, 0.76, 0.72)) : triangles[0].Material;

    /// <summary>Returns true when two materials match on color, PBR, and texture values.</summary>
    private static bool SameMaterial(Material a, Material b) =>
        SameVec(a.Color, b.Color) &&
        NearlyEqual(a.Emission, b.Emission) &&
        SameVec(a.EmissionColor, b.EmissionColor) &&
        NearlyEqual(a.Alpha, b.Alpha) &&
        a.AlphaMode == b.AlphaMode &&
        NearlyEqual(a.AlphaCutoff, b.AlphaCutoff) &&
        a.DoubleSided == b.DoubleSided &&
        NearlyEqual(a.Metallic, b.Metallic) &&
        NearlyEqual(a.Roughness, b.Roughness) &&
        NearlyEqual(a.Transmission, b.Transmission) &&
        NearlyEqual(a.NormalScale, b.NormalScale) &&
        NearlyEqual(a.OcclusionStrength, b.OcclusionStrength) &&
        NearlyEqual(a.Specular, b.Specular) &&
        SameVec(a.SpecularColor, b.SpecularColor) &&
        SameVec(a.SheenColor, b.SheenColor) &&
        NearlyEqual(a.SheenRoughness, b.SheenRoughness) &&
        NearlyEqual(a.Anisotropy, b.Anisotropy) &&
        NearlyEqual(a.AnisotropyRotation, b.AnisotropyRotation) &&
        NearlyEqual(a.Iridescence, b.Iridescence) &&
        NearlyEqual(a.IridescenceIor, b.IridescenceIor) &&
        NearlyEqual(a.IridescenceThicknessMinimum, b.IridescenceThicknessMinimum) &&
        NearlyEqual(a.IridescenceThicknessMaximum, b.IridescenceThicknessMaximum) &&
        string.Equals(a.LightId ?? string.Empty, b.LightId ?? string.Empty, StringComparison.Ordinal) &&
        SameTexture(a.Texture, b.Texture) &&
        SameTexture(a.EmissiveTexture, b.EmissiveTexture) &&
        SameTexture(a.MetallicRoughnessTexture, b.MetallicRoughnessTexture) &&
        SameTexture(a.NormalTexture, b.NormalTexture) &&
        SameTexture(a.OcclusionTexture, b.OcclusionTexture) &&
        SameTexture(a.SpecularTexture, b.SpecularTexture) &&
        SameTexture(a.SpecularColorTexture, b.SpecularColorTexture) &&
        SameTexture(a.SheenColorTexture, b.SheenColorTexture) &&
        SameTexture(a.SheenRoughnessTexture, b.SheenRoughnessTexture) &&
        SameTexture(a.AnisotropyTexture, b.AnisotropyTexture) &&
        SameTexture(a.IridescenceTexture, b.IridescenceTexture) &&
        SameTexture(a.IridescenceThicknessTexture, b.IridescenceThicknessTexture);

    /// <summary>Returns true when two textures match on name, source, and transform values.</summary>
    private static bool SameTexture(TextureMap? a, TextureMap? b) =>
        string.Equals(a?.Name ?? string.Empty, b?.Name ?? string.Empty, StringComparison.Ordinal) &&
        string.Equals(a?.SourcePath ?? string.Empty, b?.SourcePath ?? string.Empty, StringComparison.Ordinal) &&
        (a?.WrapU ?? TextureAddressMode.Repeat) == (b?.WrapU ?? TextureAddressMode.Repeat) &&
        (a?.WrapV ?? TextureAddressMode.Repeat) == (b?.WrapV ?? TextureAddressMode.Repeat) &&
        NearlyEqual(a?.OffsetU ?? 0.0, b?.OffsetU ?? 0.0) &&
        NearlyEqual(a?.OffsetV ?? 0.0, b?.OffsetV ?? 0.0) &&
        NearlyEqual(a?.ScaleU ?? 1.0, b?.ScaleU ?? 1.0) &&
        NearlyEqual(a?.ScaleV ?? 1.0, b?.ScaleV ?? 1.0) &&
        NearlyEqual(a?.Rotation ?? 0.0, b?.Rotation ?? 0.0);

    /// <summary>Returns true when two vectors are equal within tolerance.</summary>
    private static bool SameVec(Vec3 a, Vec3 b) => SamePoint(a, b);
    /// <summary>Returns true when two points are equal within tolerance.</summary>
    private static bool SamePoint(Vec3 a, Vec3 b) => NearlyEqual(a.X, b.X) && NearlyEqual(a.Y, b.Y) && NearlyEqual(a.Z, b.Z);
    /// <summary>Returns true when two values differ by at most 1e-6.</summary>
    private static bool NearlyEqual(double a, double b) => Math.Abs(a - b) <= 1e-6;
    /// <summary>Returns the component-wise minimum of two vectors.</summary>
    private static Vec3 Min(Vec3 a, Vec3 b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z));
    /// <summary>Returns the component-wise maximum of two vectors.</summary>
    private static Vec3 Max(Vec3 a, Vec3 b) => new(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z));

    /// <summary>Adds the twelve triangles of an axis-aligned box to the group.</summary>
    private static void AddBox(SceneObjectGroup group, Vec3 min, Vec3 max, Material material)
    {
        double x0 = min.X, y0 = min.Y, z0 = min.Z, x1 = max.X, y1 = max.Y, z1 = max.Z;
        Vec3 p000 = new(x0, y0, z0), p001 = new(x0, y0, z1), p010 = new(x0, y1, z0), p011 = new(x0, y1, z1);
        Vec3 p100 = new(x1, y0, z0), p101 = new(x1, y0, z1), p110 = new(x1, y1, z0), p111 = new(x1, y1, z1);

        AddQuad(group, p001, p101, p111, p011, material);
        AddQuad(group, p100, p000, p010, p110, material);
        AddQuad(group, p000, p001, p011, p010, material);
        AddQuad(group, p101, p100, p110, p111, material);
        AddQuad(group, p010, p011, p111, p110, material);
        AddQuad(group, p000, p100, p101, p001, material);
    }

    /// <summary>Adds two triangles forming a quad to the group.</summary>
    private static void AddQuad(SceneObjectGroup group, Vec3 a, Vec3 b, Vec3 c, Vec3 d, Material material)
    {
        group.AddTriangle(a, b, c, new Vec2(0, 0), new Vec2(1, 0), new Vec2(1, 1), material);
        group.AddTriangle(a, c, d, new Vec2(0, 0), new Vec2(1, 1), new Vec2(0, 1), material);
    }

    /// <summary>Writes a 3D vector as single-precision floats.</summary>
    private static void WriteVec3Single(BinaryWriter writer, Vec3 value)
    {
        writer.Write((float)value.X);
        writer.Write((float)value.Y);
        writer.Write((float)value.Z);
    }

    /// <summary>Reads a 3D vector stored as single-precision floats.</summary>
    private static Vec3 ReadVec3Single(BinaryReader reader) => new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());

    /// <summary>Writes a 2D vector as single-precision floats.</summary>
    private static void WriteVec2Single(BinaryWriter writer, Vec2 value)
    {
        writer.Write((float)value.U);
        writer.Write((float)value.V);
    }

    /// <summary>Reads a 2D vector stored as single-precision floats.</summary>
    private static Vec2 ReadVec2Single(BinaryReader reader) => new(reader.ReadSingle(), reader.ReadSingle());

    /// <summary>Writes a 3D vector as double-precision floats.</summary>
    private static void WriteVec3(BinaryWriter writer, Vec3 value)
    {
        writer.Write(value.X);
        writer.Write(value.Y);
        writer.Write(value.Z);
    }

    /// <summary>Reads a 3D vector stored as double-precision floats.</summary>
    private static Vec3 ReadVec3(BinaryReader reader) => new(reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble());

    /// <summary>Writes a 2D vector as double-precision floats.</summary>
    private static void WriteVec2(BinaryWriter writer, Vec2 value)
    {
        writer.Write(value.U);
        writer.Write(value.V);
    }

    /// <summary>Reads a 2D vector stored as double-precision floats.</summary>
    private static Vec2 ReadVec2(BinaryReader reader) => new(reader.ReadDouble(), reader.ReadDouble());

    private readonly struct GeometryRecord
    {
        public GeometryKind Kind { get; }
        public string? Name { get; }
        public Vec3 Min { get; }
        public Vec3 Max { get; }
        public Vec3 P0 { get; }
        public Vec3 P1 { get; }
        public Vec3 P2 { get; }
        public Vec3 P3 { get; }
        public string? PrimitiveKind { get; }
        public string? PrimitiveSourceName { get; }
        public Material? Material { get; }
        public IReadOnlyList<Triangle> Triangles { get; }

        /// <summary>Initializes a new geometry record with the given kind and shape data.</summary>
        private GeometryRecord(GeometryKind kind, string? name, Vec3 min, Vec3 max, Vec3 p0, Vec3 p1, Vec3 p2, Vec3 p3, string? primitiveKind, string? primitiveSourceName, Material? material, IReadOnlyList<Triangle>? triangles)
        {
            Kind = kind;
            Name = name;
            Min = min;
            Max = max;
            P0 = p0;
            P1 = p1;
            P2 = p2;
            P3 = p3;
            PrimitiveKind = primitiveKind;
            PrimitiveSourceName = primitiveSourceName;
            Material = material;
            Triangles = triangles ?? Array.Empty<Triangle>();
        }

        /// <summary>Creates a cuboid geometry record from bounds and a material.</summary>
        public static GeometryRecord Cuboid(Vec3 min, Vec3 max, Material material) =>
            new(GeometryKind.Cuboid, null, min, max, Vec3.Zero, Vec3.Zero, Vec3.Zero, Vec3.Zero, null, null, material, null);

        /// <summary>Creates a rectangle geometry record from four corners and a material.</summary>
        public static GeometryRecord Rectangle(Vec3 p0, Vec3 p1, Vec3 p2, Vec3 p3, Material material) =>
            new(GeometryKind.Rectangle, null, Vec3.Zero, Vec3.Zero, p0, p1, p2, p3, null, null, material, null);

        /// <summary>Creates a ready-made primitive geometry record from its kind and material.</summary>
        public static GeometryRecord ReadyMade(string kind, string? sourceName, Material material) =>
            new(GeometryKind.ReadyMadePrimitive, null, Vec3.Zero, Vec3.Zero, Vec3.Zero, Vec3.Zero, Vec3.Zero, Vec3.Zero, kind, sourceName, material, null);

        /// <summary>Creates a mesh geometry record from a triangle list.</summary>
        public static GeometryRecord Mesh(IReadOnlyList<Triangle> triangles) =>
            new(GeometryKind.Mesh, null, Vec3.Zero, Vec3.Zero, Vec3.Zero, Vec3.Zero, Vec3.Zero, Vec3.Zero, null, null, null, triangles);
    }
}
