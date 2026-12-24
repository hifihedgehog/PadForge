using PadForge.Engine;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Services.RemotePlay.Picture;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>
    /// Decodes the pictures of a watch. The graphics card does it. One that has
    /// no decoder for pictures of their size, and one whose decoder fails twice
    /// within a minute, is left for the processor. After each failure the stream
    /// goes on with the next key frame, and the last good picture stays until
    /// then. Used from the picture's thread.
    /// </summary>
    internal sealed class WatchDecoder : IDisposable
    {
        internal const int MostTroubles = 2;
        internal const long TroubleLife = 60 * MediaClock.Second;

        /// <summary>A decoder that gives nothing for more pictures in a row than
        /// this is broken. The other PC's stream says that none is held back.
        /// When a graphics card fails Windows' decoder, it gives nothing for
        /// eight and wrong ones after that.</summary>
        internal const int MostSilent = 5;

        private readonly Action _needKeyFrame;
        private readonly DecoderMaker _open;
        private StreamGpu _gpu;
        private IPictureDecoder _decoder;
        private long _card = -1, _troubleAt;
        private int _troubles, _silent;
        private bool _fresh;

        /// <param name="needKeyFrame">Asks the other PC for a key
        /// frame.</param>
        /// <param name="open">Test seam: what opens the decoders.</param>
        public WatchDecoder(Action needKeyFrame, DecoderMaker open = null)
            => (_needKeyFrame, _open) = (needKeyFrame, open ?? ((gpu, processor) => new WindowsDecoder(gpu, processor)));

        public bool OnProcessor { get; private set; }

        /// <summary>This PC cannot decode the stream in either way.</summary>
        public bool Failed { get; private set; }

        /// <summary>Goes on with a device. What a card has done wrong is
        /// remembered until another one comes.</summary>
        public void Use(StreamGpu gpu, long now)
        {
            if (gpu.Luid != _card) (_card, OnProcessor, _troubles) = (gpu.Luid, false, 0);
            _gpu = gpu;
            StartAnew();
            Open(now); // it takes up to a tenth of a second, which the first picture does not wait for
        }

        /// <summary>Decodes the stream's next picture into one that stays. True
        /// when it holds a new one now.</summary>
        public bool Decode(ReadOnlySpan<byte> bytes, bool isKeyFrame, WatchPicture into, long now)
        {
            if (Failed || _fresh && !isKeyFrame || !Open(now)) return false;
            _fresh = false;
            try
            {
                if (_decoder.Decode(bytes, into))
                {
                    _silent = 0;
                    if (OnProcessor) _troubles = 0;
                    return true;
                }
                if (++_silent > MostSilent) throw new InvalidOperationException("no picture comes out");
                return false;
            }
            catch (Exception) when (_gpu.Ended)
            {
                StartAnew(); // the player comes with another device, and no decoder was at fault
                return false;
            }
            catch (NotSupportedException e) when (!OnProcessor)
            {
                LeaveCard(e);
                return Decode(bytes, isKeyFrame, into, now); // it is a key frame, because no other brings another size
            }
            catch (Exception e)
            {
                Trouble(e, now);
                return false;
            }
        }

        private bool Open(long now)
        {
            if (_decoder != null) return true;
            if (_gpu.Ended) return false; // the player comes with another one, and no decoder was at fault
            try
            {
                if (!OnProcessor)
                    try { _decoder = _open(_gpu, false); }
                    catch (Exception e) when (!_gpu.Ended) { LeaveCard(e); } // a device that ended says nothing about the card
                _decoder ??= _open(_gpu, true);
                return true;
            }
            catch (Exception e)
            {
                Trouble(e, now);
                return false;
            }
        }

        private void LeaveCard(Exception why)
        {
            SdlDiagLog.WriteLine("REMOTE PLAY decoder: " + why.Message + ". The processor decodes.");
            Dispose();
            (OnProcessor, _troubles) = (true, 0);
        }

        private void Trouble(Exception what, long now)
        {
            SdlDiagLog.WriteLine("REMOTE PLAY decoder: " + what.Message);
            if (now - _troubleAt > TroubleLife) _troubles = 0;
            _troubleAt = now;
            if (++_troubles >= MostTroubles)
            {
                Failed = OnProcessor;
                (OnProcessor, _troubles) = (true, 0);
            }
            StartAnew();
        }

        private void StartAnew()
        {
            Dispose();
            (_fresh, _silent) = (true, 0);
            if (!Failed) _needKeyFrame();
        }

        /// <summary>Lets go of the decoder, and with it of the
        /// device.</summary>
        public void Dispose()
        {
            _decoder?.Dispose();
            _decoder = null;
        }
    }
}
