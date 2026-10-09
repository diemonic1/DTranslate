using System.Windows.Input;
using DTranslate.Input;

namespace DTranslate.Tests;

public class HotkeyGestureTests
{
    [Theory]
    [InlineData("Ctrl+Space", ModifierKeys.Control, Key.Space)]
    [InlineData("Ctrl+Alt+Space", ModifierKeys.Control | ModifierKeys.Alt, Key.Space)]
    [InlineData("ctrl + q", ModifierKeys.Control, Key.Q)]
    [InlineData("Win+Shift+1", ModifierKeys.Windows | ModifierKeys.Shift, Key.D1)]
    [InlineData("Ctrl+/", ModifierKeys.Control, Key.OemQuestion)]
    [InlineData("F8", ModifierKeys.None, Key.F8)]
    public void Parses(string text, ModifierKeys modifiers, Key key) =>
        Assert.Equal(new HotkeyGesture(modifiers, key), HotkeyGesture.Parse(text));

    [Theory]
    [InlineData("Ctrl+Space")]
    [InlineData("Ctrl+Alt+Space")]
    [InlineData("Ctrl+Shift+Q")]
    [InlineData("Win+1")]
    [InlineData("Alt+/")]
    public void RoundTrips(string text) => Assert.Equal(text, HotkeyGesture.Parse(text).ToString());

    [Theory]
    [InlineData("", false)]
    [InlineData("Q", false)]          // plain letters would fire while typing
    [InlineData("F8", true)]
    [InlineData("Ctrl+Q", true)]
    [InlineData("Ctrl+Nonsense", false)]
    public void Validity(string text, bool valid) => Assert.Equal(valid, HotkeyGesture.Parse(text).IsValid);

    [Fact]
    public void NativeModifiersMatchRegisterHotKey()
    {
        var gesture = HotkeyGesture.Parse("Ctrl+Alt+Shift+Win+A");
        Assert.Equal(0x1u | 0x2u | 0x4u | 0x8u, gesture.NativeModifiers);
        Assert.Equal(0x41, gesture.VirtualKey);
    }
}
