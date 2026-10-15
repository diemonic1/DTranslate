using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using DTranslate.Util;

namespace DTranslate.Native;

/// <summary>
/// Where the text selected in the focused program is on screen, when that program will say.
/// Ported from the Kotlin <c>SelectionLocator</c>.
/// </summary>
/// <remarks>
/// <para>
/// Windows UI Automation: the focused element's TextPattern hands over the current selection, and
/// each selected range's GetBoundingRectangles gives one screen rectangle per visible line.
/// Chrome, Edge, Firefox, Word, the modern Notepad and WPF programs answer. Programs without
/// accessibility support (games, some older or custom-drawn programs) do not, and the popup then
/// falls back to the cursor.
/// </para>
/// <para>
/// The COM interfaces are called through their vtables; slot numbers are the declaration order in
/// UIAutomationClient.h, counting the three IUnknown methods first. Everything runs on one
/// dedicated MTA thread with a deadline, because UI Automation calls into the other process and a
/// busy program must not hold up the popup.
/// </para>
/// </remarks>
internal static partial class SelectionLocator
{
    private static readonly Guid ClsidCUIAutomation = new("FF48DBA4-60EF-4201-AA87-54103EEF594E");
    private static readonly Guid IidIUIAutomation = new("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE");
    private static readonly Guid IidIUIAutomationTextPattern = new("32EBA289-3583-42C9-9C59-3B6D9A1E9B6A");
    private const int UiaTextPatternId = 10014;

    // vtable slots (IUnknown: 0 QueryInterface, 1 AddRef, 2 Release)
    private const int Release = 2;
    private const int AutomationGetFocusedElement = 8;
    private const int ElementGetCurrentPatternAs = 14;
    private const int TextPatternGetSelection = 5;
    private const int RangeArrayGetLength = 3;
    private const int RangeArrayGetElement = 4;
    private const int RangeGetBoundingRectangles = 10;

    // A null request only creates the UI Automation object (see Warm).
    private static readonly BlockingCollection<TaskCompletionSource<Win32.RECT?>?> Requests = new();
    private static readonly Thread Worker = StartWorker();
    private static nint _automation;

    /// <summary>
    /// The bounds of the selection in physical screen pixels, or null when unknown.
    /// Never waits longer than <paramref name="timeoutMs"/>.
    /// </summary>
    public static async Task<Win32.RECT?> LocateAsync(int timeoutMs = 400)
    {
        var watch = Stopwatch.StartNew();
        var request = new TaskCompletionSource<Win32.RECT?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Requests.Add(request);
        var finished = await Task.WhenAny(request.Task, Task.Delay(timeoutMs));
        if (finished != request.Task)
        {
            Log.Info($"Selection bounds: no answer within {timeoutMs} ms");
            return null;
        }
        var result = await request.Task;
        Log.Info(result is { } r
            ? $"Selection bounds: {r.Left},{r.Top} {r.Right - r.Left}x{r.Bottom - r.Top} in {watch.ElapsedMilliseconds} ms"
            : $"Selection bounds: not reported ({watch.ElapsedMilliseconds} ms)");
        return result;
    }

    /// <summary>
    /// Starts the worker and creates the UI Automation object ahead of the first use; on a cold
    /// start loading UI Automation takes far longer than the deadline of <see cref="LocateAsync"/>.
    /// </summary>
    public static void Warm() => Requests.Add(null);

    private static Thread StartWorker()
    {
        var thread = new Thread(() =>
        {
            CoInitializeEx(0, 0 /* COINIT_MULTITHREADED */);
            foreach (var request in Requests.GetConsumingEnumerable())
            {
                try
                {
                    if (request is null)
                    {
                        var watch = Stopwatch.StartNew();
                        EnsureAutomation();
                        Log.Info($"UI Automation ready in {watch.ElapsedMilliseconds} ms");
                    }
                    else
                    {
                        request.TrySetResult(Locate());
                    }
                }
                catch (Exception e)
                {
                    Log.Error("Selection bounds failed", e);
                    request?.TrySetResult(null);
                }
            }
        })
        {
            IsBackground = true,
            Name = "selection-locator",
        };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        return thread;
    }

    private static unsafe bool EnsureAutomation()
    {
        if (_automation != 0) return true;
        var clsid = ClsidCUIAutomation;
        var iid = IidIUIAutomation;
        nint created;
        var hr = CoCreateInstance(&clsid, 0, 1 /* CLSCTX_INPROC_SERVER */, &iid, &created);
        if (hr != 0 || created == 0)
        {
            Log.Info($"UI Automation unavailable, HRESULT 0x{hr:X8}");
            return false;
        }
        _automation = created;
        return true;
    }

