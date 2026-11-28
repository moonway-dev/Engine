using Engine.RHI;

namespace Engine.Rendering;

public interface IGameUiLayer
{
    bool Enabled { get; }

    ITexture Color { get; }

    ImageLayout CurrentLayout { get; }

    void Resize(uint width, uint height);

    void RenderOffscreen(ICommandBuffer commandBuffer);

    void RenderOnscreen(ICommandBuffer commandBuffer);
}
