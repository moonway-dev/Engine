namespace Engine.Scene;

internal static class HierarchyQueries
{
    internal static GameObject? FindPath(IReadOnlyList<GameObject> siblings, ReadOnlySpan<char> path, bool includeInactive)
    {
        int slash = path.IndexOf('/');
        ReadOnlySpan<char> segment = slash < 0 ? path : path[..slash];
        if (segment.IsEmpty)
            return null;
        for (int i = 0; i < siblings.Count; i++)
        {
            GameObject item = siblings[i];
            if ((!includeInactive && !item.Active) || !segment.SequenceEqual(item.Name))
                continue;
            if (slash < 0)
                return item;
            if (FindPath(item.Children, path[(slash + 1)..], includeInactive) is { } match)
                return match;
        }
        return null;
    }

    internal static GameObject? FindObject(IReadOnlyList<GameObject> siblings, string value, bool byTag, bool includeInactive)
    {
        for (int i = 0; i < siblings.Count; i++)
        {
            GameObject item = siblings[i];
            if (!includeInactive && !item.Active)
                continue;
            if (byTag ? item.CompareTag(value) : item.Name == value)
                return item;
            if (FindObject(item.Children, value, byTag, includeInactive) is { } match)
                return match;
        }
        return null;
    }

    internal static T? FindComponent<T>(IReadOnlyList<GameObject> siblings, bool includeInactive) where T : class
    {
        for (int i = 0; i < siblings.Count; i++)
        {
            GameObject item = siblings[i];
            if (!includeInactive && !item.Active)
                continue;
            if ((item.GetComponent<T>() ?? FindComponent<T>(item.Children, includeInactive)) is { } match)
                return match;
        }
        return null;
    }

    internal static IEnumerable<GameObject> Enumerate(IReadOnlyList<GameObject> siblings, bool includeInactive)
    {
        Stack<(IReadOnlyList<GameObject> Siblings, int Index)>? pending = null;
        int index = 0;
        while (true)
        {
            if (index >= siblings.Count)
            {
                if (pending is null || !pending.TryPop(out var next))
                    yield break;
                (siblings, index) = next;
                continue;
            }
            GameObject item = siblings[index++];
            if (!includeInactive && !item.Active)
                continue;
            yield return item;
            if (item.Children.Count == 0)
                continue;
            if (index < siblings.Count)
                (pending ??= new()).Push((siblings, index));
            siblings = item.Children;
            index = 0;
        }
    }

    internal static IEnumerable<T> Components<T>(IReadOnlyList<GameObject> siblings, bool includeInactive, GameObject? self = null) where T : class
    {
        if (self is not null)
        {
            foreach (T component in self.GetComponents<T>())
                yield return component;
            if (!includeInactive && !self.IsActiveInHierarchy)
                yield break;
        }
        foreach (GameObject item in Enumerate(siblings, includeInactive))
        {
            IReadOnlyList<Component> components = item.Components;
            for (int i = 0; i < components.Count; i++)
                if (GameObject.Match<T>(components[i]) is { } match)
                    yield return match;
        }
    }
}
