using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using AvaloniaKey = Avalonia.Input.Key;
using AvaloniaMouseButton = Avalonia.Input.MouseButton;
using AvaloniaRawInputModifiers = Avalonia.Input.RawInputModifiers;
using Engine.Mathematics;
using Engine.Platform;

namespace Engine.UI;

internal sealed class AvaloniaInputRouter : IDisposable
{
    private readonly IWindow _window;
    private readonly Func<Vector2, Point?> _pointer;
    private bool _disposed;
    private TopLevel? _hoverTarget;
    private TopLevel? _keyboardTarget;
    private TopLevel? _captureTarget;
    private Point _capturePoint;
    private int _pressedButtons;

    public AvaloniaInputRouter(IWindow window, Func<Vector2, Point?> pointer)
    {
        _window = window;
        _pointer = pointer;
        window.MouseMoved += OnMouseMoved;
        window.MouseButtonPressed += OnMouseButtonPressed;
        window.MouseButtonReleased += OnMouseButtonReleased;
        window.MouseScrolled += OnMouseScrolled;
        window.KeyPressed += OnKeyPressed;
        window.KeyReleased += OnKeyReleased;
        window.TextInput += OnTextInput;
    }

    public TopLevel? Target { get; set; }

    public bool InputEnabled { get; set; }

    public Func<Vector2, (TopLevel Target, Point Point)?>? AlternatePointer { get; init; }

    private (TopLevel Target, Point Point)? Pick(Vector2 position)
    {
        var hit = AlternatePointer?.Invoke(position);
        if (hit is null && Target is { } screen && _pointer(position) is { } point)
            hit = (screen, point);
        if (_captureTarget is null)
            return hit;
        _capturePoint = hit is { } next && ReferenceEquals(next.Target, _captureTarget) ? next.Point : new Point(-1, -1);
        return (_captureTarget, _capturePoint);
    }

    public void ReleaseTarget(TopLevel? target)
    {
        if (target is null)
            return;
        if (ReferenceEquals(_hoverTarget, target))
            _hoverTarget = null;
        if (ReferenceEquals(_keyboardTarget, target))
            _keyboardTarget = null;
        if (ReferenceEquals(_captureTarget, target))
        {
            _captureTarget = null;
            _pressedButtons = 0;
        }
    }

    private void OnMouseMoved(Vector2 position)
    {
        if (!InputEnabled)
            return;
        var hit = Pick(position);
        AvaloniaRawInputModifiers mapped = ToModifiers(_window.Keyboard.Modifiers);
        if (_hoverTarget is { } previous && !ReferenceEquals(previous, hit?.Target))
            UiDispatcher.Post(() => previous.MouseMove(new Point(-1, -1), mapped));
        _hoverTarget = hit?.Target;
        if (hit is { } next)
            UiDispatcher.Post(() => next.Target.MouseMove(next.Point, mapped));
    }

    private void OnMouseButtonPressed(MouseButton button, KeyModifiers modifiers)
    {
        if (!InputEnabled || Pick(_window.Mouse.Position) is not { } hit)
            return;
        _keyboardTarget = _captureTarget = hit.Target;
        _capturePoint = hit.Point;
        _pressedButtons |= 1 << (int)button;
        AvaloniaMouseButton mapped = ToMouseButton(button);
        AvaloniaRawInputModifiers raw = ToModifiers(modifiers);
        UiDispatcher.Post(() => hit.Target.MouseDown(hit.Point, mapped, raw));
    }

    private void OnMouseButtonReleased(MouseButton button, KeyModifiers modifiers)
    {
        var hit = InputEnabled ? Pick(_window.Mouse.Position) : null;
        _pressedButtons &= ~(1 << (int)button);
        if (_pressedButtons == 0)
            _captureTarget = null;
        if (hit is not { } next)
            return;
        AvaloniaMouseButton mapped = ToMouseButton(button);
        AvaloniaRawInputModifiers raw = ToModifiers(modifiers);
        UiDispatcher.Post(() => next.Target.MouseUp(next.Point, mapped, raw));
    }

    private void OnMouseScrolled(Vector2 delta)
    {
        if (!InputEnabled || Pick(_window.Mouse.Position) is not { } hit)
            return;
        Vector scroll = new(delta.X, delta.Y);
        AvaloniaRawInputModifiers mapped = ToModifiers(_window.Keyboard.Modifiers);
        UiDispatcher.Post(() => hit.Target.MouseWheel(hit.Point, scroll, mapped));
    }

    private void OnKeyPressed(KeyCode key, KeyModifiers modifiers)
    {
        if (!InputEnabled || (_keyboardTarget ?? Target) is not { } target || ToKey(key) is not { } mapped || mapped == AvaloniaKey.None)
            return;
        AvaloniaRawInputModifiers raw = ToModifiers(modifiers);
        UiDispatcher.Post(() => target.KeyPress(mapped, raw, Avalonia.Input.PhysicalKey.None, null));
    }

    private void OnKeyReleased(KeyCode key, KeyModifiers modifiers)
    {
        if (!InputEnabled || (_keyboardTarget ?? Target) is not { } target || ToKey(key) is not { } mapped || mapped == AvaloniaKey.None)
            return;
        AvaloniaRawInputModifiers raw = ToModifiers(modifiers);
        UiDispatcher.Post(() => target.KeyRelease(mapped, raw, Avalonia.Input.PhysicalKey.None, null));
    }

