using System.Collections;
using System.Reflection;
using System.Runtime.InteropServices;
using NAudio.Wave;
using PadForge.Common.Input;

namespace PadForge.Tests;

/// <summary>
/// A sound macro is heard again after the PC's default output went away: a USB
/// headset pulled out, a display with sound turned off. NAudio's WasapiOut
/// ends with an error then and says so by PlaybackStopped alone, while its
/// state stays at Playing (WasapiOut.PlayThread, 2.2.1). The service took it
/// for a player that still plays, so every later sound of that controller went
/// into nothing.
/// </summary>
[Collection("AudioProfileLifecycle")]
public sealed class SoundAfterALostOutputTests : IDisposable
{
    private const int Slot = 15;
    private const string Tone = "a tone that is on no disk";
    private static readonly FieldInfo Cache = typeof(SoundMacroService).GetField("_cache", BindingFlags.Static | BindingFlags.NonPublic);

    private readonly List<Player> _players = [];
    private readonly object _macro = new();

    public SoundAfterALostOutputTests()
    {
        var sound = Activator.CreateInstance(typeof(SoundMacroService).GetNestedType("CachedSound", BindingFlags.NonPublic), true);
        sound.GetType().GetField("Samples").SetValue(sound, Enumerable.Repeat(0.25f, 96000).ToArray());
        ((IDictionary)Cache.GetValue(null))[Tone] = sound;
        SoundMacroService.StopAll();
        SoundMacroService.PlayerForTest = () => { var player = new Player(); _players.Add(player); return player; };
    }

    public void Dispose()
    {
        SoundMacroService.StopAll();
        SoundMacroService.PlayerForTest = null;
        ((IDictionary)Cache.GetValue(null)).Remove(Tone);
    }

    private void Play(bool loop = false) => SoundMacroService.Play(Slot, _macro, Tone, 100, loop);

    [Fact]
    public void TheNextSoundOpensTheOutputAgain()
    {
        Play();
        Play();
        // Control: one player for both sounds, which are heard together.
        Assert.Equal(0.5f, Assert.Single(_players).Loudest());

        _players[0].LoseItsOutput();
        Assert.Equal(PlaybackState.Playing, _players[0].PlaybackState);
        Play();
        Assert.Equal(2, _players.Count);
        Assert.Equal((1, 0), (_players[0].Disposals, _players[1].Disposals));
        Assert.Equal(0.25f, _players[1].Loudest());

        // What the old one says late takes nothing from the new one.
        _players[0].LoseItsOutput();
        Play();
        Assert.Equal(2, _players.Count);
        Assert.Equal(0.5f, _players[1].Loudest());
    }

    /// <summary>A macro that repeats while its trigger is held starts its loop
    /// again and again, and a loop that runs already is left alone. One that
    /// ended with its output does not count as running.</summary>
    [Fact]
    public void ALoopThatIsHeldGoesOnThroughTheNewOutput()
    {
        Play(loop: true);
        Play(loop: true);
        Assert.Equal(0.25f, Assert.Single(_players).Loudest());

        _players[0].LoseItsOutput();
        Play(loop: true);
        Play(loop: true);
        Assert.Equal(2, _players.Count);
        Assert.Equal(0.25f, _players[1].Loudest());

        SoundMacroService.StopLoopsForMacro(Slot, _macro);
        Assert.Equal(0f, _players[1].Loudest());
    }

    /// <summary>The same when a controller's own speaker had the slot for a
    /// while, which closes the output on the PC.</summary>
    [Fact]
    public void ALoopThatIsHeldGoesOnAfterAControllersSpeakerHadTheSlot()
    {
        try
        {
            Play(loop: true);
            SoundMacroService.SetSlotControllerRouted(Slot, true);
            Assert.Equal(1, Assert.Single(_players).Disposals);
            Play(loop: true);
            Assert.Single(_players);
            SoundMacroService.SetSlotControllerRouted(Slot, false);
            Play(loop: true);
            Assert.Equal(2, _players.Count);
            Assert.Equal(0.25f, _players[1].Loudest());
        }
        finally { SoundMacroService.SetSlotControllerRouted(Slot, false); }
    }

    /// <summary>What the rumble that plays on an output asks as well.</summary>
    [Fact]
    public void APlayerThatLostItsOutputDoesNotPlay()
    {
        var player = new Player();
        var output = new OutputPlayer(player);
        Assert.False(output.IsPlaying);
        output.Play(new SilenceProvider(WaveFormat.CreateIeeeFloatWaveFormat(48000, 2)));
        Assert.True(output.IsPlaying);
        player.LoseItsOutput();
        Assert.False(output.IsPlaying);

        // It is let go also when it can no longer be stopped.
        player.ThrowsOnStop = true;
        output.Dispose();
        Assert.Equal(1, player.Disposals);
    }

    /// <summary>Stands for WasapiOut, down to the state that does not
    /// change.</summary>
    internal sealed class Player : IWavePlayer
    {
        private IWaveProvider _sound;
        public int Disposals;
        public bool ThrowsOnStop;

        public PlaybackState PlaybackState { get; private set; }
        public float Volume { get; set; } = 1;
        public WaveFormat OutputWaveFormat => _sound?.WaveFormat;
        public event EventHandler<StoppedEventArgs> PlaybackStopped;

        public void Init(IWaveProvider sound) => _sound = sound;
        public void Play() => PlaybackState = PlaybackState.Playing;
        public void Pause() => PlaybackState = PlaybackState.Paused;
        public void Stop() { if (ThrowsOnStop) throw new COMException(); PlaybackState = PlaybackState.Stopped; }
        public void Dispose() => Disposals++;

        public void LoseItsOutput() =>
            PlaybackStopped?.Invoke(this, new StoppedEventArgs(new COMException("AUDCLNT_E_DEVICE_INVALIDATED", unchecked((int)0x88890004))));

        /// <summary>The loudest of the next 10 ms.</summary>
        public float Loudest()
        {
            var bytes = new byte[480 * 2 * sizeof(float)];
            int read = _sound.Read(bytes, 0, bytes.Length);
            return MemoryMarshal.Cast<byte, float>(bytes.AsSpan(0, read)).ToArray().Max();
        }
    }
}
