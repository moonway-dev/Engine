using Engine.Core;
using Engine.Mathematics;

namespace Engine.Animation;

public enum AnimationNodeStateMachineSwitchMode
{
    Immediate,
    Sync,
    AtEnd,
}

public enum AnimationNodeStateMachineAdvanceMode
{
    Disabled,
    Enabled,
    Auto,
}

public sealed class AnimationNodeStateMachineTransition
{
    public string From { get; set; } = string.Empty;

    public string To { get; set; } = string.Empty;

    public float XfadeTime { get; set; } = 0.2f;

    public AnimationNodeStateMachineSwitchMode SwitchMode { get; set; } = AnimationNodeStateMachineSwitchMode.Immediate;

    public AnimationNodeStateMachineAdvanceMode AdvanceMode { get; set; } = AnimationNodeStateMachineAdvanceMode.Enabled;

    public string AdvanceCondition { get; set; } = string.Empty;

    public bool Reset { get; set; } = true;

    public int Priority { get; set; }
}

public sealed class AnimationNodeStateMachinePlayback
{
    private readonly AnimationNodeStateMachine _machine;
    private float _stateTime;
    private float _pendingSync = -1f;
    private string _travelTarget = string.Empty;
    private bool _stopped;

    public AnimationNodeStateMachinePlayback(AnimationNodeStateMachine machine) => _machine = machine;

    public string CurrentNode { get; private set; } = string.Empty;

    public string FadingFromNode { get; private set; } = string.Empty;

    public string PendingNode { get; private set; } = string.Empty;

    public float CurrentPlayPosition { get; private set; }

    public float CurrentLength { get; private set; }

    public float FadingPosition { get; private set; }

    public float FadingTime { get; private set; }

    public float FadingLength { get; private set; }

    public float CrossFadeTime { get; private set; }

    public string TravelTarget => _travelTarget;

    public bool IsPlaying => !string.IsNullOrEmpty(CurrentNode);

    public void Travel(string state, bool resetOnTeleport = true)
    {
        if (string.IsNullOrEmpty(state) || !_machine.States.ContainsKey(state))
            return;
        _stopped = false;
        if (string.Equals(state, CurrentNode, StringComparison.Ordinal))
        {
            _travelTarget = string.Empty;
            if (_machine.AllowTransitionToSelf)
                Restart(resetOnTeleport);
            return;
        }
        if (string.IsNullOrEmpty(CurrentNode))
        {
            Start(state, resetOnTeleport);
            return;
        }
        AnimationNodeStateMachineTransition? direct = _machine.FindTransition(CurrentNode, state);
        if (direct is not null)
        {
            _travelTarget = string.Empty;
            SwitchTo(state, direct, resetOnTeleport);
            return;
        }
        List<string> path = GetTravelPath(_machine, CurrentNode, state);
        if (path.Count <= 1)
        {
            _travelTarget = string.Empty;
            SwitchTo(state, null, resetOnTeleport);
            return;
        }
        _travelTarget = state;
        SwitchTo(path[1], _machine.FindTransition(CurrentNode, path[1]), resetOnTeleport);
    }

    public void Start(string state, bool reset = true)
    {
        if (string.IsNullOrEmpty(state) || !_machine.States.ContainsKey(state))
            return;
        _stopped = false;
        CurrentNode = state;
        FadingFromNode = string.Empty;
        PendingNode = string.Empty;
        _travelTarget = string.Empty;
        CurrentLength = 0f;
        FadingTime = 0f;
        _pendingSync = -1f;
        _stateTime = reset ? 0f : _stateTime;
        CurrentPlayPosition = reset ? 0f : CurrentPlayPosition;
    }

    public void Next()
    {
        if (string.IsNullOrEmpty(PendingNode))
            return;
        string target = PendingNode;
        PendingNode = string.Empty;
        if (string.Equals(_travelTarget, target, StringComparison.Ordinal))
            _travelTarget = string.Empty;
        SwitchTo(target, _machine.FindTransition(CurrentNode, target), true, force: true);
    }

    public void Stop()
    {
        _stopped = true;
        CurrentNode = string.Empty;
        FadingFromNode = string.Empty;
        PendingNode = string.Empty;
        _travelTarget = string.Empty;
        CurrentPlayPosition = 0f;
        CurrentLength = 0f;
        FadingTime = 0f;
        _stateTime = 0f;
        _pendingSync = -1f;
    }

    public List<string> GetTravelPath() =>
        GetTravelPath(_machine, CurrentNode, string.IsNullOrEmpty(_travelTarget) ? PendingNode : _travelTarget);