    private void OnTextInput(string text)
    {
        if (!InputEnabled || (_keyboardTarget ?? Target) is not { } target || string.IsNullOrEmpty(text))
            return;
        string value = text;
        UiDispatcher.Post(() => target.KeyTextInput(value));
    }

    internal static AvaloniaRawInputModifiers ToModifiers(KeyModifiers modifiers)
    {
        AvaloniaRawInputModifiers result = AvaloniaRawInputModifiers.None;
        if (modifiers.HasFlag(KeyModifiers.Shift))
            result |= AvaloniaRawInputModifiers.Shift;
        if (modifiers.HasFlag(KeyModifiers.Control))
            result |= AvaloniaRawInputModifiers.Control;
        if (modifiers.HasFlag(KeyModifiers.Alt))
            result |= AvaloniaRawInputModifiers.Alt;
        if (modifiers.HasFlag(KeyModifiers.Super))
            result |= AvaloniaRawInputModifiers.Meta;
        return result;
    }

    internal static AvaloniaMouseButton ToMouseButton(MouseButton button) => button switch
    {
        MouseButton.Left => AvaloniaMouseButton.Left,
        MouseButton.Right => AvaloniaMouseButton.Right,
        MouseButton.Middle => AvaloniaMouseButton.Middle,
        MouseButton.X1 => Avalonia.Input.MouseButton.XButton1,
        MouseButton.X2 => Avalonia.Input.MouseButton.XButton2,
        _ => AvaloniaMouseButton.None,
    };

    internal static AvaloniaKey? ToKey(KeyCode code) => code switch
    {
        KeyCode.Unknown => null,
        KeyCode.Enter => AvaloniaKey.Enter,
        KeyCode.KeyPadEnter => AvaloniaKey.Enter,
        KeyCode.Escape => AvaloniaKey.Escape,
        KeyCode.Tab => AvaloniaKey.Tab,
        KeyCode.Backspace => AvaloniaKey.Back,
        KeyCode.CapsLock => AvaloniaKey.CapsLock,
        KeyCode.ScrollLock => AvaloniaKey.Scroll,
        KeyCode.NumLock => AvaloniaKey.NumLock,
        KeyCode.PrintScreen => AvaloniaKey.PrintScreen,
        KeyCode.Pause => AvaloniaKey.Pause,
        KeyCode.Menu => AvaloniaKey.Apps,
        KeyCode.LeftControl => AvaloniaKey.LeftCtrl,
        KeyCode.RightControl => AvaloniaKey.RightCtrl,
        KeyCode.LeftSuper => AvaloniaKey.LWin,
        KeyCode.RightSuper => AvaloniaKey.RWin,
        KeyCode.Apostrophe => AvaloniaKey.OemQuotes,
        KeyCode.Comma => AvaloniaKey.OemComma,
        KeyCode.Minus => AvaloniaKey.OemMinus,
        KeyCode.Period => AvaloniaKey.OemPeriod,
        KeyCode.Slash => AvaloniaKey.OemQuestion,
        KeyCode.Semicolon => AvaloniaKey.OemSemicolon,
        KeyCode.Equal => AvaloniaKey.OemPlus,
        KeyCode.LeftBracket => AvaloniaKey.OemOpenBrackets,
        KeyCode.RightBracket => AvaloniaKey.OemCloseBrackets,
        KeyCode.Backslash => AvaloniaKey.OemPipe,
        KeyCode.GraveAccent => AvaloniaKey.OemTilde,
        KeyCode.KeyPad0 => AvaloniaKey.NumPad0,
        KeyCode.KeyPad1 => AvaloniaKey.NumPad1,
        KeyCode.KeyPad2 => AvaloniaKey.NumPad2,
        KeyCode.KeyPad3 => AvaloniaKey.NumPad3,
        KeyCode.KeyPad4 => AvaloniaKey.NumPad4,
        KeyCode.KeyPad5 => AvaloniaKey.NumPad5,
        KeyCode.KeyPad6 => AvaloniaKey.NumPad6,
        KeyCode.KeyPad7 => AvaloniaKey.NumPad7,
        KeyCode.KeyPad8 => AvaloniaKey.NumPad8,
        KeyCode.KeyPad9 => AvaloniaKey.NumPad9,
        KeyCode.KeyPadDecimal => AvaloniaKey.Decimal,
        KeyCode.KeyPadDivide => AvaloniaKey.Divide,
        KeyCode.KeyPadMultiply => AvaloniaKey.Multiply,
        KeyCode.KeyPadSubtract => AvaloniaKey.Subtract,
        KeyCode.KeyPadAdd => AvaloniaKey.Add,
        KeyCode.KeyPadEqual => AvaloniaKey.OemPlus,
        _ => Enum.TryParse(code.ToString(), out AvaloniaKey parsed) ? parsed : null,
    };

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _window.MouseMoved -= OnMouseMoved;
        _window.MouseButtonPressed -= OnMouseButtonPressed;
        _window.MouseButtonReleased -= OnMouseButtonReleased;
        _window.MouseScrolled -= OnMouseScrolled;
        _window.KeyPressed -= OnKeyPressed;
        _window.KeyReleased -= OnKeyReleased;
        _window.TextInput -= OnTextInput;
        Target = null;
    }
}