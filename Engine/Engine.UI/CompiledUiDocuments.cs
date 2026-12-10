using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Engine.UI;

public static class CompiledUiDocuments
{
    private static readonly Dictionary<string, Func<Control>> Factories = new(StringComparer.OrdinalIgnoreCase);

    public static void Register(string source, Func<Control> create) => Factories.Add(Normalize(source), create);

    internal static bool TryCreate(string source, out Control? control)
    {
        control = Factories.TryGetValue(Normalize(source), out Func<Control>? create) ? create() : null;
        return control is not null;
    }

    private static string Normalize(string source) => source.Replace('\\', '/').TrimStart('.', '/');
}

internal sealed partial class SplashView : Grid
{
    public SplashView() => AvaloniaXamlLoader.Load(this);
}
