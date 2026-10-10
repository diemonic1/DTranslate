using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace DTranslate.Views;

/// <summary>
/// Plain read-only text that can be partly selected with the mouse. Not an input field: it never
/// takes the keyboard focus, has no border, caret or focus highlight.
/// </summary>
/// <remarks>
/// Built on <see cref="TextBox"/> only for its text layout and hit testing. The window it lives in
/// never becomes active (see <see cref="TranslationPopup"/>), and everything a TextBox does with
/// the mouse needs the keyboard focus: its selection worked once at best, and without the focus
/// it does not draw a selection at all. So selecting is done and drawn here, without the focus,
/// and Ctrl+C reaches the window through a keyboard hook.
/// </remarks>
internal sealed class SelectableText : TextBox
{
    private int _anchor;
    private bool _selecting;
    private int _start;
    private int _length;

    public SelectableText()
    {
        IsReadOnly = true;
        Focusable = false;
        IsUndoEnabled = false;
        IsTabStop = false;
        ClipToBounds = true;
        Cursor = Cursors.IBeam;
        ContextMenuOpening += (_, e) => e.Handled = true;
        AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => InvalidateVisual()));
    }

    public bool HasSelection => _length > 0;

    /// <summary>The selected part of the text, or "" when nothing is selected.</summary>
    public string SelectedPart => HasSelection ? Text.Substring(_start, _length) : "";

    public void ClearSelection()
    {
        _selecting = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
        SelectRange(0, 0);
    }

    protected override void OnTextChanged(TextChangedEventArgs e)
    {
        base.OnTextChanged(e);
        _selecting = false;
        SelectRange(0, 0);
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (IsOnScrollBar(e.OriginalSource)) return;
        e.Handled = true;
        var index = IndexAt(e.GetPosition(this));
        switch (e.ClickCount)
        {
            case 2:
                SelectWord(index);
                return;
            case >= 3:
                SelectRange(0, Text.Length);
                return;
        }
        _anchor = index;
        SelectRange(index, 0);
        _selecting = CaptureMouse();
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        if (!_selecting) return;
        e.Handled = true;
        var point = e.GetPosition(this);
        // Dragging past the edge scrolls a long translation.
        if (point.Y < 0) LineUp();
        else if (point.Y > ActualHeight) LineDown();
        var index = IndexAt(point);
        SelectRange(Math.Min(_anchor, index), Math.Abs(index - _anchor));
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!_selecting) return;
        e.Handled = true;
        _selecting = false;
        ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        _selecting = false;
        base.OnLostMouseCapture(e);
    }

    private void SelectRange(int start, int length)
    {
        if (start == _start && length == _length) return;
        _start = start;
        _length = length;
        InvalidateVisual();
    }

    /// <summary>
    /// The selection, one rectangle per line, drawn under the text (the template's content is on
    /// top of what the control itself renders) in the theme's selection colour.
    /// </summary>
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (!HasSelection) return;
        var text = Text;
        var end = Math.Min(_start + _length, text.Length);
        var brush = SelectionBrush.Clone();
        brush.Opacity = SelectionOpacity;
        brush.Freeze();

        Rect line = Rect.Empty;
        for (var i = _start; i < end; i++)
        {
            if (text[i] is '\r' or '\n') continue;
            var leading = GetRectFromCharacterIndex(i);
            var trailing = GetRectFromCharacterIndex(i, trailingEdge: true);
            var left = Math.Min(leading.Left, trailing.Left);
            var right = Math.Max(leading.Left, trailing.Left);
            if (!line.IsEmpty && Math.Abs(line.Top - leading.Top) < 0.5)
            {
                line.Union(new Rect(left, leading.Top, right - left, leading.Height));
                continue;
            }
            if (!line.IsEmpty) dc.DrawRectangle(brush, null, line);
            line = new Rect(left, leading.Top, right - left, leading.Height);
        }
        if (!line.IsEmpty) dc.DrawRectangle(brush, null, line);
    }

    /// <summary>The caret position (0..Text.Length) closest to <paramref name="point"/>.</summary>
    private int IndexAt(Point point)
    {
        var text = Text;
        if (text.Length == 0) return 0;

        var first = GetRectFromCharacterIndex(0);
        var last = GetRectFromCharacterIndex(text.Length);
        if (point.Y < first.Top) return 0;
        if (point.Y > last.Bottom) return text.Length;

        var index = GetCharacterIndexFromPoint(point, snapToText: true);
        if (index < 0) return 0;
        if (index >= text.Length) return text.Length;
        // A line break is never selected from its right half: that would jump to the next line.
        if (text[index] is '\r' or '\n') return index;

        var leading = GetRectFromCharacterIndex(index);
        var trailing = GetRectFromCharacterIndex(index, trailingEdge: true);
        return point.X > (leading.Left + trailing.Left) / 2 ? index + 1 : index;
    }

    private void SelectWord(int index)
    {
        var text = Text;
        if (text.Length == 0) return;
        index = Math.Min(index, text.Length - 1);
        if (!IsWordChar(text[index]) && index > 0 && IsWordChar(text[index - 1])) index--;
        if (!IsWordChar(text[index]))
        {
            SelectRange(index, 1);
            return;
        }
        var start = index;
        var end = index;
        while (start > 0 && IsWordChar(text[start - 1])) start--;
        while (end < text.Length && IsWordChar(text[end])) end++;
        SelectRange(start, end - start);
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '\'' or '’' or '-';

    private static bool IsOnScrollBar(object source)
    {
        for (var node = source as DependencyObject; node is not null; node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
        {
            if (node is ScrollBar) return true;
            if (node is SelectableText) return false;
        }
        return false;
    }
}
