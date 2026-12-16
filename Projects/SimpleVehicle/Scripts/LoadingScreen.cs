using System.Globalization;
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
        float progress = Math.Clamp(loading.Progress.Value, 0f, 1f);
        document.SetVisible("LoadingProgress", progress > 0f);
        float angle = progress * MathF.Tau;
        float middleX = 12f + MathF.Sin(angle * 0.5f) * 10f;
        float middleY = 12f - MathF.Cos(angle * 0.5f) * 10f;
        float endX = 12f + MathF.Sin(angle) * 10f;
        float endY = 12f - MathF.Cos(angle) * 10f;
        document.SetPathData("LoadingProgress", string.Create(CultureInfo.InvariantCulture,
            $"M 12,2 A 10,10 0 0 1 {middleX:F3},{middleY:F3} A 10,10 0 0 1 {endX:F3},{endY:F3}"));
    }
}
