namespace Engine.Scene;

public static class CloudPresets
{
    public readonly record struct Settings(float Coverage, float Density, float Bottom, float Top);

    public static readonly string[] Names = ["Sunny", "Partly cloudy", "Overcast", "Stormy"];

    public static Settings Get(string name) => TryGet(name, out Settings settings) ? settings : Get(Names[0]);

    public static bool TryGet(string name, out Settings settings)
    {
        switch (name)
        {
            case "Sunny":
                settings = new Settings(0.30f, 0.55f, 1.3f, 4.3f);
                return true;
            case "Partly cloudy":
                settings = new Settings(0.50f, 0.8f, 1.25f, 5.0f);
                return true;
            case "Overcast":
                settings = new Settings(0.88f, 1.1f, 0.95f, 4.6f);
                return true;
            case "Stormy":
                settings = new Settings(1.0f, 1.6f, 0.75f, 7.2f);
                return true;
            default:
                settings = default;
                return false;
        }
    }
}
