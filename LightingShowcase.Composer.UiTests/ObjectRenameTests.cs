using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Themes.Fluent;
using LightingShowcase.Composer;
using LightingShowcase.Math3D;
using LightingShowcase.SceneGraph;
using Xunit;

namespace LightingShowcase.Composer.UiTests;

public sealed class ObjectRenameTests
{
    [Fact]
    public Task ObjectMenuRenamesAndResortsTheSceneTree() =>
        HeadlessUnitTestSession.GetOrStartForAssembly(typeof(ObjectRenameTests).Assembly)
            .Dispatch(async () =>
            {
                Application.Current!.Styles.Add(new FluentTheme());
                DirectoryInfo output = Directory.CreateTempSubdirectory("object-rename-");
                string path = Path.Combine(output.FullName, "test.lscene");
                Scene scene = new();
                Material material = new(new Vec3(0.8, 0.8, 0.8));
                scene.BeginGroup("Zulu");
                scene.Box(Vec3.Zero, new Vec3(1, 1, 1), material);
                int renamedId = scene.EndGroup().Id;
                scene.BeginGroup("Beta");
                scene.Box(new Vec3(2, 0, 0), new Vec3(3, 1, 1), material);
                scene.EndGroup();
                BinarySceneFile.Save(scene, path);

                ComposerWindow window = new([path]) { Width = 1100, Height = 720 };
                try
                {
                    MenuItem renderer = FindMenuItem(FindTopMenu("_Render"), "_Renderer");
                    Click(FindMenuItem(renderer, "Raster"));
                    window.Show();
                    using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
                    MenuItem rename = FindMenuItem(FindTopMenu("_Object"), "_Rename…");
                    while (Rows().Length != 2 || !FindMenuItem(FindTopMenu("_File"), "_Open…").IsEnabled)
                        await Task.Delay(20, timeout.Token);

                    Assert.Contains("Beta", RowText(Rows()[0]));
                    Rows()[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.True(rename.IsEnabled);
                    Click(rename);
                    Window dialog = Assert.Single(window.OwnedWindows);
                    TextBox name = dialog.GetLogicalDescendants().OfType<TextBox>().Single();
                    Assert.Equal("Zulu", name.Text);
                    name.Text = "Alpha";
                    dialog.GetLogicalDescendants().OfType<Button>().Single(button => Equals(button.Content, "Rename"))
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                    while (window.Session.GetObjectState(renamedId)?.Name != "Alpha")
                        await Task.Delay(20, timeout.Token);
                    Assert.Contains("Alpha", RowText(Rows()[0]));
                    Assert.Equal(renamedId, window.Session.SelectedObjectId);
                    return true;
                }
                finally
                {
                    window.Close();
                    output.Delete(recursive: true);
                }

                MenuItem FindTopMenu(string header) => window.GetLogicalDescendants().OfType<Menu>().Single()
                    .Items.OfType<MenuItem>().Single(item => Equals(item.Header, header));

                Button[] Rows() => window.GetLogicalDescendants().OfType<Button>()
                    .Where(button => RowText(button).Contains(" tris]", StringComparison.Ordinal)).ToArray();
            }, CancellationToken.None);

    private static string RowText(Button button) => (button.Content as TextBlock)?.Text ?? string.Empty;

    private static MenuItem FindMenuItem(MenuItem parent, string header) =>
        parent.Items.OfType<MenuItem>().Single(item => Equals(item.Header, header));

    private static void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
}
