using System.Diagnostics;
using System.Runtime.InteropServices;
using DTranslate.Native;
using DTranslate.Util;

namespace DTranslate.Input;

/// <summary>
/// Reads the selection of another program through a synthesized Ctrl+C, and pastes text into it
/// through Ctrl+V, leaving the user's clipboard as it was in both cases.
/// </summary>
internal sealed class ClipboardService
{
    private readonly HostWindow _host;
    private readonly uint _excludeFromMonitoring;
    private readonly uint _canIncludeInHistory;
    private readonly uint _canUploadToCloud;

    // Text waiting for the target program to ask for it (delayed rendering, see PasteAsync).
    private string? _pendingText;
    private TaskCompletionSource? _rendered;
    private bool _busy;

    public ClipboardService(HostWindow host)
    {
        _host = host;
        _host.AddHandler(OnMessage);
        _excludeFromMonitoring = Win32.RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
        _canIncludeInHistory = Win32.RegisterClipboardFormat("CanIncludeInClipboardHistory");
        _canUploadToCloud = Win32.RegisterClipboardFormat("CanUploadToCloudClipboard");
    }

    /// <summary>
    /// Copies the selection of the foreground program. Returns null when nothing was copied
    /// (no selection, or the program ignores Ctrl+C).
    /// </summary>
    public async Task<string?> CaptureSelectionAsync(HotkeyGesture trigger)
    {
        if (_busy)
        {
            Log.Info("Capture skipped: the clipboard is busy with the previous shortcut");
            return null;
        }
        _busy = true;
        try
        {
            var stage = Stopwatch.StartNew();
            if (!await KeyboardInjector.WaitForReleaseAsync(trigger))
            {
                Log.Info("Capture skipped: shortcut keys were never released");
                return null;
            }
            Log.Info($"Capture: shortcut keys released after {stage.ElapsedMilliseconds} ms");

            stage.Restart();
            await WaitUntilFreeAsync();
            var snapshot = Snapshot.Take(_host.Handle);
            if (snapshot is null)
            {
                Log.Info("Capture skipped: clipboard is locked by another program");
                return null;
            }
            Log.Info($"Capture: clipboard saved ({snapshot.Items.Count} formats, {snapshot.Items.Sum(i => (long)i.Data.Length)} bytes) in {stage.ElapsedMilliseconds} ms");

            var watch = Stopwatch.StartNew();
            var before = Win32.GetClipboardSequenceNumber();
            string? text = null;
            // A fullscreen game (or the Steam overlay in it) may miss the keys now and then.
            var game = Win32.IsFullScreen(Win32.GetForegroundWindow());
            var retried = false;
            var sentCopy = await KeyboardInjector.SendCopyAsync(slow: game);
            Log.Info($"Capture: Ctrl+C {(sentCopy ? "sent" : "NOT sent (SendInput failed)")} in {watch.ElapsedMilliseconds} ms{(game ? ", fullscreen window" : "")}");
            if (sentCopy)
            {
                // Games and overlays react on their next frame, so allow them a while.
                while (watch.ElapsedMilliseconds < 1200)
                {
                    await Task.Delay(10);
                    var changed = Win32.GetClipboardSequenceNumber();
                    if (changed == before)
                    {
                        if (game && !retried && watch.ElapsedMilliseconds > 600)
                        {
                            retried = true;
                            Log.Info("Capture: nothing copied yet, pressing Ctrl+C again");
                            await KeyboardInjector.SendCopyAsync(slow: true);
                        }
                        continue;
                    }
                    Log.Info($"Capture: clipboard changed after {watch.ElapsedMilliseconds} ms");
                    await WaitUntilSettledAsync(changed);
                    text = ReadText();
                    if (text is not null) break;
                    before = Win32.GetClipboardSequenceNumber();
                }
            }
            Log.Info($"Capture: {(text is null ? "no text" : $"{text.Length} chars")} in {watch.ElapsedMilliseconds} ms");

            stage.Restart();
            await WaitUntilFreeAsync();
            Restore(snapshot);
            Log.Info($"Capture: clipboard restored in {stage.ElapsedMilliseconds} ms");
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>
    /// Pastes <paramref name="text"/> into the foreground program, then restores the clipboard.
    /// </summary>
    /// <remarks>
    /// The text is offered with delayed rendering: Windows asks us for it (WM_RENDERFORMAT) at the
    /// moment the target reads it. That tells us exactly when the paste has happened, so the old
    /// clipboard can be put back without guessing a delay — and without the target ever pasting the
    /// old content because we restored too early.
    /// </remarks>
    public async Task<PasteResult> PasteAsync(string text, HotkeyGesture trigger)
    {
        if (_busy) return PasteResult.Failed;
        _busy = true;
        try
        {
            if (!await KeyboardInjector.WaitForReleaseAsync(trigger)) return PasteResult.Failed;

            await WaitUntilFreeAsync();
            var snapshot = Snapshot.Take(_host.Handle);
            if (snapshot is null) return PasteResult.Failed;

            _pendingText = text;
            _rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!OfferDelayed())
            {
                _pendingText = null;
                return PasteResult.Failed;
            }

            var watch = Stopwatch.StartNew();
            var sent = await KeyboardInjector.SendPasteAsync(slow: Win32.IsFullScreen(Win32.GetForegroundWindow()));
            if (sent)
            {
                await Task.WhenAny(_rendered.Task, Task.Delay(2000));
                // Give the target time to finish reading the data it was handed.
                await Task.Delay(_rendered.Task.IsCompleted ? 150 : 0);
                var minimum = 300 - (int)watch.ElapsedMilliseconds;
                if (minimum > 0) await Task.Delay(minimum);
            }
            Log.Info($"Paste: Ctrl+V {(sent ? "sent" : "NOT sent")}, rendered={_rendered.Task.IsCompleted} after {watch.ElapsedMilliseconds} ms");

            // The target may still hold the clipboard open while it reads.
            await WaitUntilFreeAsync();
            _pendingText = null;

            // Nobody asked for the text, so the paste did not happen (the program ignored Ctrl+V,
            // as games and overlays sometimes do). Leave the text on the clipboard for the user
            // to paste by hand instead of putting the old content back.
            if (!_rendered.Task.IsCompleted)
                return SetText(text) ? PasteResult.LeftOnClipboard : PasteResult.Failed;

            Restore(snapshot);
            return PasteResult.Pasted;
        }
        finally
        {
            _busy = false;
        }
    }

    public enum PasteResult
    {
        Pasted,
        /// <summary>The program did not take the text; it is on the clipboard for Ctrl+V by hand.</summary>
        LeftOnClipboard,
        Failed,
    }

    /// <summary>Waits (up to half a second) until no program has the clipboard open.</summary>
    private static async Task WaitUntilFreeAsync()
    {
        var waited = 0;
        for (; waited < 500 && Win32.GetOpenClipboardWindow() != 0; waited += 10)
            await Task.Delay(10);
        if (waited > 0) Log.Info($"Clipboard was held open by another program, waited {waited} ms");
    }

    /// <summary>
    /// Waits until the program that just copied has finished with the clipboard: nobody has it
    /// open and it has not changed for a short while.
    /// </summary>
    /// <remarks>
    /// Copying is often two steps. WPF programs (Fork, for one) first put promises on the clipboard
    /// and then open it again to fill them in. Opening it ourselves between the steps makes their
    /// second step fail: WPF retries for about a second on its UI thread — the program hangs — and
    /// then gives up, so nothing is copied. Reading also asks the copying program for the data,
    /// which it cannot answer while it is busy retrying.
    /// </remarks>
    private static async Task WaitUntilSettledAsync(uint sequence)
    {
        var total = Stopwatch.StartNew();
        var stable = Stopwatch.StartNew();
        while (total.ElapsedMilliseconds < 1000)
        {
            await Task.Delay(10);
            var current = Win32.GetClipboardSequenceNumber();
            if (current != sequence || Win32.GetOpenClipboardWindow() != 0)
            {
                sequence = current;
                stable.Restart();
            }
            else if (stable.ElapsedMilliseconds >= 50)
            {
                return;
            }
        }
    }

    /// <summary>Puts plain text on the clipboard as a normal copy (it shows in clipboard history).</summary>
    public bool SetText(string text)
    {
        if (!Open()) return false;
        try
        {
            Win32.EmptyClipboard();
            return SetUnicodeText(text);
        }
        finally
        {
            Win32.CloseClipboard();
        }
    }

    private bool OfferDelayed()
    {
        if (!Open()) return false;
        try
        {
            Win32.EmptyClipboard();
            Win32.SetClipboardData(Win32.CF_UNICODETEXT, 0);
            MarkPrivate();
            return true;
        }
        finally
        {
            Win32.CloseClipboard();
        }
    }

    private bool OnMessage(int msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case Win32.WM_RENDERFORMAT:
                // The clipboard is already open by whoever asked; just hand over the data.
                if ((uint)wParam == Win32.CF_UNICODETEXT && _pendingText is not null)
                {
                    SetUnicodeText(_pendingText);
                    _rendered?.TrySetResult();
                }
                return true;

            case Win32.WM_RENDERALLFORMATS:
                // We are exiting while still owning delayed data: render it so it is not lost.
                if (_pendingText is not null && Win32.OpenClipboard(_host.Handle))
                {
                    SetUnicodeText(_pendingText);
                    Win32.CloseClipboard();
                }
                return true;

            default:
                return false;
        }
    }

