using System.Reflection;
using Engine.Scene;
using Engine.Scripting;
using Xunit;

namespace Engine.Tests.Scripting;

public sealed class HudFpsTests
{
    [Fact]
    public void ShowsNativeAndGeneratedFpsWhileGenerating()
    {
        Engine.Scene.Scene scene = new("HUD fps tests");
        GameObject owner = scene.CreateObject("HUD");
        UIDocument document = owner.AddComponent<UIDocument>();
        document.Backend = DispatchProxy.Create<IUIDocumentBackend, SettingsMenuTests.DocumentProxy>();
        SettingsMenuTests.DocumentProxy view = (SettingsMenuTests.DocumentProxy)document.Backend;
        HudController hud = new();
        typeof(ScriptBehaviour).GetProperty(nameof(ScriptBehaviour.Component))!
            .SetValue(hud, owner.AddComponent<Script>());
        typeof(HudController).GetField("_document", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(hud, document);
        MethodInfo updatePresented = typeof(HudController).GetMethod("UpdatePresentedFps", BindingFlags.Instance | BindingFlags.NonPublic)!;

        IQualityBackend? previous = Quality.Backend;
        QualityTests.FakeBackend quality = new()
        {
            ActiveFrameGeneration = QualityFrameGeneration.Dlss,
            PresentedFrames = 1000,
        };
        Quality.Backend = quality;
        PropertyInfo totalTime = typeof(Time).GetProperty(nameof(Time.TotalTime))!;
        try
        {
            totalTime.SetValue(null, 1f);
            updatePresented.Invoke(hud, [document]);
            Assert.True(view.Visible["FpsTotalLabel"]);
            Assert.True(view.Visible["FpsTotalValue"]);

            totalTime.SetValue(null, 1.5f);
            quality.PresentedFrames = 1300;
            updatePresented.Invoke(hud, [document]);
            Assert.True(view.Visible["FpsTotalLabel"]);
            Assert.True(view.Visible["FpsTotalValue"]);
            Assert.Equal("276", view.Text["FpsTotalValue"]);

            quality.ActiveFrameGeneration = QualityFrameGeneration.Off;
            updatePresented.Invoke(hud, [document]);
            Assert.False(view.Visible["FpsTotalLabel"]);
            Assert.False(view.Visible["FpsTotalValue"]);
        }
        finally
        {
            Quality.Backend = previous;
            totalTime.SetValue(null, 0f);
        }
    }
}