    private static unsafe Win32.RECT? Locate()
    {
        if (!EnsureAutomation()) return null;

        nint element = 0, pattern = 0, ranges = 0;
        try
        {
            if (Call(_automation, AutomationGetFocusedElement, &element) != 0 || element == 0) return null;

            var iid = IidIUIAutomationTextPattern;
            var getPattern = (delegate* unmanaged<nint, int, Guid*, nint*, int>)Slot(element, ElementGetCurrentPatternAs);
            if (getPattern(element, UiaTextPatternId, &iid, &pattern) != 0 || pattern == 0) return null; // not a text control

            if (Call(pattern, TextPatternGetSelection, &ranges) != 0 || ranges == 0) return null;

            int count;
            var getLength = (delegate* unmanaged<nint, int*, int>)Slot(ranges, RangeArrayGetLength);
            if (getLength(ranges, &count) != 0) return null;

            Win32.RECT? union = null;
            for (var i = 0; i < count; i++)
            {
                foreach (var line in RangeRects(ranges, i))
                {
                    union = union is { } u
                        ? new Win32.RECT
                        {
                            Left = Math.Min(u.Left, line.Left), Top = Math.Min(u.Top, line.Top),
                            Right = Math.Max(u.Right, line.Right), Bottom = Math.Max(u.Bottom, line.Bottom),
                        }
                        : line;
                }
            }
            return union;
        }
        finally
        {
            ReleaseObject(ranges);
            ReleaseObject(pattern);
            ReleaseObject(element);
        }
    }

    private static unsafe List<Win32.RECT> RangeRects(nint ranges, int index)
    {
        var lines = new List<Win32.RECT>();
        nint range = 0;
        var getElement = (delegate* unmanaged<nint, int, nint*, int>)Slot(ranges, RangeArrayGetElement);
        if (getElement(ranges, index, &range) != 0 || range == 0) return lines;
        try
        {
            nint array = 0;
            if (Call(range, RangeGetBoundingRectangles, &array) != 0 || array == 0) return lines;
            try
            {
                if (SafeArrayGetLBound(array, 1, out var lower) != 0 || SafeArrayGetUBound(array, 1, out var upper) != 0) return lines;
                var length = upper - lower + 1;
                if (length < 4) return lines; // an empty or collapsed range has no rectangle
                if (SafeArrayAccessData(array, out var data) != 0 || data == 0) return lines;
                try
                {
                    // left, top, width, height per line, in physical screen pixels
                    var values = new ReadOnlySpan<double>((void*)data, length);
                    for (var i = 0; i + 3 < values.Length; i += 4)
                    {
                        if (values[i + 2] <= 0 || values[i + 3] <= 0) continue;
                        lines.Add(new Win32.RECT
                        {
                            Left = (int)values[i], Top = (int)values[i + 1],
                            Right = (int)(values[i] + values[i + 2]), Bottom = (int)(values[i + 1] + values[i + 3]),
                        });
                    }
                }
                finally
                {
                    SafeArrayUnaccessData(array);
                }
            }
            finally
            {
                SafeArrayDestroy(array);
            }
        }
        finally
        {
            ReleaseObject(range);
        }
        return lines;
    }

    private static unsafe nint Slot(nint obj, int slot) => (*(nint**)obj)[slot];

    private static unsafe int Call(nint obj, int slot, nint* result) =>
        ((delegate* unmanaged<nint, nint*, int>)Slot(obj, slot))(obj, result);

    private static unsafe void ReleaseObject(nint obj)
    {
        if (obj != 0) ((delegate* unmanaged<nint, uint>)Slot(obj, Release))(obj);
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint reserved, uint coInit);

    [LibraryImport("ole32.dll")]
    private static unsafe partial int CoCreateInstance(Guid* clsid, nint outer, uint context, Guid* iid, nint* result);

    [LibraryImport("oleaut32.dll")]
    private static partial int SafeArrayGetLBound(nint psa, uint nDim, out int lower);

    [LibraryImport("oleaut32.dll")]
    private static partial int SafeArrayGetUBound(nint psa, uint nDim, out int upper);

    [LibraryImport("oleaut32.dll")]
    private static partial int SafeArrayAccessData(nint psa, out nint data);

    [LibraryImport("oleaut32.dll")]
    private static partial int SafeArrayUnaccessData(nint psa);

    [LibraryImport("oleaut32.dll")]
    private static partial int SafeArrayDestroy(nint psa);
}
