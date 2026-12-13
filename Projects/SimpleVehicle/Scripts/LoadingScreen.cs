using Engine.Scene;
using Engine.Scripting;

public sealed class LoadingScreen : ScriptBehaviour
{
    private UIDocument? _document;

    public override void OnStart()
    {
        if (Scene.EnumerateHierarchy().Any(item => item != Owner && item.IsDontDestroyOnLoad && item.Name == Owner.Name))
        {
            Scene.Remove(Owner);
            return;
        }
        Owner.DontDestroyOnLoad();
        _document = Owner.GetComponent<UIDocument>();
        if (_document is not null) _document.Enabled = Scene.Loading.IsLoading;
    }

    public override void OnUpdate()
    {
        if (_document is not { } document) return;
        var loading = Scene.Loading;
        document.Enabled = loading.IsLoading;
        document.SetVisible("LoadingRoot", loading.IsLoading);
        if (!loading.IsLoading) return;
        int percent = (int)Math.Clamp(loading.Progress.Value * 100f, 0f, 100f);
        document.SetValue("LoadingProgress", percent);
        document.SetText("LoadingPercent", $"{percent}%");
    }
}
