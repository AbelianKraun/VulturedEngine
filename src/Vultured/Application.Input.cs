namespace Vultured;

public abstract partial class Application
{
    /// <summary>Something above the game, such as the debug panel, takes the keys away from the input actions.</summary>
    internal virtual bool InputKeyboardBlocked => DebugUiWantsKeyboard;
    /// <summary>As <see cref="InputKeyboardBlocked"/>, for the mouse.</summary>
    internal virtual bool InputPointerBlocked => GuiPointerBlocked;
}
