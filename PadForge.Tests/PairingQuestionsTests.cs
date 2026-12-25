using System;
using System.Threading.Tasks;
using PadForge.Engine.RemoteLink;
using PadForge.Services;

namespace PadForge.Tests
{
    /// <summary>A PC that calls again and again, with a new key each time, does
    /// not keep PadForge's window under the pairing question. The numbers are
    /// those of Remote Play's cards, and the clock is the test's own.</summary>
    public class PairingQuestionsTests
    {
        private readonly TurnedClock _clock = new();
        private readonly PairingQuestions _questions;
        private int _asked;

        public PairingQuestionsTests() => _questions = new PairingQuestions(_clock);

        /// <summary>One call: whether the user was asked. While the question is
        /// up, <paramref name="meanwhile"/> runs.</summary>
        private bool Call(bool yes = false, Action meanwhile = null)
        {
            int before = _asked;
            var answer = _questions.Ask(() =>
            {
                _asked++;
                meanwhile?.Invoke();
                return yes;
            });
            Assert.Equal(yes && _asked > before, answer.Approved);
            return _asked > before;
        }

        [Fact]
        public void ThreeQuestionsAreUpAtOnceAndNoMore()
        {
            bool fourth = true;
            Assert.True(Call(meanwhile: () => Call(meanwhile: () => Call(meanwhile: () => fourth = Call()))));
            Assert.False(fourth);
            Assert.Equal(3, _asked);
        }

        [Fact]
        public void TheThirdNoBringsAWaitThatDoublesTo32Minutes()
        {
            Assert.True(Call());
            Assert.True(Call());
            Assert.True(Call());
            for (int i = 0; i < 9; i++)
            {
                var wait = TimeSpan.FromSeconds(30 * (1 << Math.Min(i, 6)));
                Assert.False(Call());
                _clock.Turn(wait - TimeSpan.FromSeconds(1));
                Assert.False(Call());
                _clock.Turn(TimeSpan.FromSeconds(1));
                Assert.True(Call());
            }
        }

        [Fact]
        public void AYesOrAnHourWithoutANoEndsTheCount()
        {
            Call();
            Call();
            Assert.True(Call(yes: true));
            Assert.True(Call());
            Assert.True(Call());
            Assert.True(Call());
            Assert.False(Call());
            _clock.Turn(TimeSpan.FromSeconds(30) + TimeSpan.FromHours(1));
            Assert.True(Call());
            Assert.True(Call());
            Assert.True(Call());
            Assert.False(Call());
        }

        /// <summary>A window that does not open leaves its place free, and it
        /// counts as a no.</summary>
        [Fact]
        public void AQuestionThatFailsGivesItsPlaceBack()
        {
            for (int i = 0; i < 3; i++)
                Assert.Throws<InvalidOperationException>(() => { _questions.Ask(() => throw new InvalidOperationException()); });
            Assert.False(Call());
            _clock.Turn(TimeSpan.FromSeconds(30));
            Assert.True(Call());
        }

        [Fact]
        public async Task ACallTheUserMakesHereIsAlwaysAsked()
        {
            Call();
            Call();
            Call();
            Assert.False(Call());
            Task<bool> own = null;
            PairingQuestions.FromHere(() => own = Task.Run(async () =>
            {
                // The handshake goes on on other threads before it asks.
                await Task.Yield();
                await Task.Delay(1).ConfigureAwait(false);
                return Call();
            }));
            Assert.True(await own);
            // It opened the way for nobody else.
            Assert.False(Call());
        }
    }
}
