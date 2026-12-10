namespace Engine.RHI;

public static class RhiBootstrap
{
    public static RhiModule Create(RhiRequest request, string? requestedBackend = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        RHIConfiguration configuration = new()
        {
            ApplicationName = request.ApplicationName,
            EnableValidation = request.Validation,
            VSync = request.VSync,
            HeadlessExtent = request.HeadlessExtent,
            RayTracing = request.RayTracing,
            Temporal = request.Temporal.Normalized(),
            FramesInFlight = request.FramesInFlight,
        };
        return new RhiModule(Select(requestedBackend), configuration);
    }

    public static IRhiFactory Select(string? requestedBackend = null)
    {
        if (!string.IsNullOrWhiteSpace(requestedBackend))
        {
            if (!RhiBackendRegistry.TryParse(requestedBackend, out GraphicsBackend requested))
                throw new InvalidOperationException(
                    $"Unknown RHI backend '{requestedBackend}'. Available backends: {RhiBackendRegistry.AvailableNames}.");
            if (RhiBackendRegistry.Find(requested) is { } exact && exact.IsSupported())
                return exact;
            throw new InvalidOperationException(
                $"RHI backend '{requested}' is unavailable on this machine. Available backends: {RhiBackendRegistry.AvailableNames}.");
        }
        foreach (IRhiFactory candidate in RhiBackendRegistry.Factories)
        {
            if (candidate.Backend != GraphicsBackend.Null && candidate.IsSupported())
                return candidate;
        }
        if (RhiBackendRegistry.Find(GraphicsBackend.Null) is { } fallback)
            return fallback;
        throw new InvalidOperationException(
            $"No usable RHI backend is registered. Available backends: {RhiBackendRegistry.AvailableNames}.");
    }
}
