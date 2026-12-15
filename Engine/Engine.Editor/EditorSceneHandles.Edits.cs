using Engine.Editor.Commands;
using Engine.Editor.Documents;
using Engine.Scene;
using System.Reflection;

namespace Engine.Editor;

internal sealed partial class EditorSceneHandles
{
    private readonly Dictionary<string, Edit> _edits = [];

    private sealed class Edit(SceneDocument document, Guid owner, string member, object before, bool transform) : IEditorCommand
    {
        public string Name => member;
        private readonly object _before = before;
        public object Value { get; set; } = before;
        public bool Changed => !_before.Equals(Value);

        public void Execute() => Write(Value);
        public void Undo() => Write(_before);

        public void Write(object value)
        {
            object? target = Target(document, owner, transform);
            if (target is null)
                return;
            Type type = target.GetType();
            if (type.GetProperty(member) is { CanWrite: true } property)
                property.SetValue(target, value);
            else if (type.GetField(member) is { IsInitOnly: false } field)
                field.SetValue(target, value);
            else
                throw new InvalidOperationException($"Cannot edit {type.Name}.{member}.");
        }
    }

    private sealed class Group(Edit[] edits) : IEditorCommand
    {
        public string Name => edits[0].Name;

        public void Execute()
        {
            foreach (Edit edit in edits)
                edit.Execute();
        }

        public void Undo()
        {
            for (int i = edits.Length - 1; i >= 0; i--)
                edits[i].Undo();
        }
    }

    private static object? Target(SceneDocument document, Guid owner, bool transform)
    {
        if (transform)
            return document.Scene.FindById(owner)?.Transform;
        Component? component = document.Scene.FindComponentById(owner);
        return component is Script script ? script.Instance : component;
    }

    public override void SetValue<T>(string member, T value)
    {
        if (!_moved || !IsDragging)
            return;
        if (!_edits.TryGetValue(member, out Edit? edit))
        {
            bool transform = _owner == Guid.Empty;
            Guid owner = transform ? _document.SelectedObjectId!.Value : _owner;
            if (Target(_document, owner, transform) is not { } target)
                return;
            Type type = target.GetType();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public;
            object? current = type.GetProperty(member, flags)?.GetValue(target) ?? type.GetField(member, flags)?.GetValue(target);
            if (current is not T before)
                throw new ArgumentException($"Expected a public {typeof(T).Name} property or field {type.Name}.{member}.", nameof(member));
            if (EqualityComparer<T>.Default.Equals(before, value))
                return;
            _edits.Add(member, edit = new Edit(_document, owner, member, before, transform));
        }
        if (edit.Value.Equals(value))
            return;
        edit.Write(value);
        edit.Value = value;
    }

    private void FinishEdits(bool commit)
    {
        if (_edits.Count == 0)
            return;
        Edit[] edits = _edits.Values.Where(edit => edit.Changed).ToArray();
        _edits.Clear();
        if (edits.Length == 0)
            return;
        Group group = new(edits);
        if (commit)
            _document.Execute(group, false);
        else
            group.Undo();
    }
}
