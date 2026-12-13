# Typed network data

`NetworkManager` sends a client owner's input to the server. `NetworkIdentity` stores the latest state for replication to observers. Both APIs accept ordinary C# data types; their public properties and fields must be supported by `System.Text.Json`. Use the same types on every peer.

```csharp
public sealed record MoveCommand(float Steering, string Username);
public sealed record PlayerState(string Username, float Speed);

private IDisposable? _subscription;

void StartNetworking(NetworkManager manager)
{
    _subscription = manager.SubscribeInput<MoveCommand>((identity, input) =>
    {
        identity.SetState(new PlayerState(input.Username, input.Steering));
    });
}

void SendMovement(NetworkManager manager, NetworkIdentity identity, float steering, string username)
{
    manager.SendCommand(identity, new MoveCommand(steering, username));
}

void ReadPlayer(NetworkIdentity identity)
{
    if (identity.TryGetState(out PlayerState? state))
        ShowName(state!.Username);
}

void StopNetworking() => _subscription?.Dispose();
```

Subscribe on the receiver and dispose the subscription when the script is disabled. `SendCommand` returns `false` if the input cannot be queued, including during replay or when the sender does not own the identity. Validate all values received from clients before using them. With client prediction, only one command per identity can be scheduled for a tick; combine that tick's inputs into one type. `SendCommandAtTick` schedules an explicit tick.

State is a single latest snapshot per identity, not a queue or separate value per type: include all replicated fields in one state type. Only the authoritative simulator should publish it. `SetState` replaces the previous snapshot and enforces the 1024-byte serialized limit; `TryGetState` returns false for missing, invalid, or differently typed data. Commands use the existing transport input limit (normally 252 bytes of payload). JSON and type identifiers count towards these limits. Type names and wire formats must match between peers. These APIs do not implement RPCs or automatic field synchronization; raw input and presentation APIs remain available.

`identity.IsLocalPlayer` is true when the identity is owned by this host or client and the local player ID is assigned. It is false offline and on a dedicated server. `manager.IsClient` and `manager.IsServer` both include host mode; use `IsClientOnly`, `IsServerOnly`, `IsHost`, `IsOffline`, or `IsNetworked` when a narrower check is needed. In this engine `IsLocalPlayer` checks ownership, so it also applies to other identities owned by the local player.
