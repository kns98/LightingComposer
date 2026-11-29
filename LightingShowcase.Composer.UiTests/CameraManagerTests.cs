using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using LightingShowcase.Composer;
using LightingShowcase.Math3D;
using Xunit;

namespace LightingShowcase.Composer.UiTests;

public sealed class CameraManagerTests
{
    [Fact]
    public Task ManualCameraCanBeCreatedEditedPreviewedAndDeleted() =>
        HeadlessUnitTestSession.GetOrStartForAssembly(typeof(CameraManagerTests).Assembly)
            .Dispatch(ExerciseCameraManager, CancellationToken.None);

    private static void ExerciseCameraManager()
    {
        using ComposerSceneSession session = new();
        int edits = 0;
        CameraManagerWindow manager = new(
            session, () => edits++, () => { }, session.Camera.Snapshot, session.SetSelectedCamera, () => { });
        manager.Show();
        try
        {
            Click("New camera");
            Click("Cancel");
            Assert.Empty(session.GetStudioState().Cameras);

            Click("New camera");
            Field("CameraName").Text = "Overhead";
            Field("PositionX").Text = "0";
            Field("PositionY").Text = "10";
            Field("PositionZ").Text = "0";
            Field("TargetY").Text = "0";
            Field("FieldOfView").Text = "180";
            Click("Create camera");
            Assert.Empty(session.GetStudioState().Cameras);
            Assert.Equal(0, edits);

            Field("FieldOfView").Text = "45";
            Click("Create camera");
            var camera = Assert.Single(session.GetStudioState().Cameras);
            Assert.Equal("Overhead", camera.Name);
            Assert.Equal(camera.Id, session.SelectedCameraId);
            Assert.Equal(new Vec3(0, 10, 0), camera.Definition.Position);
            Assert.Equal(Vec3.Zero, camera.Definition.Target);
            Assert.Equal(45, camera.Definition.FieldOfViewDegrees);

            Click("Preview");
            Assert.True((session.Camera.Snapshot().Position - camera.Definition.Position).Length() < 1e-8);
            Assert.True(session.Camera.UsesViewFieldOfView);

            Field("FieldOfView").Text = "60";
            Click("Apply transform");
            Assert.Equal(60, Assert.Single(session.GetStudioState().Cameras).Definition.FieldOfViewDegrees);

            Click("Delete");
            Assert.Empty(session.GetStudioState().Cameras);
            Assert.Equal(3, edits);
            session.Undo();
            Assert.Equal(camera.Id, Assert.Single(session.GetStudioState().Cameras).Id);
        }
        finally
        {
            manager.Close();
        }

        TextBox Field(string name) => manager.GetLogicalDescendants().OfType<TextBox>().Single(box => box.Name == name);

        void Click(string label) => manager.GetLogicalDescendants().OfType<Button>()
            .Single(button => Equals(button.Content, label)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}
