using System.Reflection;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Engine.Audio;
using Engine.Core;
using Engine.Mathematics;
using Engine.Physics;
using Engine.Rendering;
using Engine.Scene;
using Engine.Scripting;
using Xunit;

namespace Engine.Tests.Scripting;

public sealed class VehicleScriptTests : IDisposable
{
    private readonly Engine.Scene.Scene _scene = new("Vehicle script tests");

    private T Attach<T>(GameObject owner) where T : ScriptBehaviour, new()
    {
        Script script = owner.AddComponent<Script>();
        T behaviour = new();
        typeof(ScriptBehaviour).GetProperty(nameof(ScriptBehaviour.Component))!.SetValue(behaviour, script);
        if (behaviour is LocalPlayerHud)
            typeof(Script).GetProperty(nameof(Script.Instance))!.SetValue(script, behaviour);
        return behaviour;
    }

    private static void SetTime(float delta, float fixedDelta = 1f / 60f)
    {
        typeof(Time).GetProperty(nameof(Time.DeltaTime))!.SetValue(null, delta);
        typeof(Time).GetProperty(nameof(Time.UnscaledDeltaTime))!.SetValue(null, delta);
        typeof(Time).GetProperty(nameof(Time.FixedDeltaTime))!.SetValue(null, fixedDelta);
    }

