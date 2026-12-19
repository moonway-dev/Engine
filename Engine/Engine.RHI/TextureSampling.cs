using System.Runtime.CompilerServices;

namespace Engine.RHI;

public static class TextureSampling
{
    private sealed class State
    {
        internal readonly Dictionary<uint, ITextureView> Views = [];
        internal ITextureView? Current;
    }

    private static readonly ConditionalWeakTable<ITexture, State> States = new();
    private static long _revision;
    public static long Revision => Interlocked.Read(ref _revision);

    public static void Invalidate() => Interlocked.Increment(ref _revision);

    public static ITextureView? View(ITexture texture) => States.TryGetValue(texture, out State? state) ? state.Current : null;

    public static void SetFirstMip(IDevice device, ITexture texture, uint firstMip)
    {
        if (firstMip >= texture.MipLevels)
            throw new ArgumentOutOfRangeException(nameof(firstMip));
        State state = States.GetOrCreateValue(texture);
        if (!state.Views.TryGetValue(firstMip, out ITextureView? view))
        {
            view = device.CreateTextureView(texture, new TextureViewDescription
            {
                Type = texture.Dimension == TextureDimension.Texture2DArray ? TextureViewType.Texture2DArray : TextureViewType.Texture2D, BaseMipLevel = firstMip, MipLevelCount = texture.MipLevels - firstMip,
            });
            state.Views.Add(firstMip, view);
        }
        if (!ReferenceEquals(state.Current, view))
        {
            state.Current = view;
            Interlocked.Increment(ref _revision);
        }
    }

    public static void Release(ITexture texture)
    {
        if (!States.TryGetValue(texture, out State? state)) return;
        States.Remove(texture);
        Interlocked.Increment(ref _revision);
        foreach (ITextureView view in state.Views.Values) view.Dispose();
    }
}