    internal void Advance(float delta, AnimationNodeContext context)
    {
        if (string.IsNullOrEmpty(CurrentNode))
        {
            if (_stopped)
                return;
            string start = _machine.ResolveStartState();
            if (string.IsNullOrEmpty(start))
                return;
            Start(start);
        }

        AnimationNode current = _machine.States[CurrentNode];
        float length = current.GetLength(context);
        CurrentLength = length;

        if (_pendingSync >= 0f)
        {
            _stateTime = length > 0f ? _pendingSync * length : 0f;
            _pendingSync = -1f;
        }

        _stateTime += delta;
        bool ended = length > 0f && _stateTime >= length;
        CurrentPlayPosition = length <= 0f
            ? _stateTime
            : current.Loop ? _stateTime % length : MathF.Min(_stateTime, length);

        if (!string.IsNullOrEmpty(FadingFromNode))
        {
            FadingTime += delta;
            FadingPosition += delta;
            FadingLength = _machine.States.TryGetValue(FadingFromNode, out AnimationNode? fading) ? fading.GetLength(context) : 0f;
            if (FadingTime >= CrossFadeTime)
            {
                FadingFromNode = string.Empty;
                FadingTime = 0f;
            }
        }

        if (!string.IsNullOrEmpty(PendingNode) && (length <= 0f || ended))
        {
            Next();
            return;
        }

        if (ended)
        {
            AnimationNodeStateMachineTransition? automatic = _machine.FindAutomaticTransition(CurrentNode, context);
            if (automatic is not null)
            {
                SwitchTo(automatic.To, automatic, automatic.Reset);
                return;
            }
            if (!string.IsNullOrEmpty(_travelTarget) && !string.Equals(_travelTarget, CurrentNode, StringComparison.Ordinal))
                ContinueTravel();
        }

        AnimationNodeStateMachineTransition? conditioned = _machine.FindConditionedTransition(CurrentNode, context);
        if (conditioned is not null)
            SwitchTo(conditioned.To, conditioned, conditioned.Reset);
    }

    internal void Emit(AnimationNodeContext context, List<AnimationStateEntry> output, float weight)
    {
        if (string.IsNullOrEmpty(CurrentNode))
            return;
        AnimationNode current = _machine.States[CurrentNode];
        float progress = CrossFadeTime <= 0f || string.IsNullOrEmpty(FadingFromNode)
            ? 1f
            : Math.Clamp(FadingTime / CrossFadeTime, 0f, 1f);
        if (progress < 1f && _machine.States.TryGetValue(FadingFromNode, out AnimationNode? fading))
            fading.Process(context, FadingPosition, weight * (1f - progress), output);
        current.Process(context, CurrentPlayPosition, weight * progress, output);
    }

    private void Restart(bool fromStart)
    {
        if (!fromStart)
            return;
        _stateTime = 0f;
        CurrentPlayPosition = 0f;
    }

    private void ContinueTravel()
    {
        string target = _travelTarget;
        if (string.Equals(target, CurrentNode, StringComparison.Ordinal))
        {
            _travelTarget = string.Empty;
            return;
        }
        AnimationNodeStateMachineTransition? direct = _machine.FindTransition(CurrentNode, target);
        if (direct is not null)
        {
            _travelTarget = string.Empty;
            SwitchTo(target, direct, true);
            return;
        }
        List<string> path = GetTravelPath(_machine, CurrentNode, target);
        if (path.Count > 1)
        {
            SwitchTo(path[1], _machine.FindTransition(CurrentNode, path[1]), true);
            return;
        }
        _travelTarget = string.Empty;
        SwitchTo(target, null, true);
    }

    private void SwitchTo(string state, AnimationNodeStateMachineTransition? transition, bool reset, bool force = false)
    {
        AnimationNodeStateMachineSwitchMode switchMode = transition?.SwitchMode ?? AnimationNodeStateMachineSwitchMode.Immediate;
        if (switchMode == AnimationNodeStateMachineSwitchMode.AtEnd && !force)
        {
            PendingNode = state;
            return;
        }

        float normalized = CurrentLength > 0f ? CurrentPlayPosition / CurrentLength : -1f;
        if (switchMode == AnimationNodeStateMachineSwitchMode.Sync)
        {
            FadingFromNode = CurrentNode;
            FadingPosition = CurrentPlayPosition;
            _pendingSync = normalized >= 0f ? normalized : 0f;
        }
        else
        {
            FadingFromNode = reset && !string.IsNullOrEmpty(CurrentNode) ? CurrentNode : string.Empty;
            FadingPosition = FadingFromNode.Length > 0 ? CurrentPlayPosition : 0f;
            _pendingSync = -1f;
        }

        FadingTime = 0f;
        CrossFadeTime = MathF.Max(0f, transition?.XfadeTime ?? _machine.DefaultCrossFadeTime);
        CurrentNode = state;
        CurrentLength = 0f;
        _stateTime = 0f;
        CurrentPlayPosition = 0f;
    }