    [Fact]
    public void UsernameDisplayAppliesExistingPlayerNameWhenDocumentBecomesReady()
    {
        var manager = _scene.CreateObject("Manager").AddComponent<NetworkManager>();
        manager.Mode = NetworkMode.Client;
        manager.LocalPlayerId = 2;
        GameObject car = _scene.CreateObject("Existing player");
        var identity = car.AddComponent<NetworkIdentity>();
        identity.OwnerId = 1;
        identity.SetState(new VehicleState("moonway", 0f, []));
        GameObject tag = _scene.CreateObject("Username", car);
        UIDocument document = tag.AddComponent<UIDocument>();
        UsernameDisplay display = Attach<UsernameDisplay>(tag);

        display.OnStart();
        document.Backend = DispatchProxy.Create<IUIDocumentBackend, SettingsMenuTests.DocumentProxy>();
        var view = (SettingsMenuTests.DocumentProxy)document.Backend;
        display.OnUpdate();

        Assert.Equal("moonway", view.Text["UsernameText"]);
        Assert.True(view.Visible["UsernameTagRoot"]);
        document.Backend = DispatchProxy.Create<IUIDocumentBackend, SettingsMenuTests.DocumentProxy>();
        var reloaded = (SettingsMenuTests.DocumentProxy)document.Backend;
        display.OnUpdate();
        Assert.Equal("moonway", reloaded.Text["UsernameText"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RadioTimelineAdvancesWithoutLocalPlayers(bool backgroundStations)
    {
        IAudioClipLoader? previous = Engine.Scripting.Audio.Loader;
        Engine.Scripting.Audio.Loader = new FixedDurationLoader();
        try
        {
            GameObject owner = _scene.CreateObject("Radio");
            RadioManager radio = Attach<RadioManager>(owner);
            radio.BackgroundStations = backgroundStations;
            radio.Stations = [new RadioStation { Tracks = [new() { Clip = "a" }, new() { Clip = "b" }] },
                new RadioStation { Tracks = [new() { Clip = "c" }, new() { Clip = "d" }] }];
            radio.OnStart();
            radio.ApplyState(0, true, [0, 0], [1, 1], [0.75f, 0.75f]);
            SetTime(0.5f);
            radio.OnUpdate();
            Assert.Empty(owner.Children);
            Assert.Equal(1, radio.GetTrack(0));
            Assert.Equal(0.25f, radio.GetPosition(0), 3);
            Assert.Equal(backgroundStations ? 1 : 0, radio.GetTrack(1));
            Assert.Equal(backgroundStations ? 0.25f : 0.75f, radio.GetPosition(1), 3);
            radio.OnDestroy();
        }
        finally
        {
            Engine.Scripting.Audio.Loader = previous;
        }
    }

    private sealed class FixedDurationLoader : IAudioClipLoader
    {
        public void Preload(string clip) { }
        public bool IsClipReady(string clip) => true;
        public float? GetClipDuration(string clip) => 1f;
    }

    [Fact]
    public void NetworkRadioAdvancesAllStationsAndRestoresOfflineBehavior()
    {
        IAudioClipLoader? previous = Engine.Scripting.Audio.Loader;
        Engine.Scripting.Audio.Loader = new FixedDurationLoader();
        try
        {
            var manager = _scene.CreateObject("Manager").AddComponent<NetworkManager>();
            GameObject owner = _scene.CreateObject("Radio");
            var identity = owner.AddComponent<NetworkIdentity>();
            RadioManager radio = Attach<RadioManager>(owner);
            radio.BackgroundStations = false;
            radio.Stations = [new RadioStation { Tracks = [new() { Clip = "a" }, new() { Clip = "b" }] },
                new RadioStation { Tracks = [new() { Clip = "c" }, new() { Clip = "d" }] }];
            radio.OnStart();
            radio.ApplyState(0, true, [0, 0], [1, 1], [0f, 0f]);
            RadioNetwork network = Attach<RadioNetwork>(owner);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(RadioNetwork).GetField("_radio", flags)!.SetValue(network, radio);
            typeof(RadioNetwork).GetField("_network", flags)!.SetValue(network, manager);
            typeof(RadioNetwork).GetField("_identity", flags)!.SetValue(network, identity);
            SetTime(0.5f);
            manager.Mode = NetworkMode.Host;
            network.OnUpdate();
            radio.OnUpdate();
            Assert.Equal(0.5f, radio.GetPosition(0), 3);
            Assert.Equal(0.5f, radio.GetPosition(1), 3);
            radio.SelectStation(1);
            radio.OnUpdate();
            Assert.Equal(1, radio.GetTrack(0));
            Assert.Equal(1, radio.GetTrack(1));
            manager.Mode = NetworkMode.Offline;
            network.OnUpdate();
            radio.OnUpdate();
            Assert.Equal(0f, radio.GetPosition(0), 3);
            Assert.Equal(0.5f, radio.GetPosition(1), 3);
            manager.Mode = NetworkMode.Client;
            network.OnUpdate();
            network.OnDisable();
            radio.OnUpdate();
            Assert.Equal(0f, radio.GetPosition(0), 3);
            Assert.Equal(0, radio.GetTrack(1));
        }
        finally
        {
            Engine.Scripting.Audio.Loader = previous;
        }
    }

    [Theory]
    [InlineData(NetworkMode.Offline, 0, 0, true)]
    [InlineData(NetworkMode.Host, 1, 1, true)]
    [InlineData(NetworkMode.Host, 1, 2, false)]
    [InlineData(NetworkMode.Client, 0, 2, false)]
    [InlineData(NetworkMode.Client, 2, 2, true)]
    [InlineData(NetworkMode.Server, 1, 1, false)]
    public void LocalPlayerHudTracksNetworkOwnership(NetworkMode mode, int localId, int ownerId, bool visible)
    {
        var manager = _scene.CreateObject("Manager").AddComponent<NetworkManager>();
        manager.Mode = mode;
        typeof(NetworkManager).GetProperty(nameof(NetworkManager.LocalPlayerId))!.SetValue(manager, localId);
        GameObject player = _scene.CreateObject("Player");
        player.AddComponent<NetworkIdentity>().OwnerId = ownerId;
        GameObject hud = _scene.CreateObject("HUD");
        hud.SetParent(player);
        LocalPlayerHud controller = Attach<LocalPlayerHud>(player);
        controller.Hud = hud;
        controller.OnUpdate();
        Assert.Equal(visible, hud.Active);
        controller.OnDisable();
        Assert.False(hud.Active);
    }

    [Fact]
    public void RemoteHudStaysHiddenAcrossManagerShutdownAndRemoval()
    {
        var manager = _scene.CreateObject("Manager").AddComponent<NetworkManager>();
        manager.Mode = NetworkMode.Client;
        GameObject player = _scene.CreateObject("Remote");
        player.AddComponent<NetworkIdentity>().OwnerId = 2;
        GameObject hud = _scene.CreateObject("HUD");
        hud.SetParent(player);
        LocalPlayerHud controller = Attach<LocalPlayerHud>(player);
        controller.Hud = hud;
        controller.OnStart();
        Assert.False(hud.Active);
        manager.LocalPlayerId = 1;
        controller.OnUpdate();
        Assert.False(hud.Active);
        manager.Enabled = false;
        controller.OnUpdate();
        Assert.False(hud.Active);
        manager.Mode = NetworkMode.Offline;
        controller.OnUpdate();
        Assert.False(hud.Active);
        manager.Owner.RemoveComponent(manager);
        controller.OnUpdate();
        Assert.False(hud.Active);
    }

    [Fact]
    public void LocalHudWaitsForActiveManagerAndAssignedOwnership()
    {
        var inactive = _scene.CreateObject("Inactive manager").AddComponent<NetworkManager>();
        inactive.Enabled = false;
        var manager = _scene.CreateObject("Manager").AddComponent<NetworkManager>();
        manager.Mode = NetworkMode.Client;
        GameObject player = _scene.CreateObject("Local");
        player.AddComponent<NetworkIdentity>().OwnerId = 2;
        GameObject hud = _scene.CreateObject("HUD");
        hud.SetParent(player);
        LocalPlayerHud controller = Attach<LocalPlayerHud>(player);
        controller.Hud = hud;
        controller.OnStart();
        Assert.False(hud.Active);
        manager.LocalPlayerId = 2;
        controller.OnUpdate();
        Assert.True(hud.Active);
        manager.Enabled = false;
        controller.OnUpdate();
        Assert.False(hud.Active);
    }

    [Fact]
    public void OfflinePlayersShareOneHudAndTransferItWhenUnavailable()
    {
        (GameObject player, GameObject hud, LocalPlayerHud controller) CreatePlayer(string name)
        {
            GameObject player = _scene.CreateObject(name);
            player.AddComponent<NetworkIdentity>();
            GameObject hud = _scene.CreateObject(name + " HUD");
            hud.SetParent(player);
            LocalPlayerHud controller = Attach<LocalPlayerHud>(player);
            controller.Hud = hud;
            return (player, hud, controller);
        }
        var first = CreatePlayer("First");
        var second = CreatePlayer("Second");
        second.controller.OnUpdate();
        Assert.True(first.hud.Active);
        Assert.False(second.hud.Active);
        first.player.Active = false;
        second.controller.OnUpdate();
        Assert.False(first.hud.Active);
        Assert.True(second.hud.Active);
        first.player.Active = true;
        second.controller.OnUpdate();
        Assert.True(first.hud.Active);
        Assert.False(second.hud.Active);
        _scene.Remove(first.player);
        second.controller.OnUpdate();
        Assert.True(second.hud.Active);
    }

    [Fact]
    public void NetworkPlayersShareOneHudAndFollowOwnershipChanges()
    {
        var manager = _scene.CreateObject("Manager").AddComponent<NetworkManager>();
        manager.Mode = NetworkMode.Client;
        var players = new List<(NetworkIdentity identity, GameObject hud, LocalPlayerHud controller)>();
        foreach (int owner in new[] { 1, 1, 2 })
        {
            GameObject player = _scene.CreateObject("Player");
            NetworkIdentity identity = player.AddComponent<NetworkIdentity>();
            identity.OwnerId = owner;
            GameObject hud = _scene.CreateObject("HUD");
            hud.SetParent(player);
            LocalPlayerHud controller = Attach<LocalPlayerHud>(player);
            controller.Hud = hud;
            players.Add((identity, hud, controller));
        }
        players[0].controller.OnUpdate();
        Assert.All(players, player => Assert.False(player.hud.Active));
        manager.LocalPlayerId = 1;
        players[2].controller.OnUpdate();
        Assert.Equal(new[] { true, false, false }, players.Select(player => player.hud.Active));
        players[0].controller.Enabled = false;
        players[1].controller.OnUpdate();
        Assert.Equal(new[] { false, true, false }, players.Select(player => player.hud.Active));
        manager.LocalPlayerId = 2;
        players[1].controller.OnUpdate();
        Assert.Equal(new[] { false, false, true }, players.Select(player => player.hud.Active));
    }

    [Fact]
    public void RadioManagerCreatesAudioOnlyForLocalPlayer()
    {
        var network = _scene.CreateObject("Manager").AddComponent<NetworkManager>();
        network.Mode = NetworkMode.Host;
        typeof(NetworkManager).GetProperty(nameof(NetworkManager.LocalPlayerId))!.SetValue(network, 1);
        GameObject local = _scene.CreateObject("Local");
        local.Tag = "Player";
        local.AddComponent<NetworkIdentity>().OwnerId = 1;
        GameObject remote = _scene.CreateObject("Remote");
        remote.Tag = "Untagged";
        remote.AddComponent<NetworkIdentity>().OwnerId = 2;
        GameObject owner = _scene.CreateObject("Radio");
        RadioManager radio = Attach<RadioManager>(owner);
        radio.Stations = [new RadioStation()];
        radio.OnStart();
        radio.OnUpdate();
        Assert.Single(owner.Children, child => child.GetComponent<AudioSource>() is not null);
        radio.OnUpdate();
        Assert.Single(owner.Children, child => child.GetComponent<AudioSource>() is not null);
        GameObject second = _scene.CreateObject("Second local");
        second.Tag = "Player";
        radio.OnUpdate();
        Assert.Equal(2, owner.Children.Count(child => child.GetComponent<AudioSource>() is not null));
        second.Tag = "Untagged";
        radio.OnUpdate();
        Assert.Single(owner.Children, child => child.GetComponent<AudioSource>() is not null);
        radio.OnDestroy();
    }

    [Fact]
    public void RadioManagerCleansUpOwnedSourcesAcrossLifecycle()
    {
        _scene.CreateObject("Player").Tag = "Player";
        GameObject owner = _scene.CreateObject("Radio");
        GameObject unrelated = _scene.CreateObject("Unrelated audio");
        unrelated.SetParent(owner);
        AudioSource other = unrelated.AddComponent<AudioSource>();
        RadioManager radio = Attach<RadioManager>(owner);
        radio.Stations = [new RadioStation()];
        radio.OnStart();
        radio.OnUpdate();
        AudioSource source = owner.Children.Single(child => child != unrelated).GetComponent<AudioSource>()!;
        radio.OnDisable();
        Assert.True(source.Mute);
        radio.OnEnable();
        Assert.False(source.Mute);
        radio.OnDisable();
        radio.OnDestroy();
        Assert.Same(other, unrelated.GetComponent<AudioSource>());
        Assert.Single(owner.Children);
        RadioManager restarted = Attach<RadioManager>(owner);
        restarted.Stations = [new RadioStation()];
        restarted.OnStart();
        restarted.OnUpdate();
        Assert.Equal(2, owner.Children.Count);
        restarted.OnDestroy();
    }

    [Fact]
    public void RadioNetworkTransfersTracksAndPositionWithoutChangingLocalSelectionOrPower()
    {
        var hostScene = new Engine.Scene.Scene("Host");
        var hostManager = hostScene.CreateObject("Manager").AddComponent<NetworkManager>();
        hostManager.Mode = NetworkMode.Host;
        GameObject hostObject = hostScene.CreateObject("Radio");
        NetworkIdentity hostIdentity = hostObject.AddComponent<NetworkIdentity>();
        RadioManager host = Attach<RadioManager>(hostObject);
        RadioNetwork hostNetwork = Attach<RadioNetwork>(hostObject);
        var clientScene = new Engine.Scene.Scene("Client");
        var clientManager = clientScene.CreateObject("Manager").AddComponent<NetworkManager>();
        clientManager.Mode = NetworkMode.Client;
        GameObject clientObject = clientScene.CreateObject("Radio");
        NetworkIdentity clientIdentity = clientObject.AddComponent<NetworkIdentity>();
        RadioManager client = Attach<RadioManager>(clientObject);
        RadioNetwork clientNetwork = Attach<RadioNetwork>(clientObject);
        foreach (RadioManager radio in new[] { host, client })
        {
            radio.Stations = [new RadioStation { Tracks = [new(), new()] }, new RadioStation { Tracks = [new(), new()] }];
            radio.OnStart();
        }
        host.ApplyState(1, false, [0, 1], [1, 0], [1f, 4.5f]);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        void Bind(RadioNetwork network, RadioManager radio, NetworkManager manager, NetworkIdentity identity)
        {
            typeof(RadioNetwork).GetField("_radio", flags)!.SetValue(network, radio);
            typeof(RadioNetwork).GetField("_network", flags)!.SetValue(network, manager);
            typeof(RadioNetwork).GetField("_identity", flags)!.SetValue(network, identity);
        }
        Bind(hostNetwork, host, hostManager, hostIdentity);
        Bind(clientNetwork, client, clientManager, clientIdentity);
        hostNetwork.OnUpdate();
        clientIdentity.SetPresentationState(hostIdentity.PresentationState.Span);
        clientNetwork.OnUpdate();
        Assert.Equal(0, client.ActiveStation);
        Assert.True(client.Powered);
        Assert.Equal(1, client.GetTrack(1));
        Assert.Equal(0, client.GetNext(1));
        Assert.Equal(4.5f, client.GetPosition(1));
        host.TogglePower();
        host.SelectStation(0);
        client.TogglePower();
        client.SelectStation(1);
        Assert.False(client.Powered);
        Assert.Equal(1, client.ActiveStation);
        Assert.True(host.Powered);
        Assert.Equal(0, host.ActiveStation);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    [InlineData(144)]
    public void CameraTranslationTracksRenderPoseWithoutFrameDependentLag(int fps)
    {
        GameObject target = _scene.CreateObject("Car");
        GameObject owner = _scene.CreateObject("Camera");
        owner.AddComponent<Engine.Scene.Camera>();
        ChaseCamera camera = Attach<ChaseCamera>(owner);
        target.Tag = "Player";
        Vector3 position = Vector3.Zero;
        Engine.Scripting.Physics.InterpolatedPoseGetter = _ => (position, Quaternion.Identity);
        Engine.Scripting.Physics.LinearVelocityGetter = _ => new Vector3(20f, 0f, 0f);
        Engine.Scripting.Physics.SphereCaster = (_, _, _, _, _) => null;
        camera.OnStart();
        camera.OnEnable();
        SetTime(1f / fps);
        camera.OnUpdate();
        Vector3 offset = owner.Transform.Position - position;
        for (int frame = 1; frame <= fps * 2; frame++)
        {
            position = new Vector3(20f * frame / fps, 0f, 0f);
            camera.OnUpdate();
            Assert.InRange(Vector3.Distance(owner.Transform.Position - position, offset), 0f, 1e-4f);
        }
    }

    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    [InlineData(144)]
    public void CameraOrbitReturnUsesElapsedTimeInsteadOfFrameCount(int fps)
    {
        GameObject target = _scene.CreateObject("Car");
        GameObject owner = _scene.CreateObject("Camera");
        owner.AddComponent<Engine.Scene.Camera>();
        ChaseCamera camera = Attach<ChaseCamera>(owner);
        target.Tag = "Player";
        camera.OrbitIdleDelay = 0.3f;
        Engine.Scripting.Physics.InterpolatedPoseGetter = _ => (Vector3.Zero, Quaternion.Identity);
        camera.OnStart();
        typeof(ChaseCamera).GetField("_orbitYaw", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(camera, 1f);
        SetTime(1f / fps);
        for (int frame = 0; frame < fps * 2; frame++)
            camera.OnUpdate();
        float yaw = (float)typeof(ChaseCamera).GetField("_orbitYaw", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(camera)!;
        Assert.InRange(MathF.Abs(yaw - MathF.Exp(-camera.OrbitReturnSpeed * 1.7f)), 0f, 1e-4f);
    }

    [Fact]
    public void CameraCollisionUsesSphereRadiusAndIgnoresVehicle()
    {
        GameObject target = _scene.CreateObject("Car");
        GameObject owner = _scene.CreateObject("Camera");
        owner.AddComponent<Engine.Scene.Camera>();
        ChaseCamera camera = Attach<ChaseCamera>(owner);
        target.Tag = "Player";
        camera.CollisionMargin = 0.1f;
        Engine.Scripting.Physics.InterpolatedPoseGetter = _ => (Vector3.Zero, Quaternion.Identity);
        bool queried = false;
        Vector3 castOrigin = default;
        Engine.Scripting.Physics.SphereCaster = (origin, direction, distance, radius, ignore) =>
        {
            queried = true;
            castOrigin = origin;
            Assert.Equal(camera.CollisionRadius, radius);
            Assert.Same(target, ignore);
            return new ScriptRayHit(origin + direction * 3f, -direction, 3f);
        };
        camera.OnStart();
        SetTime(1f / 60f);
        camera.OnUpdate();
        Assert.True(queried);
        Assert.InRange(Vector3.Distance(owner.Transform.Position, castOrigin), 2.8999f, 2.9001f);
    }

    [Fact]
    public void TireTrails_WarmOnSpawnAndKeepDistinctMarksThroughIdleAndDestruction()
    {
        GameObject car = _scene.CreateObject("Car");
        WheelCollider wheel = _scene.CreateObject("Wheel", car).AddComponent<WheelCollider>();
        wheel.LocalAnchor = new Vector3(0.7f, -0.2f, 1.5f);
        CarController controller = Attach<CarController>(car);
        controller.OnStart();
        DecalTrail trail = Assert.Single(_scene.AllComponents.OfType<DecalTrail>());
        Assert.Equal("Materials/Effects/TireMark.mat", trail.MaterialAsset.Key);
        Assert.Empty(trail.Segments);

        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        MethodInfo update = typeof(CarController).GetMethod("UpdateTireMarks", flags)!;
        PropertyInfo contact = typeof(WheelCollider).GetProperty(nameof(WheelCollider.ContactPoint))!;
        typeof(WheelCollider).GetProperty(nameof(WheelCollider.IsGrounded))!.SetValue(wheel, true);
        FieldInfo smoke = typeof(CarController).GetField("_smokeIntensity", flags)!;
        SetTime(1f / 60f, 0.02f);
        void Sample(float x, float intensity)
        {
            smoke.SetValue(controller, intensity);
            contact.SetValue(wheel, new Vector3(x, 0f, 0f));
            update.Invoke(controller, null);
        }

        Sample(0f, 1f);
        Sample(0.07f, 1f);
        DecalTrailSegment first = Assert.Single(trail.Segments);
        Assert.Equal(0.7f, first.Strength, 5);
        for (int tick = 0; tick < 1100; tick++)
            Sample(1f, 0f);
        Assert.Equal(first, Assert.Single(trail.Segments));
        Sample(5f, 0.25f);
        Assert.Single(trail.Segments);
        Sample(5.07f, 0.25f);
        Assert.Equal(2, trail.Segments.Count);
        Assert.Equal(5f, trail.Segments[1].Start.X);
        Assert.Equal(0.55f, trail.Segments[1].Strength, 5);
        Assert.Equal(first, trail.Segments[0]);
        Assert.Equal(1f, trail.Opacity);

        controller.OnDisable();
        Sample(8f, 1f);
        Assert.Equal(2, trail.Segments.Count);
        controller.OnDestroy();
        car.Destroy();
        Assert.Same(trail, Assert.Single(_scene.AllComponents.OfType<DecalTrail>()));
        Assert.Equal(2, trail.Segments.Count);
        Assert.Equal(first, trail.Segments[0]);
        Assert.False(trail.Owner.Parent!.IsDontDestroyOnLoad);
        Assert.Null(trail.Owner.Parent.Parent);
    }

    [Fact]
    public void TireTrailsFollowSurfaceHeightAndDoNotAccumulateFastMovement()
    {
        GameObject car = _scene.CreateObject("Car");
        WheelCollider wheel = _scene.CreateObject("Wheel", car).AddComponent<WheelCollider>();
        wheel.LocalAnchor = new Vector3(0.7f, -0.2f, 1.5f);
        CarController controller = Attach<CarController>(car);
        controller.OnStart();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        MethodInfo update = typeof(CarController).GetMethod("UpdateTireMarks", flags)!;
        typeof(CarController).GetField("_smokeIntensity", flags)!.SetValue(controller, 1f);
        typeof(WheelCollider).GetProperty(nameof(WheelCollider.IsGrounded))!.SetValue(wheel, true);
        Vector3 normal = new Vector3(-0.5f, 1f, 0f).Normalized;
        Engine.Scripting.Physics.RayCaster = (origin, direction, distance, ignore) =>
        {
            Assert.Same(car, ignore);
            float travel = (origin.Y - origin.X * 0.5f) / (direction.X * 0.5f - direction.Y);
            Assert.InRange(travel, 0f, distance);
            return new ScriptRayHit(origin + direction * travel, normal, travel);
        };
        typeof(WheelCollider).GetField("_smoothedNormal", flags)!.SetValue(wheel, normal);
        void Sample(float x)
        {
            typeof(WheelCollider).GetProperty(nameof(WheelCollider.ContactPoint))!.SetValue(wheel, new Vector3(x, x * 0.5f, 0f));
            update.Invoke(controller, null);
        }
        Sample(0f);
        Sample(3f);
        DecalTrail trail = Assert.Single(_scene.AllComponents.OfType<DecalTrail>());
        Assert.Equal(24, trail.Segments.Count);
        Assert.Equal(3f, trail.Segments[^1].End.X, 5);
        Assert.All(trail.Segments, segment =>
        {
            Assert.Equal(segment.End.X * 0.5f, segment.End.Y, 5);
            Assert.InRange(Vector3.Distance(segment.EndNormal, normal), 0f, 1e-5f);
        });
        Sample(3f);
        Assert.Equal(24, trail.Segments.Count);
        Sample(20f);
        Assert.Equal(24, trail.Segments.Count);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void RemoteTireTrailsFollowRenderedPoseBetweenNetworkSnapshots(bool ownerPhysics, bool prediction)
    {
        NetworkManager manager = _scene.CreateObject("Manager").AddComponent<NetworkManager>();
        manager.Mode = NetworkMode.Client;
        manager.ClientPrediction = prediction;
        typeof(NetworkManager).GetProperty(nameof(NetworkManager.LocalPlayerId))!.SetValue(manager, 2);
        GameObject car = _scene.CreateObject("Remote car");
        car.AddComponent<Rigidbody>();
        NetworkIdentity identity = car.AddComponent<NetworkIdentity>();
        identity.OwnerId = 1;
        car.AddComponent<NetworkTransform>().OwnerSimulatesPhysics = ownerPhysics;
        WheelCollider wheel = _scene.CreateObject("Wheel", car).AddComponent<WheelCollider>();
        wheel.LocalAnchor = new Vector3(0.7f, -0.2f, 1.5f);
        CarController controller = Attach<CarController>(car);
        controller.OnStart();
        identity.SetState(new VehicleState("Remote", 1f, [new(0f, 0f, 0f)]));
        car.Transform.Position = new Vector3(100f, 0f, 0f);
        Engine.Scripting.Physics.RayCaster = (origin, direction, distance, ignore) =>
        {
            Assert.Same(car, ignore);
            Assert.InRange(origin.X, 0f, 2f);
            return new ScriptRayHit(new Vector3(origin.X, 0f, origin.Z), Vector3.Up, 0.1f);
        };
        SetTime(1f / 144f);
        for (int frame = 0; frame <= 10; frame++)
        {
            car.Transform.SetRenderPose(new Vector3(frame * 0.1f, 0f, 0f), Quaternion.Identity);
            controller.OnUpdate();
        }
        DecalTrail trail = Assert.Single(_scene.AllComponents.OfType<DecalTrail>());
        Assert.True(trail.Segments.Count >= 10);
        Assert.InRange(trail.Segments[^1].End.X, 1.64f, 1.701f);
        Assert.False(wheel.IsGrounded);
        int count = trail.Segments.Count;
        controller.OnFixedUpdate();
        Assert.Equal(count, trail.Segments.Count);
        Engine.Scripting.Physics.RayCaster = (_, _, _, _) => null;
        car.Transform.SetRenderPose(new Vector3(1.2f, 0f, 0f), Quaternion.Identity);
        controller.OnUpdate();
        Assert.Equal(count, trail.Segments.Count);
    }

    [Theory]
    [InlineData(0f, true)]
    [InlineData(0.04f, true)]
    [InlineData(0.06f, true)]
    [InlineData(0f, false)]
    public void IdleVehiclePreservesRigidbodyDampingAndInterpolation(float speed, bool grounded)
    {
        GameObject car = _scene.CreateObject("Car");
        Rigidbody body = car.AddComponent<Rigidbody>();
        body.LinearDamping = 0.02f;
        body.AngularDamping = 0.1f;
        body.Interpolation = RigidbodyInterpolation.Interpolate;
        WheelCollider wheel = _scene.CreateObject("Wheel", car).AddComponent<WheelCollider>();
        typeof(WheelCollider).GetProperty(nameof(WheelCollider.IsGrounded))!.SetValue(wheel, grounded);
        CarController controller = Attach<CarController>(car);
        Engine.Scripting.Physics.BodyChecker = _ => true;
        Engine.Scripting.Physics.LinearVelocityGetter = _ => new Vector3(speed, 0f, 0f);
        controller.OnStart();
        SetTime(1f / 144f, 1f / 60f);
        controller.OnFixedUpdate();
        Assert.Equal(0.02f, body.LinearDamping);
        Assert.Equal(0.1f, body.AngularDamping);
        Assert.Equal(RigidbodyInterpolation.Interpolate, body.Interpolation);
        body.LinearDamping = 0.03f;
        body.AngularDamping = 0.2f;
        controller.OnFixedUpdate();
        controller.OnDisable();
        Assert.Equal(0.03f, body.LinearDamping);
        Assert.Equal(0.2f, body.AngularDamping);
        Assert.Equal(RigidbodyInterpolation.Interpolate, body.Interpolation);
    }

    [Fact]
    public void VehicleForcesRunOnlyAtFixedRate()
    {
        GameObject owner = _scene.CreateObject("Car");
        GameObject child = _scene.CreateObject("Wheel");
        child.SetParent(owner);
        WheelCollider wheel = child.AddComponent<WheelCollider>();
        wheel.LocalAnchor = new Vector3(0.7f, -0.2f, 1.5f);
        CarController controller = Attach<CarController>(owner);
        controller.AllWheelDrive = true;
        controller.Downforce = 2.2f;
        controller.DragCoefficient = 0.65f;
        List<Vector3> impulses = [];
        Engine.Scripting.Physics.BodyChecker = _ => true;
        Engine.Scripting.Physics.LinearVelocityGetter = _ => new Vector3(20f, 0f, 0f);
        Engine.Scripting.Physics.ImpulseApplier = (_, impulse) => impulses.Add(impulse);
        controller.OnStart();
        SetTime(1f / 144f, 0.02f);
        for (int frame = 0; frame < 10; frame++)
            controller.OnUpdate();
        Assert.Empty(impulses);
        typeof(CarController).GetField("_throttle", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(controller, 1f);
        controller.OnFixedUpdate();
        Vector3 impulse = Assert.Single(impulses);
        Assert.InRange(impulse.X, -5.201f, -5.199f);
        Assert.InRange(impulse.Y, -17.601f, -17.599f);
        Assert.Equal(controller.MotorTorque, wheel.MotorTorque);
        controller.OnDisable();
        Assert.Equal(0f, wheel.MotorTorque);
    }

    [Fact]
    public void CarReplaySuppressesNetworkInputAndVisualEffects()
    {
        GameObject managerObject = _scene.CreateObject("Manager");
        NetworkManager manager = managerObject.AddComponent<NetworkManager>();
        manager.Mode = NetworkMode.Host;
        manager.LocalPlayerId = 1;
        GameObject owner = _scene.CreateObject("Car");
        owner.AddComponent<Rigidbody>();
        owner.AddComponent<BoxCollider>();
        NetworkIdentity identity = owner.AddComponent<NetworkIdentity>();
        identity.OwnerId = 1;
        owner.AddComponent<NetworkTransform>();
        GameObject wheelObject = _scene.CreateObject("Wheel");
        wheelObject.SetParent(owner);
        wheelObject.AddComponent<WheelCollider>();
        ParticleSystem smoke = owner.AddComponent<ParticleSystem>();
        smoke.Emission.RateOverTime = ParticleCurve.ConstantValue(42f);
        CarController controller = Attach<CarController>(owner);
        Script script = owner.Components.OfType<Script>().Single();
        typeof(Script).GetProperty(nameof(Script.Instance))!.SetValue(script, controller);
        List<Vector3> impulses = [];
        int sendCalls = 0;
        manager.BindInputSender((_, _) => { sendCalls++; return true; });
        Engine.Scripting.Physics.BodyChecker = _ => true;
        Engine.Scripting.Physics.LinearVelocityGetter = _ => Vector3.Zero;
        Engine.Scripting.Physics.ImpulseApplier = (_, impulse) => impulses.Add(impulse);
        controller.OnStart();
        typeof(CarController).GetField("_driveFlags", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(controller, (byte)0x01);
        typeof(CarController).GetField("_burnoutInput", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(controller, true);
        ParticleCurve expectedRate = smoke.Emission.RateOverTime;
        var physics = new PhysicsModule();
        physics.Initialize(ApplicationBuilder.Create().Build().Context);
        physics.AttachScene(_scene);
        physics.ReplayScripts = (_, _, _) =>
        {
            typeof(Time).GetProperty(nameof(Time.IsReplaying))!.SetValue(null, true);
            try
            {
                controller.OnReplayFixedUpdate();
            }
            finally
            {
                typeof(Time).GetProperty(nameof(Time.IsReplaying))!.SetValue(null, false);
            }
        };
        try
        {
            physics.ReplayFixedUpdate(new FrameTime(1f / 60f, 1f / 60f, 1f, 1f / 60f, 1, FixedTick: 2));

            Assert.Equal(0, sendCalls);
            Assert.NotEmpty(impulses);
            Assert.Equal(expectedRate, smoke.Emission.RateOverTime);
            Assert.False(manager.IsReplaying);
        }
        finally
        {
            controller.OnDisable();
            physics.Shutdown();
        }
    }

    [Theory]
    [InlineData(NetworkMode.Client, 2)]
    [InlineData(NetworkMode.Host, 1)]
    public void OwnerSimulatedCarInputIsSentByTheLocalClientAndHost(NetworkMode mode, int playerId)
    {
        NetworkManager manager = _scene.CreateObject("Manager").AddComponent<NetworkManager>();
        manager.Mode = mode;
        manager.LocalPlayerId = playerId;
        GameObject owner = _scene.CreateObject("Car");
        owner.AddComponent<Rigidbody>();
        owner.AddComponent<BoxCollider>();
        NetworkIdentity identity = owner.AddComponent<NetworkIdentity>();
        identity.OwnerId = playerId;
        owner.AddComponent<NetworkTransform>().OwnerSimulatesPhysics = true;
        GameObject wheelObject = _scene.CreateObject("Wheel");
        wheelObject.SetParent(owner);
        wheelObject.AddComponent<WheelCollider>();
        CarController controller = Attach<CarController>(owner);
        var sent = new List<byte[]>();
        NetworkIdentity? sentIdentity = null;
        manager.BindInputSender((target, input) =>
        {
            sentIdentity = target;
            sent.Add(input.ToArray());
            manager.DispatchInput(target, input);
            return true;
        });
        Engine.Scripting.Physics.BodyChecker = _ => true;
        typeof(CarController).GetField("_driveFlags", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(controller, (byte)0x09);
        controller.OnStart();
        controller.OnFixedUpdate();

        Assert.Same(identity, sentIdentity);
        Assert.True(NetworkData.TryDeserialize(Assert.Single(sent), out VehicleCommand? sentCommand));
        Assert.Equal((byte)0x09, sentCommand!.Flags);
        Assert.Equal(1f, (float)typeof(CarController).GetField("_throttle", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(controller)!);
        Assert.Equal(1f, (float)typeof(CarController).GetField("_steeringInput", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(controller)!);
        controller.OnDisable();
    }

    [Fact]
    public void PhysicsRollbackRestoresMarkedCarControllerFields()
    {
        GameObject owner = _scene.CreateObject("Car");
        owner.AddComponent<Rigidbody>();
        owner.AddComponent<BoxCollider>();
        CarController controller = Attach<CarController>(owner);
        Script script = owner.Components.OfType<Script>().Single();
        typeof(Script).GetProperty(nameof(Script.Instance))!.SetValue(script, controller);
        Set("_remoteAge", 0.35f);
        Set("_steer", -0.2f);
        Set("_throttle", 0.8f);
        Set("_burnoutInput", true);
        Set("_currentGear", 3);
        Set("_gearShiftTimer", 0.12f);
        Set("_audioLoad", 0.4f);

        var physics = new PhysicsModule();
        physics.Initialize(ApplicationBuilder.Create().Build().Context);
        physics.AttachScene(_scene);
        try
        {
            PhysicsRollbackSnapshot snapshot = physics.CaptureRollbackState();
            Set("_remoteAge", 1.5f);
            Set("_steer", 0.9f);
            Set("_throttle", -0.5f);
            Set("_burnoutInput", false);
            Set("_currentGear", 1);
            Set("_gearShiftTimer", 0.8f);
            Set("_audioLoad", 0.95f);

            physics.RestoreRollbackState(snapshot);

            Assert.Equal(0.35f, Get<float>("_remoteAge"));
            Assert.Equal(-0.2f, Get<float>("_steer"));
            Assert.Equal(0.8f, Get<float>("_throttle"));
            Assert.True(Get<bool>("_burnoutInput"));
            Assert.Equal(3, controller.CurrentGear);
            Assert.Equal(0.12f, Get<float>("_gearShiftTimer"));
            Assert.Equal(0.95f, Get<float>("_audioLoad"));
        }
        finally
        {
            physics.Shutdown();
        }

        void Set(string name, object value) => typeof(CarController).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(controller, value);
        T Get<T>(string name) => (T)typeof(CarController).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(controller)!;
    }

    [Fact]
    public void SimpleVehiclePhysicsRollbackReplaysFixedCommandsDeterministically()
    {
        GameObject ground = _scene.CreateObject("Ground");
        ground.Transform.Position = new Vector3(0f, -0.25f, 0f);
        ground.AddComponent<Rigidbody>().Kind = RigidBodyKind.Static;
        ground.AddComponent<BoxCollider>().Size = new Vector3(40f, 0.5f, 40f);

        GameObject car = _scene.CreateObject("Car");
        car.Transform.Position = new Vector3(0f, 0.95f, 0f);
        Rigidbody rigidbody = car.AddComponent<Rigidbody>();
        rigidbody.Mass = 1200f;
        rigidbody.LinearDamping = 0.02f;
        rigidbody.AngularDamping = 0.1f;
        BoxCollider chassis = car.AddComponent<BoxCollider>();
        chassis.Size = new Vector3(1.8f, 0.5f, 3.8f);
        chassis.Center = new Vector3(0f, 0.25f, 0f);

        WheelCollider[] wheels =
        [
            AddWheel("Front left", new Vector3(-0.75f, -0.15f, -1.35f)),
            AddWheel("Front right", new Vector3(0.75f, -0.15f, -1.35f)),
            AddWheel("Rear left", new Vector3(-0.75f, -0.15f, 1.35f)),
            AddWheel("Rear right", new Vector3(0.75f, -0.15f, 1.35f)),
        ];
        CarController controller = Attach<CarController>(car);
        Script script = car.Components.OfType<Script>().Single();
        typeof(Script).GetProperty(nameof(Script.Instance))!.SetValue(script, controller);

        var physics = new PhysicsModule { Gravity = new Vector3(0f, -9.81f, 0f) };
        var frame = new FrameTime(1f / 60f, 1f / 60f, 0, 1f / 60f, 0);
        Func<GameObject, Vector3>? oldVelocityGetter = Engine.Scripting.Physics.LinearVelocityGetter;
        Func<GameObject, Vector3>? oldAngularVelocityGetter = Engine.Scripting.Physics.AngularVelocityGetter;
        Func<GameObject, float>? oldMassGetter = Engine.Scripting.Physics.MassGetter;
        Func<GameObject, bool>? oldBodyChecker = Engine.Scripting.Physics.BodyChecker;
        Action<GameObject>? oldWaker = Engine.Scripting.Physics.Waker;
        Action<GameObject, Vector3>? oldImpulseApplier = Engine.Scripting.Physics.ImpulseApplier;
        Action<GameObject, Vector3>? oldAngularImpulseApplier = Engine.Scripting.Physics.AngularImpulseApplier;
        (float Throttle, float Steer, bool Handbrake, bool Burnout)[] commands =
        [
            (1f, 0.25f, false, false),
            (0.8f, -0.2f, false, false),
            (0.45f, 0.5f, true, false),
            (1f, -0.3f, false, true),
            (0f, 0f, false, false),
        ];
        physics.Initialize(ApplicationBuilder.Create().Build().Context);
        physics.AttachScene(_scene);
        Engine.Scripting.Physics.BodyChecker = obj => physics.TryGetBodyHandle(obj, out _);
        Engine.Scripting.Physics.LinearVelocityGetter = obj => physics.TryGetBodyHandle(obj, out var body)
            ? physics.World.GetBodyLinearVelocity(body)
            : Vector3.Zero;
        Engine.Scripting.Physics.AngularVelocityGetter = obj => physics.TryGetBodyHandle(obj, out var body)
            ? physics.World.GetBodyAngularVelocity(body)
            : Vector3.Zero;
        Engine.Scripting.Physics.MassGetter = obj => physics.TryGetBodyHandle(obj, out var body)
            ? physics.World.GetBodyMass(body)
            : 0f;
        Engine.Scripting.Physics.Waker = obj =>
        {
            if (physics.TryGetBodyHandle(obj, out var body))
                physics.World.SetBodyAwake(body, true);
        };
        Engine.Scripting.Physics.ImpulseApplier = (obj, impulse) =>
        {
            if (physics.TryGetBodyHandle(obj, out var body))
                physics.World.ApplyImpulse(body, impulse);
        };
        Engine.Scripting.Physics.AngularImpulseApplier = (obj, impulse) =>
        {
            if (physics.TryGetBodyHandle(obj, out var body))
                physics.World.ApplyAngularImpulse(body, impulse);
        };
        try
        {
            controller.OnStart();
            physics.PrepareFixedStep(frame);
            physics.FixedUpdate(frame);
            PhysicsRollbackSnapshot snapshot = physics.CaptureRollbackState();
            RunCommands();
            byte[] expectedWorld = physics.World.Simulation.Snapshot();
            Vector3 expectedPosition = car.Transform.Position;
            Vector3 expectedLinearVelocity = rigidbody.LinearVelocity;
            Vector3 expectedAngularVelocity = rigidbody.AngularVelocity;
            VehicleWheelState[] expectedWheels = wheels.Select(CaptureWheel).ToArray();
            float expectedRpm = controller.RpmNormalized;
            int expectedGear = controller.CurrentGear;

            physics.RestoreRollbackState(snapshot);
            RunCommands();

            Assert.Equal(expectedWorld, physics.World.Simulation.Snapshot());
            Assert.Equal(expectedPosition, car.Transform.Position);
            Assert.Equal(expectedLinearVelocity, rigidbody.LinearVelocity);
            Assert.Equal(expectedAngularVelocity, rigidbody.AngularVelocity);
            Assert.Equal(expectedWheels, wheels.Select(CaptureWheel).ToArray());
            Assert.Equal(expectedRpm, controller.RpmNormalized);
            Assert.Equal(expectedGear, controller.CurrentGear);
        }
        finally
        {
            controller.OnDisable();
            physics.Shutdown();
            Engine.Scripting.Physics.LinearVelocityGetter = oldVelocityGetter;
            Engine.Scripting.Physics.AngularVelocityGetter = oldAngularVelocityGetter;
            Engine.Scripting.Physics.MassGetter = oldMassGetter;
            Engine.Scripting.Physics.BodyChecker = oldBodyChecker;
            Engine.Scripting.Physics.Waker = oldWaker;
            Engine.Scripting.Physics.ImpulseApplier = oldImpulseApplier;
            Engine.Scripting.Physics.AngularImpulseApplier = oldAngularImpulseApplier;
        }

        void RunCommands()
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            foreach (var command in commands)
            {
                typeof(CarController).GetField("_throttle", flags)!.SetValue(controller, command.Throttle);
                typeof(CarController).GetField("_steeringInput", flags)!.SetValue(controller, command.Steer);
                typeof(CarController).GetField("_handbrake", flags)!.SetValue(controller, command.Handbrake);
                typeof(CarController).GetField("_burnoutInput", flags)!.SetValue(controller, command.Burnout);
                SetTime(1f / 60f);
                controller.OnFixedUpdate();
                physics.PrepareFixedStep(frame);
                physics.FixedUpdate(frame);
            }
        }

        WheelCollider AddWheel(string name, Vector3 anchor)
        {
            GameObject wheelObject = _scene.CreateObject(name);
            wheelObject.SetParent(car);
            WheelCollider wheel = wheelObject.AddComponent<WheelCollider>();
            wheel.LocalAnchor = anchor;
            wheel.Radius = 0.45f;
            wheel.Width = 0.28f;
            wheel.SuspensionDistance = 0.3f;
            wheel.Frequency = 2.2f;
            wheel.DampingRatio = 0.75f;
            return wheel;
        }

        static VehicleWheelState CaptureWheel(WheelCollider wheel) => new(
            wheel.IsGrounded, wheel.Load, wheel.SlipFraction, wheel.Compression,
            wheel.ContactPoint, wheel.MotorTorque, wheel.SteerAngle, wheel.BrakeTorque,
            typeof(WheelCollider).GetProperty("SpinAngularVelocity", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(wheel) is float spin ? spin : 0f);
    }

    [Fact]
    public async Task SimpleVehicleHostInputDispatchesBeforePhysicsAndAppearsInAuthoritativeFrame()
    {
        int port = GetAvailablePort();
        var hostScene = new Engine.Scene.Scene("SimpleVehicle host");
        var hostManager = hostScene.CreateObject("Manager").AddComponent<NetworkManager>();
        hostManager.Mode = NetworkMode.Host;
        var hostTransport = hostManager.Owner.AddComponent<TcpTransport>();
        hostTransport.Port = port;
        hostManager.Transport = new ComponentReference(hostTransport.Id);
        GameObject hostCar = hostScene.CreateObject("Car");
        hostCar.AddComponent<Rigidbody>();
        hostCar.AddComponent<BoxCollider>();
        NetworkIdentity hostIdentity = hostCar.AddComponent<NetworkIdentity>();
        hostIdentity.NetworkId = 42;
        hostIdentity.OwnerId = 1;
        hostCar.AddComponent<NetworkTransform>();
        CarController controller = Attach<CarController>(hostCar);
        Script hostScript = hostCar.Components.OfType<Script>().Single();
        typeof(Script).GetProperty(nameof(Script.Instance))!.SetValue(hostScript, controller);

        var clientScene = new Engine.Scene.Scene("SimpleVehicle client");
        var clientManager = clientScene.CreateObject("Manager").AddComponent<NetworkManager>();
        clientManager.Mode = NetworkMode.Client;
        var clientTransport = clientManager.Owner.AddComponent<TcpTransport>();
        clientTransport.Port = port;
        clientManager.Transport = new ComponentReference(clientTransport.Id);
        GameObject clientCar = clientScene.CreateObject("Car");
        var clientIdentity = clientCar.AddComponent<NetworkIdentity>();
        clientIdentity.NetworkId = 42;
        clientIdentity.OwnerId = 1;
        clientCar.AddComponent<NetworkTransform>();
        NetworkStatistics clientStatistics = clientManager.Owner.AddComponent<NetworkStatistics>();
        List<NetworkInputFrame> authoritativeFrames = [];
        clientManager.AuthoritativeInputReceived += authoritativeFrames.Add;

        var hostPhysics = new PhysicsModule();
        var clientPhysics = new PhysicsModule();
        hostPhysics.Initialize(ApplicationBuilder.Create().Build().Context);
        clientPhysics.Initialize(ApplicationBuilder.Create().Build().Context);
        hostPhysics.AttachScene(hostScene);
        clientPhysics.AttachScene(clientScene);
        float previousDeltaTime = Time.DeltaTime;
        float previousUnscaledDeltaTime = Time.UnscaledDeltaTime;
        float previousFixedDeltaTime = Time.FixedDeltaTime;
        bool controllerStarted = false;
        try
        {
            var frame = new FrameTime(1f / 60f, 1f / 60f, 0, 1f / 60f, 0);
            hostPhysics.Update(frame);
            clientPhysics.Update(frame);
            for (int i = 0; i < 300 && (clientManager.LocalPlayerId == 0 || clientStatistics.SnapshotsReceived == 0 || authoritativeFrames.Count == 0); i++)
            {
                hostPhysics.Update(frame);
                hostPhysics.PrepareFixedStep(frame);
                hostPhysics.FixedUpdate(frame);
                clientPhysics.Update(frame);
                clientPhysics.PrepareFixedStep(frame);
                await Task.Delay(5);
            }
            Assert.Equal(2, clientManager.LocalPlayerId);
            Assert.True(clientStatistics.SnapshotsReceived > 0);
            Assert.NotEmpty(authoritativeFrames);
            for (int i = 0; i < 100 && authoritativeFrames[^1].Tick < hostManager.SimulationTick; i++)
            {
                clientPhysics.Update(frame);
                clientPhysics.PrepareFixedStep(frame);
                await Task.Delay(2);
            }
            Assert.Equal(hostManager.SimulationTick, authoritativeFrames[^1].Tick);
            authoritativeFrames.Clear();

            controller.OnStart();
            controllerStarted = true;
            SetTime(1f / 60f);
            typeof(CarController).GetField("_driveFlags", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(controller, (byte)0x09);
            byte? receivedInput = null;
            float? throttleWhenReceived = null;
            hostManager.InputReceived += (identity, input) =>
            {
                if (!ReferenceEquals(identity, hostIdentity))
                    return;
                if (!NetworkData.TryDeserialize(input, out VehicleCommand? receivedCommand)) return;
                receivedInput = receivedCommand!.Flags;
                throttleWhenReceived = (float)typeof(CarController).GetField("_throttle", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(controller)!;
            };

            controller.OnFixedUpdate();
            hostPhysics.PrepareFixedStep(frame);
            Assert.Equal((byte)0x09, receivedInput);
            Assert.Equal(1f, throttleWhenReceived);
            Assert.Equal(1f, (float)typeof(CarController).GetField("_throttle", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(controller)!);
            long inputTick = hostManager.SimulationTick;
            hostPhysics.FixedUpdate(frame);

            for (int i = 0; i < 100 && authoritativeFrames.Count == 0; i++)
            {
                hostPhysics.Update(frame);
                clientPhysics.Update(frame);
                await Task.Delay(2);
            }
            Assert.Empty(authoritativeFrames);
            for (int i = 0; i < 100 && authoritativeFrames.Count == 0; i++)
            {
                clientPhysics.PrepareFixedStep(frame);
                clientPhysics.Update(frame);
                await Task.Delay(2);
            }
            NetworkInputFrame frameWithInput = Assert.Single(authoritativeFrames, inputFrame => inputFrame.Tick == inputTick);
            NetworkInputCommand command = Assert.Single(frameWithInput.Commands);
            Assert.Equal(1, command.PlayerId);
            Assert.Equal(42, command.EntityId);
            Assert.True(NetworkData.TryDeserialize(command.Input, out VehicleCommand? replicatedCommand));
            Assert.Equal((byte)0x09, replicatedCommand!.Flags);
            Assert.True(clientStatistics.SnapshotsReceived > 0);
        }
        finally
        {
            if (controllerStarted)
                controller.OnDisable();
            clientPhysics.Shutdown();
            hostPhysics.Shutdown();
            SetTime(previousDeltaTime, previousFixedDeltaTime);
            typeof(Time).GetProperty(nameof(Time.UnscaledDeltaTime))!.SetValue(null, previousUnscaledDeltaTime);
        }
    }

    private static int GetAvailablePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private readonly record struct VehicleWheelState(
        bool IsGrounded,
        float Load,
        float SlipFraction,
        float Compression,
        Vector3 ContactPoint,
        float MotorTorque,
        float SteerAngle,
        float BrakeTorque,
        float SpinAngularVelocity);

    [Theory]
    [InlineData("Audi_RS6")]
    [InlineData("Chevrolet_Camaro")]
    [InlineData("Lamborghini_Urus")]
    [InlineData("Mercedes")]
    public void CarEngineAudioRoutesThroughSfxMixer(string car)
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "Projects", "SimpleVehicle")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        string project = Path.Combine(directory.FullName, "Projects", "SimpleVehicle");
        using JsonDocument settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(project, "SimpleVehicle.project")));
        Guid sfxMixerId = settings.RootElement.GetProperty("AudioMixers").EnumerateArray()
            .Single(mixer => mixer.GetProperty("Name").GetString() == "SFX").GetProperty("Id").GetGuid();

        PrefabAsset prefab = PrefabAsset.Load(Path.Combine(project, "Prefabs", $"{car}.prefab"));
        var engineObjects = prefab.Snapshot.Objects.Where(obj => obj.Id == prefab.SourceRootId
            || obj.Name.StartsWith("EngineRPM_", StringComparison.Ordinal)
            || obj.Name.StartsWith("EngineIntake_", StringComparison.Ordinal)).ToArray();
        Assert.Equal(13, engineObjects.Length);
        Assert.All(engineObjects, obj =>
        {
            var source = Assert.Single(obj.Components, component => component.Type == nameof(AudioSource));
            Assert.Equal(sfxMixerId, source.Properties![nameof(AudioSource.MixerId)].GetGuid());
        });
    }

    [Fact]
    public void RadioRoutesEachStationThroughMusicMixer()
    {
        string projectRoot = Directory.CreateTempSubdirectory().FullName;
        IAudioClipLoader? previousLoader = Engine.Scripting.Audio.Loader;
        try
        {
            using Engine.Audio.AudioModule audio = new(projectRoot);
            audio.CreateMixer("Music", Path.Combine(projectRoot, "Test.project"));
            Engine.Scripting.Audio.Loader = audio;
            _scene.CreateObject("Player").Tag = "Player";
            GameObject hud = _scene.CreateObject("Radio");
            RadioManager radio = Attach<RadioManager>(hud);
            radio.Stations = [new(), new()];
            radio.OnStart();
            radio.OnUpdate();

            Assert.Single(hud.Children);
            Guid mixerId = audio.FindMixer("Music")!.Id;
            Assert.All(hud.Children, child => Assert.Equal(mixerId, child.GetComponent<Engine.Audio.AudioSource>()!.MixerId));
        }
        finally
        {
            Engine.Scripting.Audio.Loader = previousLoader;
            Directory.Delete(projectRoot, true);
        }
    }

    public void Dispose()
    {
        Engine.Scripting.Physics.InterpolatedPoseGetter = null;
        Engine.Scripting.Physics.LinearVelocityGetter = null;
        Engine.Scripting.Physics.SphereCaster = null;
        Engine.Scripting.Physics.RayCaster = null;
        Engine.Scripting.Physics.ImpulseApplier = null;
        Engine.Scripting.Physics.BodyChecker = null;
        SetTime(1f / 60f);
    }
}
