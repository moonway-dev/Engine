using System.Globalization;
using Steamworks;

namespace Engine.Core.Networking;

public static class SteamPlatform
{
    internal static readonly object Gate = new();
    private static Callback<GameRichPresenceJoinRequested_t>? _joinCallback;
    private static Callback<NewUrlLaunchParameters_t>? _launchCallback;
    private static CancellationTokenSource? _stop;
    private static uint _appId;
    private static string? _pending;
    private static bool _endpointActive;
    private static bool _hosting;
    private static bool _shutdownRequested;
    private static int _hostPort;

    public static bool IsInitialized { get { lock (Gate) return _stop is not null; } }
    public static ulong LocalSteamId { get { lock (Gate) return _stop is null ? 0 : SteamUser.GetSteamID().m_SteamID; } }

    public static void Initialize(uint appId)
    {
        lock (Gate)
        {
            if (_stop is not null)
            {
                if (_appId != appId) throw new InvalidOperationException("Steam is already initialized with another App ID.");
                _shutdownRequested = false;
                return;
            }
            if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
                throw new InvalidOperationException("Steam transport currently requires Windows x64.");
            if (appId == 0) throw new ArgumentOutOfRangeException(nameof(appId));
            string? oldAppId = Environment.GetEnvironmentVariable("SteamAppId");
            string? oldGameId = Environment.GetEnvironmentVariable("SteamGameId");
            try
            {
                string value = appId.ToString(CultureInfo.InvariantCulture);
                Environment.SetEnvironmentVariable("SteamAppId", value);
                Environment.SetEnvironmentVariable("SteamGameId", value);
                var result = SteamAPI.InitEx(out string error);
                if (result != ESteamAPIInitResult.k_ESteamAPIInitResult_OK)
                    throw new InvalidOperationException($"Steam initialization failed: {error} ({result}).");
                try
                {
                    _joinCallback = Callback<GameRichPresenceJoinRequested_t>.Create(request => QueueInvite(request.m_rgchConnect));
                    _launchCallback = Callback<NewUrlLaunchParameters_t>.Create(_ => QueueLaunchInvite());
                    SteamNetworkingUtils.InitRelayNetworkAccess();
                    _appId = appId;
                    _stop = new CancellationTokenSource();
                    QueueLaunchInvite();
                    CancellationToken token = _stop.Token;
                    _ = Task.Run(() => PumpAsync(token));
                }
                catch { SteamAPI.Shutdown(); throw; }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                throw new InvalidOperationException("Steam API library could not be loaded.", ex);
            }
            finally
            {
                Environment.SetEnvironmentVariable("SteamAppId", oldAppId);
                Environment.SetEnvironmentVariable("SteamGameId", oldGameId);
            }
        }
    }

    private static async Task PumpAsync(CancellationToken token)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(10));
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                lock (Gate) { if (_stop is not null) SteamAPI.RunCallbacks(); }
        }
        catch (OperationCanceledException) { }
    }

    internal static void AcquireEndpoint(uint appId)
    {
        lock (Gate)
        {
            Initialize(appId);
            if (_endpointActive) throw new InvalidOperationException("Only one Steam transport may run in a process.");
            _endpointActive = true;
        }
    }

    internal static void ReleaseEndpoint()
    {
        lock (Gate)
        {
            _endpointActive = false;
            if (_shutdownRequested) Shutdown();
        }
    }

    internal static void SetHost(int port)
    {
        lock (Gate)
        {
            _hosting = true;
            _hostPort = port;
            SteamFriends.SetRichPresence("connect", ConnectString(LocalSteamId, port));
        }
    }

    internal static void ClearHost()
    {
        lock (Gate)
        {
            _hosting = false;
            if (_stop is not null) SteamFriends.SetRichPresence("connect", "");
        }
    }

    public static bool OpenInviteOverlay()
    {
        lock (Gate)
        {
            if (_stop is null || !_hosting || !SteamUtils.IsOverlayEnabled()) return false;
            SteamFriends.ActivateGameOverlayInviteDialogConnectString(ConnectString(LocalSteamId, _hostPort));
            return true;
        }
    }

    public static bool TryTakeInvite(out string address, out int port)
    {
        string? value = Interlocked.Exchange(ref _pending, null);
        if (TryParse(value, out ulong id, out port))
        {
            address = id.ToString(CultureInfo.InvariantCulture);
            return true;
        }
        address = string.Empty;
        return false;
    }

    private static string ConnectString(ulong id, int port) => $"+steam_connect {id.ToString(CultureInfo.InvariantCulture)} {port.ToString(CultureInfo.InvariantCulture)}";
    private static void QueueInvite(string value) { if (TryParse(value, out _, out _)) Interlocked.Exchange(ref _pending, value); }
    private static bool TryParse(string? value, out ulong id, out int port)
    {
        id = 0;
        port = 0;
        string[] fields = (value ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return fields.Length == 3 && fields[0] == "+steam_connect"
            && ulong.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out id) && id != 0
            && int.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is > 0 and <= 65535;
    }

    private static void QueueLaunchInvite()
    {
        string[] args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, "+steam_connect");
        if (index >= 0 && index + 2 < args.Length)
            QueueInvite(string.Join(' ', args[index], args[index + 1], args[index + 2]));
        if (SteamApps.GetLaunchCommandLine(out string launch, 1024) > 0)
        {
            string[] fields = launch.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            index = Array.IndexOf(fields, "+steam_connect");
            if (index >= 0 && index + 2 < fields.Length)
                QueueInvite(string.Join(' ', fields[index], fields[index + 1], fields[index + 2]));
        }
    }

    public static void Shutdown()
    {
        lock (Gate)
        {
            if (_stop is null) return;
            if (_endpointActive) { _shutdownRequested = true; return; }
            _stop.Cancel();
            _stop.Dispose();
            _stop = null;
            _joinCallback?.Dispose();
            _joinCallback = null;
            _launchCallback?.Dispose();
            _launchCallback = null;
            SteamAPI.Shutdown();
            _appId = 0;
            _shutdownRequested = false;
            Interlocked.Exchange(ref _pending, null);
        }
    }
}
