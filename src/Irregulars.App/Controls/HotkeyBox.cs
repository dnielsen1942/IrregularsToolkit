using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Irregulars.App.Controls;

/// <summary>
/// Click it, then press the key combination you want ("Ctrl+Alt+M"). Backspace or Delete clears it,
/// Escape leaves it unchanged. Bind <see cref="Gesture"/>.
/// </summary>
public sealed class HotkeyBox : TextBox
{
    public static readonly DependencyProperty GestureProperty = DependencyProperty.Register(
        nameof(Gesture), typeof(string), typeof(HotkeyBox),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, e) => ((HotkeyBox)d).Show()));

    private string _before = "";

    public HotkeyBox()
    {
        // A subclass doesn't pick up the theme's implicit TextBox style on its own.
        SetResourceReference(StyleProperty, typeof(TextBox));
        IsReadOnly = true;
        IsReadOnlyCaretVisible = false;
        Cursor = Cursors.Hand;
        ToolTip = "Click, then press the keys. Backspace clears. Ctrl+Alt+letter combinations rarely clash with the game.";
        Show();
    }

    public string Gesture
    {
        get => (string)GetValue(GestureProperty);
        set => SetValue(GestureProperty, value);
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        _before = Gesture ?? "";
        Text = "Press keys…";
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        Show();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        switch (key)
        {
            case Key.Escape:
                Gesture = _before;
                MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                return;
            case Key.Back or Key.Delete:
                Gesture = "";
                MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                return;
            case Key.Tab:
                e.Handled = false;
                return;
            case Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
                or Key.LWin or Key.RWin:
                Text = Mods(Keyboard.Modifiers) + "…";
                return;
        }

        var mods = Keyboard.Modifiers;
        // A bare letter or digit would fire constantly in game chat; require a modifier unless it's an F-key.
        var isFKey = key is >= Key.F1 and <= Key.F24;
        if (mods == ModifierKeys.None && !isFKey)
        {
            Text = "Add Ctrl, Alt or Shift";
            return;
        }
        Gesture = Mods(mods) + KeyName(key);
        MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
    }

    private static string Mods(ModifierKeys m) =>
        (m.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "") + (m.HasFlag(ModifierKeys.Alt) ? "Alt+" : "") +
        (m.HasFlag(ModifierKeys.Shift) ? "Shift+" : "") + (m.HasFlag(ModifierKeys.Windows) ? "Win+" : "");

    private static string KeyName(Key k) => k is >= Key.D0 and <= Key.D9 ? ((int)(k - Key.D0)).ToString() : k.ToString();

    private void Show()
    {
        if (!IsKeyboardFocused) Text = string.IsNullOrEmpty(Gesture) ? "Not set" : Gesture;
    }
}
