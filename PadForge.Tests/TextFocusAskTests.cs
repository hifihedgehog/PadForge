using PadForge.Common.Input;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The On-Screen Keyboard's text focus ask signals each change,
    /// for the text focus watcher to wait on.</summary>
    public class TextFocusAskTests
    {
        [Fact]
        public void TheTextFocusAsk_SignalsEachChange()
        {
            var im = new InputManager();
            var changed = im.OnScreenKeyboardTextFocusWantChanged;
            Assert.False(changed.WaitOne(0));
            im.SetWantsTextFocus(true);
            Assert.True(changed.WaitOne(0));
            Assert.False(changed.WaitOne(0));
            im.SetWantsTextFocus(true);
            Assert.False(changed.WaitOne(0));
            im.SetWantsTextFocus(false);
            Assert.True(changed.WaitOne(0));
            Assert.False(im.OnScreenKeyboardWantsTextFocus);
        }
    }
}
