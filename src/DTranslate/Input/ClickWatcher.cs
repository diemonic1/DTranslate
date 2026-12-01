using System.Runtime.InteropServices;

namespace DTranslate.Input;

/// <summary>
/// Notices a mouse click while a replacement waits for its translation. A click moves the caret
/// and drops the selection, so pasting afterwards would put the translation next to the text
/// instead of over it. Polls the buttons on a thread of its own, so it works even when the UI
/// thread is stuck.
/// </summary>
internal sealed partial class ClickWatcher : IDisposable
{
    private const int VK_LBUTTON = 0x01, VK_RBUTTON = 0x02, VK_MBUTTON = 0x04;

    private volatile bool _stop;
    private volatile bool _clicked;

    public ClickWatcher()
    {
        new Thread(Run) { IsBackground = true, Name = "click-watcher" }.Start();
    }

    public bool Clicked => _clicked;

    private void Run()
    {
        // A button already held when the wait starts is not a new click.
        var wasDown = AnyDown();
        while (!_stop && !_clicked)
        {
            Thread.Sleep(10);
            var down = AnyDown();
            if (down && !wasDown) _clicked = true;
            wasDown = down;
        }
    }

    private static bool AnyDown() =>
        GetAsyncKeyState(VK_LBUTTON) < 0 || GetAsyncKeyState(VK_RBUTTON) < 0 || GetAsyncKeyState(VK_MBUTTON) < 0;

    public void Dispose() => _stop = true;

    [LibraryImport("user32.dll")]
    private static partial short GetAsyncKeyState(int key);
}
