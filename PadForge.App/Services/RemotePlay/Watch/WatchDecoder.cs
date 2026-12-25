using PadForge.Engine;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Services.RemotePlay.Picture;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>
    /// Decodes the pictures of a watch. The graphics card does it. HEVC is over
    /// at the first failure, because the other PC goes on in H.264 as soon as it
    /// hears that. In H.264 a card that has no decoder for pictures of their
    /// size, and one whose decoder fails twice within a minute, is left for the
    /// processor. After each failure the stream goes on with the next key frame,
    /// and the last good picture stays until then. Used from the picture's
    /// thread.
    ///
    /// <para>A decoder that hangs the card takes the whole device with it. In
    /// either codec it is left at the second time within a minute.</para>
    ///
    /// <para>A picture in HEVC that is too large for the card is no failure. It
    /// was on its way when the window came to this card from another one, and the
    /// other PC hears what this one takes.</para>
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
        private readonly Func<StreamGpu, (int Width, int Height)> _most;
        private StreamGpu _gpu;
        private IPictureDecoder _decoder;
        private PictureCodec _codec;
        private long _card = -1, _troubleAt;
        private int _troubles, _silent;
        private bool _fresh, _new;
        /// <summary>When the card's decoder last had something to do on this
        /// device, or null when it had nothing.</summary>
        private long? _worked;

        /// <param name="needKeyFrame">Asks the other PC for a key
        /// frame.</param>
        /// <param name="open">Test seam: what opens the decoders.</param>
        /// <param name="most">Test seam: the largest picture in HEVC that a card
        /// decodes.</param>
        public WatchDecoder(Action needKeyFrame, DecoderMaker open = null, Func<StreamGpu, (int Width, int Height)> most = null)
        {
            (_needKeyFrame, _most) = (needKeyFrame, most ?? HevcDecoder.Most);
            _open = open ?? ((gpu, codec, processor) => codec == PictureCodec.Hevc ? new HevcDecoder(gpu) : new WindowsDecoder(gpu, processor));
        }

        /// <summary>The largest picture in HEVC that this PC decodes, or nothing
        /// when its graphics card does not or has failed.</summary>
        public (int Width, int Height) Hevc { get; private set; }

        /// <summary>H.264 is no longer the graphics card's.</summary>
        public bool OnProcessor { get; private set; }

        /// <summary>This PC cannot decode the stream in any way.</summary>
        public bool Failed { get; private set; }

        /// <summary>Goes on with a device. What a card has done wrong is
        /// remembered until another one comes.</summary>
        public void Use(StreamGpu gpu)
        {
            if (gpu.Luid != _card)
            {
                (OnProcessor, _troubles, Hevc) = (false, 0, _most(gpu));
                _card = gpu.Ended ? -1 : gpu.Luid; // one that ended meanwhile says nothing about the card
                SdlDiagLog.WriteLine("REMOTE PLAY decoder: the graphics card takes " + (Hevc.Width > 0 ? $"HEVC up to {Hevc.Width}x{Hevc.Height}" : "no HEVC"));
            }
            (_gpu, _worked) = (gpu, null);
            _codec = Hevc.Width > 0 ? PictureCodec.Hevc : PictureCodec.H264;
            StartAnew();
            _new = true;
        }

        /// <summary>Opens the first decoder of a new device before its first
        /// picture is there, which does not wait for it then. Windows' own takes
        /// up to a tenth of a second.</summary>
        public void Prepare(long now)
        {
            if (!_new) return;
            _new = false;
            Open(now);
        }

        /// <summary>Decodes the stream's next picture into one that stays. True
        /// when it holds a new one now.</summary>
        /// <param name="codec">It changes with a key frame.</param>
        public bool Decode(ReadOnlySpan<byte> bytes, PictureCodec codec, bool isKeyFrame, WatchPicture into, long now)
        {
            if (Failed || codec == PictureCodec.Hevc && Hevc.Width == 0) return false; // it was on its way when HEVC was left
            if (codec != _codec)
            {
                Dispose();
                (_codec, _fresh, _silent) = (codec, true, 0);
            }
            if (_fresh && !isKeyFrame || !Open(now)) return false;
            _fresh = false;
            try
            {
                if (_decoder.Decode(bytes, into))
                {
                    _silent = 0;
                    if (OnProcessor && codec == PictureCodec.H264) _troubles = 0;
                    return true;
                }
                if (++_silent > MostSilent) throw new InvalidOperationException("no picture comes out");
                return false;
            }
            catch (Exception) when (_gpu.Ended)
            {
                StartAnew(); // the player comes with another device
                return false;
            }
            catch (NotSupportedException e) when (codec == PictureCodec.Hevc && _silent < MostSilent)
            {
                SdlDiagLog.WriteLine("REMOTE PLAY decoder: " + e.Message + ". The other PC sends pictures that this card takes.");
                _silent++;
                _fresh = true;
                _needKeyFrame();
                return false;
            }
            catch (Exception e) when (codec == PictureCodec.Hevc)
            {
                LeaveHevc(e);
                return false;
            }
            catch (NotSupportedException e) when (!OnProcessor)
            {
                LeaveCard(e);
                return Decode(bytes, codec, isKeyFrame, into, now); // it is a key frame, because no other brings another size
            }
            catch (Exception e)
            {
                Trouble(e, now);
                return false;
            }
        }

        private bool Open(long now)
        {
            if (_decoder == null && _gpu.Ended) return false; // the player comes with another one, and no decoder was at fault
            if (_codec == PictureCodec.Hevc || !OnProcessor) _worked = now;
            if (_decoder != null) return true;
            if (_codec == PictureCodec.Hevc)
            {
                try { _decoder = _open(_gpu, _codec, false); }
                catch (Exception e) { if (!_gpu.Ended) LeaveHevc(e); }
                return _decoder != null;
            }
            try
            {
                if (!OnProcessor)
                    try { _decoder = _open(_gpu, _codec, false); }
                    catch (Exception e) when (!_gpu.Ended) { LeaveCard(e); } // a device that ended says nothing about the card
                _decoder ??= _open(_gpu, _codec, true);
                return true;
            }
            catch (Exception e)
            {
                Trouble(e, now);
                return false;
            }
        }

        /// <summary>The player tells the other PC, whose H.264 begins with a key
        /// frame.</summary>
        private void LeaveHevc(Exception why)
        {
            SdlDiagLog.WriteLine("REMOTE PLAY decoder: " + why.Message + ". The other PC is asked for H.264.");
            Dispose();
            Hevc = default;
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
            if (Again(now)) (Failed, OnProcessor) = (OnProcessor, true);
            StartAnew();
        }

        /// <summary>Counts a trouble. True at the second one within a
        /// minute.</summary>
        private bool Again(long at)
        {
            if (at - _troubleAt > TroubleLife) _troubles = 0;
            _troubleAt = at;
            if (++_troubles < MostTroubles) return false;
            _troubles = 0;
            return true;
        }

        private void StartAnew()
        {
            Dispose();
            (_fresh, _silent) = (true, 0);
            if (!Failed) _needKeyFrame();
        }

        /// <summary>Lets go of the decoder, and with it of the device, which the
        /// player still has. The driver ends it two seconds after a decoder hung
        /// the card, and the next device's decoder would hang the card again, with
        /// the picture still for seconds each time.</summary>
        public void Dispose()
        {
            long? worked = _worked;
            _decoder?.Dispose();
            (_decoder, _new, _worked) = (null, false, null);
            if (worked is not { } at || _gpu.EndedBy is not (StreamGpu.CardHung or StreamGpu.DriverFailed) || !Again(at)) return;
            var why = new InvalidOperationException($"the driver ended the device twice, 0x{_gpu.EndedBy:X8}");
            if (_codec == PictureCodec.Hevc) LeaveHevc(why);
            else LeaveCard(why);
        }
    }
}
