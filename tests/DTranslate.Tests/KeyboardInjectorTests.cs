using DTranslate.Input;
using DTranslate.Native;
using Xunit;

namespace DTranslate.Tests;

public class KeyboardInjectorTests
{
    /// <summary>Without a scan code, web pages get an empty KeyboardEvent.code and may not see a Ctrl+C.</summary>
    [Theory]
    [InlineData(Win32.VK_CONTROL)]
    [InlineData(Win32.VK_C)]
    [InlineData(Win32.VK_V)]
    public void Keys_carry_a_scan_code(int vk)
    {
        foreach (var up in new[] { false, true })
        {
            var key = KeyboardInjector.Key((ushort)vk, up).U.ki;
            Assert.Equal(vk, key.wVk);
            Assert.NotEqual(0, key.wScan);
        }
    }
}