    private static List<string> GetTravelPath(AnimationNodeStateMachine machine, string from, string to)
    {
        List<string> path = [];
        if (string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to))
            return path;
        if (string.Equals(from, to, StringComparison.Ordinal))
            return [from];
        Dictionary<string, string> cameFrom = new(StringComparer.Ordinal);
        Queue<string> queue = new();
        queue.Enqueue(from);
        HashSet<string> visited = new(StringComparer.Ordinal) { from };
        while (queue.Count > 0)
        {
            string current = queue.Dequeue();
            foreach (AnimationNodeStateMachineTransition transition in machine.Transitions)
            {
                if (!string.Equals(transition.From, current, StringComparison.Ordinal))
                    continue;
                if (!visited.Add(transition.To))
                    continue;
                cameFrom[transition.To] = current;
                if (string.Equals(transition.To, to, StringComparison.Ordinal))
                {
                    List<string> result = [to];
                    for (string? step = current; step is not null; step = cameFrom.TryGetValue(step, out string? previous) ? previous : null)
                        result.Add(step);
                    result.Reverse();
                    return result;
                }
                queue.Enqueue(transition.To);
            }
        }
        return path;
    }
}

public sealed class AnimationNodeStateMachine : AnimationNode
{
    public Dictionary<string, AnimationNode> States { get; } = new(StringComparer.Ordinal);

    public List<AnimationNodeStateMachineTransition> Transitions { get; } = [];

    public string StartState { get; set; } = string.Empty;

    public bool AllowTransitionToSelf { get; set; }

    public float DefaultCrossFadeTime { get; set; } = 0.2f;

    public AnimationNodeStateMachinePlayback Playback { get; }

    public AnimationNodeStateMachine() => Playback = new AnimationNodeStateMachinePlayback(this);

    public void AddNode(string name, AnimationNode node)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(node);
        node.Name = name;
        States[name] = node;
        if (string.IsNullOrEmpty(StartState))
            StartState = name;
    }

    public void RemoveNode(string name)
    {
        States.Remove(name);
        Transitions.RemoveAll(transition => transition.From == name || transition.To == name);
        if (string.Equals(StartState, name, StringComparison.Ordinal))
            StartState = States.Keys.FirstOrDefault() ?? string.Empty;
    }

    public void AddTransition(AnimationNodeStateMachineTransition transition)
    {
        ArgumentNullException.ThrowIfNull(transition);
        Transitions.Add(transition);
    }

    public AnimationNodeStateMachineTransition? FindTransition(string from, string to)
    {
        foreach (AnimationNodeStateMachineTransition transition in Transitions)
        {
            if (string.Equals(transition.From, from, StringComparison.Ordinal)
                && string.Equals(transition.To, to, StringComparison.Ordinal))
                return transition;
        }
        return null;
    }

    public string ResolveStartState()
    {
        if (!string.IsNullOrEmpty(StartState) && States.ContainsKey(StartState))
            return StartState;
        return States.Keys.FirstOrDefault() ?? string.Empty;
    }

    public override float GetLength(AnimationNodeContext context)
    {
        if (string.IsNullOrEmpty(Playback.CurrentNode) || !States.TryGetValue(Playback.CurrentNode, out AnimationNode? node))
            return 0f;
        return node.GetLength(context);
    }

    public override void Process(AnimationNodeContext context, float time, float weight, List<AnimationStateEntry> output)
    {
        Playback.Advance(context.Delta, context);
        Playback.Emit(context, output, weight);
    }

    internal AnimationNodeStateMachineTransition? FindAutomaticTransition(string from, AnimationNodeContext context)
    {
        AnimationNodeStateMachineTransition? best = null;
        foreach (AnimationNodeStateMachineTransition transition in Transitions)
        {
            if (!string.Equals(transition.From, from, StringComparison.Ordinal))
                continue;
            if (transition.AdvanceMode != AnimationNodeStateMachineAdvanceMode.Auto)
                continue;
            if (best is null || transition.Priority > best.Priority)
                best = transition;
        }
        return best;
    }

    internal AnimationNodeStateMachineTransition? FindConditionedTransition(string from, AnimationNodeContext context)
    {
        AnimationNodeStateMachineTransition? best = null;
        foreach (AnimationNodeStateMachineTransition transition in Transitions)
        {
            if (!string.Equals(transition.From, from, StringComparison.Ordinal))
                continue;
            if (transition.AdvanceMode != AnimationNodeStateMachineAdvanceMode.Enabled)
                continue;
            if (string.IsNullOrEmpty(transition.AdvanceCondition))
                continue;
            if (context.GetParameter(transition.AdvanceCondition, 0f) < 0.5f)
                continue;
            if (best is null || transition.Priority > best.Priority)
                best = transition;
        }
        return best;
    }
}