    private void Restore(Snapshot snapshot)
    {
        if (!Open()) return;
        try
        {
            Win32.EmptyClipboard();
            foreach (var (format, data) in snapshot.Items) SetBytes(format, data);
            MarkPrivate();
        }
        finally
        {
            Win32.CloseClipboard();
        }
    }

    /// <summary>
    /// Keeps our own clipboard traffic (restores, pasted text) out of Win+V history and clipboard
    /// managers that honour these documented formats.
    /// </summary>
    private void MarkPrivate()
    {
        Span<byte> zero = stackalloc byte[4];
        if (_excludeFromMonitoring != 0) SetBytes(_excludeFromMonitoring, zero);
        if (_canIncludeInHistory != 0) SetBytes(_canIncludeInHistory, zero);
        if (_canUploadToCloud != 0) SetBytes(_canUploadToCloud, zero);
    }

    private bool Open()
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            if (Win32.OpenClipboard(_host.Handle)) return true;
            Thread.Sleep(10);
        }
        Log.Info($"OpenClipboard failed, error {Marshal.GetLastPInvokeError()}");
        return false;
    }

    private string? ReadText()
    {
        if (!Win32.IsClipboardFormatAvailable(Win32.CF_UNICODETEXT)) return null;
        return Open() ? ReadOpenedText() : null;
    }

    /// <summary>Reads CF_UNICODETEXT from the already opened clipboard and closes it.</summary>
    private static unsafe string? ReadOpenedText()
    {
        try
        {
            var handle = Win32.GetClipboardData(Win32.CF_UNICODETEXT);
            if (handle == 0) return null;
            var pointer = Win32.GlobalLock(handle);
            if (pointer == 0) return null;
            try
            {
                var maxChars = (int)((long)Win32.GlobalSize(handle) / 2);
                var span = new ReadOnlySpan<char>((void*)pointer, maxChars);
                var end = span.IndexOf('\0');
                return new string(end >= 0 ? span[..end] : span);
            }
            finally
            {
                Win32.GlobalUnlock(handle);
            }
        }
        finally
        {
            Win32.CloseClipboard();
        }
    }

    private static bool SetUnicodeText(string text)
    {
        var bytes = new byte[(text.Length + 1) * 2];
        MemoryMarshal.AsBytes(text.AsSpan()).CopyTo(bytes);
        return SetBytes(Win32.CF_UNICODETEXT, bytes);
    }

    private static unsafe bool SetBytes(uint format, ReadOnlySpan<byte> data)
    {
        var handle = Win32.GlobalAlloc(Win32.GMEM_MOVEABLE, (nuint)Math.Max(data.Length, 1));
        if (handle == 0) return false;
        var pointer = Win32.GlobalLock(handle);
        if (pointer == 0)
        {
            Win32.GlobalFree(handle);
            return false;
        }
        data.CopyTo(new Span<byte>((void*)pointer, data.Length));
        Win32.GlobalUnlock(handle);

        if (Win32.SetClipboardData(format, handle) != 0) return true;
        Win32.GlobalFree(handle);
        return false;
    }

    /// <summary>A copy of every memory-backed clipboard format, taken before we touch the clipboard.</summary>
    private sealed unsafe class Snapshot
    {
        public List<(uint Format, byte[] Data)> Items { get; } = new();

        public static Snapshot? Take(nint owner)
        {
            var opened = false;
            for (var attempt = 0; attempt < 10 && !opened; attempt++)
            {
                opened = Win32.OpenClipboard(owner);
                if (!opened) Thread.Sleep(10);
            }
            if (!opened) return null;

            try
            {
                Log.Info($"Clipboard snapshot: owner {Log.Window(Win32.GetClipboardOwner())}");
                var snapshot = new Snapshot();
                var hasUnicode = Win32.IsClipboardFormatAvailable(Win32.CF_UNICODETEXT);
                uint format = 0;
                while ((format = Win32.EnumClipboardFormats(format)) != 0)
                {
                    if (!IsMemoryFormat(format)) continue;
                    // Windows synthesizes these from CF_UNICODETEXT again on its own.
                    if (hasUnicode && format is Win32.CF_TEXT or Win32.CF_OEMTEXT) continue;

                    var asked = Stopwatch.StartNew();
                    var handle = Win32.GetClipboardData(format);
                    // A program that offered data it renders on request answers here, or keeps us waiting.
                    if (asked.ElapsedMilliseconds > 50)
                        Log.Info($"Clipboard snapshot: format {format} took {asked.ElapsedMilliseconds} ms to get");
                    if (handle == 0) continue;
                    var size = (long)Win32.GlobalSize(handle);
                    if (size <= 0) continue;
                    var pointer = Win32.GlobalLock(handle);
                    if (pointer == 0) continue;
                    try
                    {
                        snapshot.Items.Add((format, new ReadOnlySpan<byte>((void*)pointer, (int)size).ToArray()));
                    }
                    finally
                    {
                        Win32.GlobalUnlock(handle);
                    }
                }
                return snapshot;
            }
            finally
            {
                Win32.CloseClipboard();
            }
        }

        /// <summary>Formats whose data is GDI or private handles rather than global memory are skipped.</summary>
        private static bool IsMemoryFormat(uint format) => format switch
        {
            Win32.CF_BITMAP or Win32.CF_METAFILEPICT or Win32.CF_PALETTE or Win32.CF_ENHMETAFILE => false,
            Win32.CF_OWNERDISPLAY or Win32.CF_DSPBITMAP or Win32.CF_DSPMETAFILEPICT or Win32.CF_DSPENHMETAFILE => false,
            >= Win32.CF_PRIVATEFIRST and <= Win32.CF_GDIOBJLAST => false,
            _ => true,
        };
    }
}
