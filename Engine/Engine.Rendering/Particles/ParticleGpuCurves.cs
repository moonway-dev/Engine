using Engine.Mathematics;

namespace Engine.Rendering;

internal static class ParticleGpuCurves
{
    internal const int Samples = 65;
    internal const int Channels = 12;
    internal const int VectorCount = Samples * Channels * 2;

    internal static void Append(ParticleSystem system, List<Vector4> values)
    {
        for (int channel = 0; channel < Channels; channel++)
        {
            Vector4 integral0 = default, integral1 = default, previous0 = default, previous1 = default;
            for (int sample = 0; sample < Samples; sample++)
            {
                float time = sample / (float)(Samples - 1);
                Vector4 low = Evaluate(system, channel, time, 0f);
                Vector4 high = Evaluate(system, channel, time, 1f);
                if (channel == 7)
                {
                    if (sample > 0)
                    {
                        float step = system.Main.StartLifetime.Evaluate(0, 0) * MathUtil.DegToRad / (2f * (Samples - 1));
                        integral0 += (previous0 + low) * step;
                        integral1 += (previous1 + high) * step;
                    }
                    previous0 = low; previous1 = high;
                    low = integral0; high = integral1;
                }
                values.Add(low);
                values.Add(high);
            }
        }
    }

    private static Vector4 Evaluate(ParticleSystem system, int channel, float time, float random)
    {
        var main = system.Main;
        switch (channel)
        {
            case 0:
                return new Vector4(main.StartSize3D
                    ? Axes(main.StartSizeX, main.StartSizeY, main.StartSizeZ, time, random)
                    : Vector3.One * main.StartSize.Evaluate(time, random), main.StartSpeed.Evaluate(time, random));
            case 1:
                return new Vector4(main.StartRotation3D
                    ? Axes(main.StartRotationX, main.StartRotationY, main.StartRotationZ, time, random)
                    : new Vector3(0, 0, main.StartRotation.Evaluate(time, random)), 0);
            case 2:
                return Rgba(main.StartColor.Evaluate(time, random));
            case 3:
                var size = system.SizeOverLifetime;
                return new Vector4(!size.Enabled ? Vector3.One : size.SeparateAxes
                    ? Axes(size.X, size.Y, size.Z, time, random) : Vector3.One * Math.Max(0, size.Size.Evaluate(time, random)), 0);
            case 4:
                return system.ColorOverLifetime.Enabled ? Rgba(system.ColorOverLifetime.Color.Evaluate(time, random)) : new Vector4(1, 1, 1, 1);
            case 5:
                var speedSize = system.SizeBySpeed;
                return new Vector4(!speedSize.Enabled ? Vector3.One : speedSize.SeparateAxes
                    ? Axes(speedSize.X, speedSize.Y, speedSize.Z, time, random) : Vector3.One * Math.Max(0, speedSize.Size.Evaluate(time, random)), 0);
            case 6:
                return system.ColorBySpeed.Enabled ? Rgba(system.ColorBySpeed.Color.Evaluate(time, random)) : new Vector4(1, 1, 1, 1);
            case 7:
                var rotation = system.RotationOverLifetime;
                return new Vector4(!rotation.Enabled ? Vector3.Zero : rotation.SeparateAxes
                    ? Axes(rotation.X, rotation.Y, rotation.Z, time, random) : new Vector3(0, 0, rotation.AngularVelocity.Evaluate(time, random)), 0);
            case 8:
                var speedRotation = system.RotationBySpeed;
                return new Vector4(!speedRotation.Enabled ? Vector3.Zero : speedRotation.SeparateAxes
                    ? Axes(speedRotation.X, speedRotation.Y, speedRotation.Z, time, random) : new Vector3(0, 0, speedRotation.AngularVelocity.Evaluate(time, random)), 0);
            case 9 or 10:
                int index = channel - 9;
                if (!system.CustomData.Enabled || index >= system.CustomData.Channels.Count) return default;
                var custom = system.CustomData.Channels[index];
                return new Vector4(Axes(custom.X, custom.Y, custom.Z, time, random), custom.W.Evaluate(time, random));
            case 11:
                var sheet = system.TextureSheetAnimation;
                if (!sheet.Enabled) return new Vector4(0, 1, 1, 0);
                float columns = Math.Max(1, sheet.Tiles.X), rows = Math.Max(1, sheet.Tiles.Y);
                return new Vector4(sheet.FrameOverTime.Evaluate(time * Math.Max(1, sheet.Cycles), random), columns, rows,
                    (sheet.Animation == ParticleSheetAnimationType.SingleRow ? 1 : 0) | (sheet.FlipU ? 2 : 0) | (sheet.FlipV ? 4 : 0));
            default:
                return default;
        }
    }

    private static Vector3 Axes(ParticleCurve x, ParticleCurve y, ParticleCurve z, float time, float random) => new(x.Evaluate(time, random), y.Evaluate(time, random), z.Evaluate(time, random));
    private static Vector4 Rgba(Color color) => new(color.R, color.G, color.B, color.A);
}
