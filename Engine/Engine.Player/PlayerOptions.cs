using Engine.Scene;

namespace Engine.Player;

public sealed class PlayerOptions
{
    public int Width { get; private set; }
    public int Height { get; private set; }
    public int Frames { get; private set; }
    public bool FrameStats { get; private set; }
    public string? RequestedBackendName { get; private set; }
    public bool Validation { get; private set; }
    public bool VSync { get; private set; } = true;
    public string? ProjectPath { get; private set; }
    public string? ScenePath { get; private set; }
    public bool? Splash { get; private set; }

    public NetworkMode? NetworkMode { get; private set; }
    public string? NetworkAddress { get; private set; }
    public int? NetworkPort { get; private set; }
    public string? NetworkTransport { get; private set; }

    internal void WithScenePath(string path) => ScenePath = path;

    public bool SplashEnabled => Splash ?? Frames <= 0;

    public static PlayerOptions Parse(string[] args)
    {
        PlayerOptions options = new();
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--width":
                    options.Width = ParseInt(args, ref i, options.Width);
                    break;
                case "--height":
                    options.Height = ParseInt(args, ref i, options.Height);
                    break;
                case "--frames":
                    options.Frames = ParseInt(args, ref i, options.Frames);
                    break;
                case "--frame-stats":
                    options.FrameStats = true;
                    break;
                case "--scene":
                    if (i + 1 < args.Length)
                        options.ScenePath = args[++i];
                    break;
                case "--project":
                    if (i + 1 < args.Length)
                        options.ProjectPath = args[++i];
                    break;
                case "--backend":
                    if (i + 1 < args.Length)
                        options.RequestedBackendName = args[++i];
                    break;
                case "--network":
                    if (i + 1 >= args.Length || !Enum.TryParse(args[++i], ignoreCase: true, out NetworkMode mode) || !Enum.IsDefined(mode))
                        throw new ArgumentException("--network expects offline, server, client or host.");
                    options.NetworkMode = mode;
                    break;
                case "--network-address":
                    if (i + 1 >= args.Length)
                        throw new ArgumentException("--network-address expects a transport address.");
                    options.NetworkAddress = args[++i];
                    break;
                case "--network-port":
                    int port = ParseInt(args, ref i, -1);
                    if (port is < 1 or > 65535)
                        throw new ArgumentException("--network-port expects a port between 1 and 65535.");
                    options.NetworkPort = port;
                    break;
                case "--network-transport":
                    if (i + 1 >= args.Length)
                        throw new ArgumentException("--network-transport expects a registered transport name.");
                    options.NetworkTransport = args[++i];
                    break;
                case "--validation":
                    options.Validation = true;
                    break;
                case "--no-vsync":
                    options.VSync = false;
                    break;
                case "--no-splash":
                    options.Splash = false;
                    break;
                case "--splash":
                    options.Splash = true;
                    break;
            }
        }
        string? requested = Environment.GetEnvironmentVariable("ENGINE_SPLASH");
        if (!string.IsNullOrWhiteSpace(requested))
            options.Splash = !requested.Equals("0", StringComparison.OrdinalIgnoreCase)
                && !requested.Equals("off", StringComparison.OrdinalIgnoreCase)
                && !requested.Equals("false", StringComparison.OrdinalIgnoreCase);
        return options;
    }

    private static int ParseInt(string[] args, ref int index, int fallback)
    {
        if (index + 1 >= args.Length || !int.TryParse(args[index + 1], out int value))
            return fallback;
        index++;
        return value;
    }
}
