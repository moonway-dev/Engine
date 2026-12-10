using System.Reflection;
using Avalonia.Headless.XUnit;
using Engine.Scene;
using Engine.UI;
using Xunit;

namespace Engine.Tests.UI;

public class UiModuleTests
{
    [AvaloniaFact]
    public void AttachSceneRemovesDocumentWhoseOwnerWasDestroyed()
    {
        using TempUiProject project = TempUiProject.Create("<Canvas xmlns=\"https://github.com/avaloniaui\"/>");
        using AvaloniaUiSystem system = new(project.Root);
        var oldScene = new Engine.Scene.Scene();
        GameObject owner = oldScene.CreateObject();
        UIDocument document = owner.AddComponent<UIDocument>();
        AvaloniaUiView view = system.CreateView("Ui/Hud.xaml");
        DocumentEntry entry = new(document, "Ui/Hud.xaml", Engine.Assets.UiPanelSettings.Default)
        {
            View = view,
            Backend = new AvaloniaDocumentBackend(view.Root, project.Root),
        };
        UiModule module = new(null!, null!, project.Root);
        module.AttachScene(oldScene);
        var documents = (List<DocumentEntry>)typeof(UiModule)
            .GetField("_documents", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(module)!;
        documents.Add(entry);

        owner.Destroy();
        Assert.Null(document.Owner);
        module.AttachScene(new Engine.Scene.Scene());

        Assert.Empty(documents);
    }
}
