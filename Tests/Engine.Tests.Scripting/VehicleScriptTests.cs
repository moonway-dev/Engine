using System.Reflection;
using Engine.Audio;
using Engine.Mathematics;
using Engine.Physics;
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
        controller.Hud = new EntityReference(hud.Id);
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
        controller.Hud = new EntityReference(hud.Id);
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
        controller.Hud = new EntityReference(hud.Id);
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
            controller.Hud = new EntityReference(hud.Id);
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
            controller.Hud = new EntityReference(hud.Id);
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
        Engine.Scripting.Physics.SphereCaster = (origin, direction, distance, radius, ignore) =>
        {
            queried = true;
            Assert.Equal(camera.CollisionRadius, radius);
            Assert.Same(target, ignore);
            return new ScriptRayHit(origin + direction * 3f, -direction, 3f);
        };
        camera.OnStart();
        SetTime(1f / 60f);
        camera.OnUpdate();
        Assert.True(queried);
        Assert.InRange(Vector3.Distance(owner.Transform.Position, camera.LookOffset), 2.8999f, 2.9001f);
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
        Engine.Scripting.Physics.ImpulseApplier = null;
        Engine.Scripting.Physics.BodyChecker = null;
        SetTime(1f / 60f);
    }
}
