using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Rendering;

[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Metadata,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(ParticleMainModule))]
[JsonSerializable(typeof(ParticleEmissionModule))]
[JsonSerializable(typeof(ParticleShapeModule))]
[JsonSerializable(typeof(ParticleVelocityOverLifetimeModule))]
[JsonSerializable(typeof(ParticleLimitVelocityModule))]
[JsonSerializable(typeof(ParticleInheritVelocityModule))]
[JsonSerializable(typeof(ParticleLifetimeByEmitterSpeedModule))]
[JsonSerializable(typeof(ParticleForceOverLifetimeModule))]
[JsonSerializable(typeof(ParticleColorOverLifetimeModule))]
[JsonSerializable(typeof(ParticleColorBySpeedModule))]
[JsonSerializable(typeof(ParticleSizeOverLifetimeModule))]
[JsonSerializable(typeof(ParticleSizeBySpeedModule))]
[JsonSerializable(typeof(ParticleRotationOverLifetimeModule))]
[JsonSerializable(typeof(ParticleRotationBySpeedModule))]
[JsonSerializable(typeof(ParticleExternalForcesModule))]
[JsonSerializable(typeof(ParticleNoiseModule))]
[JsonSerializable(typeof(ParticleCollisionModule))]
[JsonSerializable(typeof(ParticleTriggerModule))]
[JsonSerializable(typeof(ParticleSubEmittersModule))]
[JsonSerializable(typeof(ParticleTextureSheetAnimationModule))]
[JsonSerializable(typeof(ParticleTrailModule))]
[JsonSerializable(typeof(ParticleLightsModule))]
[JsonSerializable(typeof(ParticleCustomDataModule))]
[JsonSerializable(typeof(ParticleRendererModule))]
[JsonSerializable(typeof(ParticleMeshEntry))]
[JsonSerializable(typeof(ParticleBurst))]
[JsonSerializable(typeof(ParticleCollisionPlane))]
[JsonSerializable(typeof(ParticleSubEmitter))]
[JsonSerializable(typeof(ParticleCustomDataChannel))]
[JsonSerializable(typeof(ParticleCurve))]
[JsonSerializable(typeof(ParticleCurveKey))]
[JsonSerializable(typeof(ParticleGradient))]
[JsonSerializable(typeof(ParticleGradientKey))]
[JsonSerializable(typeof(ParticleGradientAlphaKey))]
internal sealed partial class ParticleModuleJsonContext : JsonSerializerContext
{
    private static readonly Type[] Types =
    [
        typeof(ParticleMainModule), typeof(ParticleEmissionModule), typeof(ParticleShapeModule),
        typeof(ParticleVelocityOverLifetimeModule), typeof(ParticleLimitVelocityModule),
        typeof(ParticleInheritVelocityModule), typeof(ParticleLifetimeByEmitterSpeedModule),
        typeof(ParticleForceOverLifetimeModule), typeof(ParticleColorOverLifetimeModule),
        typeof(ParticleColorBySpeedModule), typeof(ParticleSizeOverLifetimeModule),
        typeof(ParticleSizeBySpeedModule), typeof(ParticleRotationOverLifetimeModule),
        typeof(ParticleRotationBySpeedModule), typeof(ParticleExternalForcesModule),
        typeof(ParticleNoiseModule), typeof(ParticleCollisionModule), typeof(ParticleTriggerModule),
        typeof(ParticleSubEmittersModule), typeof(ParticleTextureSheetAnimationModule),
        typeof(ParticleTrailModule), typeof(ParticleLightsModule), typeof(ParticleCustomDataModule),
        typeof(ParticleRendererModule), typeof(ParticleMeshEntry), typeof(ParticleBurst),
        typeof(ParticleCollisionPlane), typeof(ParticleSubEmitter), typeof(ParticleCustomDataChannel),
        typeof(ParticleCurve), typeof(ParticleCurveKey), typeof(ParticleGradient),
        typeof(ParticleGradientKey), typeof(ParticleGradientAlphaKey),
    ];

    internal static ParticleModuleJsonContext Instance { get; } = new(new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { MathJsonConverterFactory.Instance },
    });

    internal static void Register()
    {
        foreach (Type type in Types)
            SceneSerializer.RegisterJsonTypeInfo(Instance.GetTypeInfo(type)!);
    }
}
