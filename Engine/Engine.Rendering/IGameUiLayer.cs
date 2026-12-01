using Engine.RHI;

namespace Engine.Rendering;

public interface IGameUiLayer
{
    bool Enabled { get; }

    bool Visible { get; }

    bool HasContent { get; }

    bool NeedsFrame { get; }

    ITexture Color { get; }

    ImageLayout CurrentLayout { get; }

    void Resize(uint width, uint height);

    void Render(ICommandBuffer commandBuffer);
}