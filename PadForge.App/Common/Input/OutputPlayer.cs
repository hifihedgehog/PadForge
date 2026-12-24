using System;
using NAudio.Wave;

namespace PadForge.Common.Input
{
    /// <summary>A player on one of the PC's sound outputs that knows when its
    /// stream has ended. NAudio's WasapiOut does not say so by its state: when
    /// the output is pulled out, turned off or given another format, its thread
    /// ends with an error, only <see cref="IWavePlayer.PlaybackStopped"/> is
    /// raised, and the state stays at Playing (WasapiOut.PlayThread,
    /// 2.2.1).</summary>
    internal sealed class OutputPlayer : IDisposable
    {
        private readonly IWavePlayer _player;
        private volatile bool _hasEnded;

        public OutputPlayer(IWavePlayer player)
        {
            _player = player;
            // On the player's thread, which Stop waits for, so nothing here may
            // take a lock.
            player.PlaybackStopped += (_, _) => _hasEnded = true;
        }

        public bool IsPlaying => !_hasEnded && _player.PlaybackState == PlaybackState.Playing;

        public void Play(IWaveProvider sound)
        {
            _player.Init(sound);
            _player.Play();
        }

        public void Dispose()
        {
            try { _player.Stop(); } catch { }
            try { _player.Dispose(); } catch { }
        }
    }
}
