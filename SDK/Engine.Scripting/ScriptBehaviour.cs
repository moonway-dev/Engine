namespace Engine.Scripting;

using Engine.Mathematics;
using Engine.Scene;

public interface IReplayableFixedScript
{
    void OnReplayFixedUpdate();
}

public abstract class ScriptBehaviour : IAudioFilterRead, IScriptInstance
{
    public Script Component { get; internal set; } = null!;

    public GameObject Owner => Component.Owner;

    public Transform Transform => Owner.Transform;

    public Engine.Scene.Scene Scene => Owner.Scene;

    public string Name => Owner.Name;

    public bool Enabled { get; set; } = true;

    public bool IsActive => Component.IsActiveInHierarchy && Enabled;

    public virtual void OnEnable()
    {
    }

    public virtual void OnStart()
    {
    }

    public virtual void OnUpdate()
    {
    }

    public virtual void OnFixedUpdate()
    {
    }

    public virtual void OnDisable()
    {
    }

    public virtual void OnAudioFilterRead(float[] data, int channels)
    {
    }

    public virtual void OnDestroy()
    {
    }

    public virtual void OnSceneGUI(SceneHandles handles) { }

    public bool CompareTag(string tag) => Owner.CompareTag(tag);

    public T? GetComponent<T>() where T : class => Owner.GetComponent<T>();

    public bool TryGetComponent<T>(out T component) where T : class => Owner.TryGetComponent(out component);

    public IEnumerable<T> GetComponents<T>() where T : class => Owner.GetComponents<T>();

    public T? GetComponentInChildren<T>(bool includeInactive = false) where T : class =>
        Owner.GetComponentInChildren<T>(includeInactive);

    public IEnumerable<T> GetComponentsInChildren<T>() where T : class => Owner.GetComponentsInChildren<T>();

    public IEnumerable<T> GetComponentsInChildren<T>(bool includeInactive) where T : class =>
        Owner.GetComponentsInChildren<T>(includeInactive);

    public T? GetComponentInParent<T>(bool includeInactive = false) where T : class =>
        Owner.GetComponentInParent<T>(includeInactive);

    public IEnumerable<T> GetComponentsInParent<T>(bool includeInactive = false) where T : class =>
        Owner.GetComponentsInParent<T>(includeInactive);

    public Component? GetComponent(Type componentType) => Owner.GetComponent(componentType);

    public T AddComponent<[
        System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicProperties | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.NonPublicProperties | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicFields | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.Interfaces)] T>() where T : Component, new() => Owner.AddComponent<T>();

    public GameObject? Find(string name) => Scene.Find(name);

    public GameObject? FindWithTag(string tag) => Scene.FindWithTag(tag);

    public IEnumerable<GameObject> FindAllWithTag(string tag) => Scene.FindAllWithTag(tag);

    public T? FindFirstObjectByType<T>(bool includeInactive = false) where T : class =>
        Scene.FindFirstObjectByType<T>(includeInactive);

    public T? FindAnyObjectByType<T>(bool includeInactive = false) where T : class =>
        Scene.FindAnyObjectByType<T>(includeInactive);

    public IEnumerable<T> FindObjectsByType<T>(bool includeInactive = false) where T : class =>
        Scene.FindObjectsByType<T>(includeInactive);

    public GameObject CreateChild(string name)
    {
        GameObject child = Scene.CreateObject(name);
        child.SetParent(Owner);
        return child;
    }

    public void Destroy(GameObject gameObject) => gameObject.Destroy();

    public void DontDestroyOnLoad(GameObject gameObject) => gameObject.DontDestroyOnLoad();

    public void Log(string message) => Engine.Scripting.Log.Info(Name, message);

    public Vector3 GetLinearVelocity() => Physics.GetLinearVelocity(Owner);

    public void SetLinearVelocity(Vector3 velocity) => Physics.SetLinearVelocity(Owner, velocity);

    public Vector3 GetAngularVelocity() => Physics.GetAngularVelocity(Owner);

    public void SetAngularVelocity(Vector3 velocity) => Physics.SetAngularVelocity(Owner, velocity);

    public void AddImpulse(Vector3 impulse) => Physics.AddImpulse(Owner, impulse);

    public void AddImpulseAtPoint(Vector3 impulse, Vector3 point) => Physics.AddImpulseAtPoint(Owner, impulse, point);

    public void AddAngularImpulse(Vector3 impulse) => Physics.AddAngularImpulse(Owner, impulse);

    public float GetMass() => Physics.GetMass(Owner);

    public bool HasRigidBody() => Physics.HasBody(Owner);

    public bool IsGrounded(float distance = 0.2f) => Physics.IsGrounded(Owner, distance);

    public ScriptRayHit? RayCast(Vector3 direction, float maximumDistance, GameObject? ignore = null) =>
        Physics.RayCast(Transform.Position, direction, maximumDistance, ignore);
}
