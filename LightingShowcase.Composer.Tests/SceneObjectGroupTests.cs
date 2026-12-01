using LightingShowcase.Math3D;
using LightingShowcase.SceneGraph;
using Xunit;

namespace LightingShowcase.Composer.Tests;

public sealed class SceneObjectGroupTests
{
    private static (SceneObjectGroup Root, SceneObjectGroup Child) NestedPair()
    {
        Scene scene = new();
        Material material = new(new Vec3(0.5, 0.5, 0.5));
        scene.BeginGroup("root");
        scene.Box(new Vec3(-1, -1, -1), new Vec3(1, 1, 1), material);
        scene.BeginGroup("child");
        scene.Box(new Vec3(-1, -1, -1), new Vec3(1, 1, 1), material);
        scene.EndGroup();
        SceneObjectGroup root = scene.EndGroup();
        return (root, root.Children.Single(g => g.Name == "child"));
    }

    [Fact]
    public void TransformPointToWorldComposesAncestors()
    {
        (SceneObjectGroup root, SceneObjectGroup child) = NestedPair();
        root.Position = new Vec3(10, 0, 0);
        root.Rotation = new Vec3(0, 0, Math.PI / 2.0);
        child.Position = new Vec3(1, 0, 0);

        // Child origin -> own transform -> (1,0,0) -> root Rz(90) -> (0,1,0) -> +root pos.
        Vec3 world = child.TransformPointToWorld(new Vec3(0, 0, 0));
        Assert.Equal(10.0, world.X, precision: 9);
        Assert.Equal(1.0, world.Y, precision: 9);
        Assert.Equal(0.0, world.Z, precision: 9);
    }

    [Fact]
    public void TransformDirectionToWorldIgnoresTranslation()
    {
        (SceneObjectGroup root, SceneObjectGroup child) = NestedPair();
        root.Position = new Vec3(10, 0, 0);
        root.Rotation = new Vec3(0, 0, Math.PI / 2.0);
        child.Position = new Vec3(1, 0, 0);

        Vec3 world = child.TransformDirectionToWorld(new Vec3(1, 0, 0));
        Assert.Equal(0.0, world.X, precision: 9);
        Assert.Equal(1.0, world.Y, precision: 9);
        Assert.Equal(0.0, world.Z, precision: 9);
    }

    [Fact]
    public void SingleLevelMatchesOwnTransform()
    {
        (SceneObjectGroup root, _) = NestedPair();
        root.Position = new Vec3(2, 3, 4);

        Vec3 world = root.TransformPointToWorld(new Vec3(1, 1, 1));
        Assert.Equal(3.0, world.X, precision: 12);
        Assert.Equal(4.0, world.Y, precision: 12);
        Assert.Equal(5.0, world.Z, precision: 12);
    }
}
