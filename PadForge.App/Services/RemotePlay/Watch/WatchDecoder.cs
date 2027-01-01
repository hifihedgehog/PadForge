using System.IO;
using PadForge.Engine;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Services.RemotePlay.Picture;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>
    /// Decodes the pictures of a watch. The graphics card does it. HEVC is left
    /// at each failure, because the other PC goes on in H.264 as soon as it hears
    /// that. The card may only have been busy, so HEVC is asked for again after a
    /// minute, and after two when it fails again. The third failure is the last on
    /// that card. In H.264 a card that has no decoder for pictures of their size,
    /// and one whose decoder fails twice within a minute, is left for the
    /// processor. After each failure the stream goes on with the next key frame,
    /// and the last good picture stays until then. Used from the picture's
    /// thread.
    ///
    /// <para>A decoder that hangs the card takes the whole device with it. In
    /// either codec it is left at the second time within a minute, and not tried
    /// again on that card.</para>
    ///
    /// <para>A picture in HEVC that is too large for the card is no failure. It
    /// was on its way when the window came to this card from another one, and the
    /// other PC hears what this one takes.</para>
    /// </summary>
    internal sealed class WatchDecoder : IDisposable
    {
        internal const int MostTroubles = 2;
        internal const long TroubleLife = 60 * MediaClock.Second;

        /// <summary>HEVC that has failed so often on a card is not asked for
        /// again.</summary>
        internal const int MostFailures = 3;

        /// <summary>A decoder that gives nothing for more pictures in a row than
        /// this is broken. The other PC's stream says that none is held back.
        /// When a graphics card fails Windows' decoder, it gives nothing for
        /// eight and wrong ones after that.</summary>
        internal const int MostSilent = 5;

        private readonly Action _needKeyFrame;
        private readonly DecoderMaker _open;
        private readonly Func<StreamGpu, LinkCodec> _most;
        private StreamGpu _gpu;
        private IPictureDecoder _decoder;
        /// <summary>H.264's decoder beside the one for HEVC, until a picture in
        /// HEVC is there. The other PC may have no encoder for that.</summary>
        private IPictureDecoder _spare;
        private PictureCodec _codec;
        /// <summary>The other PC's pictures come in HEVC, and one has been
        /// decoded.</summary>
        private bool _inHevc;
        private long _card = -1, _troubleAt;
        private int _troubles, _silent;
        /// <summary>HEVC's failures on this card, and when it is asked for again,
        /// or long.MaxValue.</summary>
        private int _failed;
        private long _retryAt = long.MaxValue;
        /// <summary>This card failed at a picture in 10 bits, and HEVC has 8 from
        /// then on.</summary>
        private bool _eightAlone;
        private bool _fresh, _new;
        /// <summary>When the card's decoder last had something to do on this
        /// device, or null when it had nothing.</summary>
        private long? _worked;

        /// <param name="needKeyFrame">Asks the other PC for a key
        /// frame.</param>
        /// <param name="open">Test seam: what opens the decoders.</param>
        /// <param name="most">Test seam: the largest picture in HEVC that a card
        /// decodes.</param>
        public WatchDecoder(Action needKeyFrame, DecoderMaker open = null, Func<StreamGpu, LinkCodec> most = null)
        {
            (_needKeyFrame, _open, _most) = (needKeyFrame, open ?? Make, most ?? HevcDecoder.Most);
        }

        /// <summary>The decoder of each codec.</summary>
        internal static IPictureDecoder Make(StreamGpu gpu, PictureCodec codec, bool processor)
            => codec == PictureCodec.Hevc ? new HevcDecoder(gpu) : new WindowsDecoder(gpu, processor);

        /// <summary>The largest picture in HEVC that this PC decodes now. Nothing
        /// when its graphics card does not, and while HEVC is left after a
        /// failure.</summary>
        public LinkCodec Hevc { get; private set; }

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
                (OnProcessor, _troubles, _failed, _retryAt, _eightAlone, Hevc) = (false, 0, 0, long.MaxValue, false, _most(gpu));
                _card = gpu.Ended ? -1 : gpu.Luid; // one that ended meanwhile says nothing about the card
                if (_card != -1) SdlDiagLog.WriteLine("REMOTE PLAY decoder: " + HevcDecoder.Takes(gpu.Card, Hevc));
            }
            (_gpu, _worked) = (gpu, null);
            _codec = Hevc.Width > 0 ? PictureCodec.Hevc : PictureCodec.H264;
            StartAnew();
            _new = true;
        }

        /// <summary>Opens the decoders of a new device before the first picture is
        /// there, so that it does not wait for that. Windows' own for H.264 takes up
        /// to a tenth of a second, the graphics card's for HEVC 10 to 20 ms. What a
        /// driver does only at the first picture still falls on that one: NVIDIA's
        /// takes 30 ms for the first DecoderBeginFrame of a device. This also asks
        /// for HEVC again when that is due. Called at each turn of the picture's
        /// thread.</summary>
        public void Prepare(long now)
        {
            if (now >= _retryAt && _gpu.Device != 0 && !_gpu.Ended) // else the next device is asked
            {
                Hevc = _most(_gpu);
                if (_eightAlone) Hevc = Hevc with { Hdr = false };
                if (!_gpu.Ended) _retryAt = long.MaxValue;
                if (Hevc.Width > 0) SdlDiagLog.WriteLine("REMOTE PLAY decoder: the other PC is asked for HEVC again");
            }
            if (_spare != null && _inHevc)
            {
                _spare.Dispose();
                _spare = null;
            }
            if (!_new) return;
            _new = false;
            // After a hang the one for HEVC goes on alone, because the other one may have been at fault.
            if (!Open(now) || _codec != PictureCodec.Hevc || _inHevc || _troubles > 0) return;
            try { _spare = OpenH264(); }
            catch (Exception) { } // the first picture in H.264 tries again and says why
        }

        /// <summary>Decodes the stream's next picture into one that stays. True
        /// when it holds a new one now.</summary>
        /// <param name="codec">It changes with a key frame.</param>
        public bool Decode(ReadOnlySpan<byte> bytes, PictureCodec codec, bool isKeyFrame, WatchPicture into, long now)
        {
            if (Failed || codec == PictureCodec.Hevc && Hevc.Width == 0) return false; // it was on its way when HEVC was left
            if (codec != _codec) GoOn(codec);
            if (_fresh && !isKeyFrame || !Open(now)) return false;
            _fresh = false;
            try
            {
                if (_decoder.Decode(bytes, into))
                {
                    (_silent, _inHevc) = (0, codec == PictureCodec.Hevc);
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
                LeaveHevc(e, now);
                return false;
            }
            catch (NotSupportedException e) when (!OnProcessor)
            {
                Dispose();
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
                catch (Exception e) { if (!_gpu.Ended) LeaveHevc(e, now); }
                return _decoder != null;
            }
            try
            {
                (_decoder, _spare) = (_spare ?? OpenH264(), null);
                return true;
            }
            catch (Exception e)
            {
                Trouble(e, now);
                return false;
            }
        }

        private IPictureDecoder OpenH264()
        {
            if (!OnProcessor)
                try { return _open(_gpu, PictureCodec.H264, false); }
                catch (Exception e) when (!_gpu.Ended) { LeaveCard(e); } // a device that ended says nothing about the card
            return _open(_gpu, PictureCodec.H264, true);
        }

        /// <summary>Another codec begins, with a key frame. A decoder for H.264 that
        /// is open already stays.</summary>
        private void GoOn(PictureCodec codec)
        {
            var spare = _spare;
            _spare = null;
            Dispose();
            (_codec, _spare, _inHevc, _fresh, _silent) = (codec, spare, false, true, 0);
        }

        /// <summary>The player tells the other PC, whose H.264 begins with a key
        /// frame. The decoder for that opens meanwhile. A card that does not decode
        /// such pictures at all has nothing to try again, unless they had 10 bits. The
        /// same goes for the second hang, for which Dispose has left HEVC by
        /// then.</summary>
        private void LeaveHevc(Exception why, long now)
        {
            bool ten = _decoder is { Ten: true } && why is not InvalidDataException; // a broken stream is no fault of the card
            _eightAlone |= ten;
            GoOn(PictureCodec.H264);
            bool forGood = why is NotSupportedException && !ten || ++_failed == MostFailures || Hevc.Width == 0;
            DropHevc(why, forGood ? long.MaxValue : now + _failed * StreamViewer.FirstAway);
            _new = true;
        }

        private void DropHevc(Exception why, long retryAt)
        {
            SdlDiagLog.WriteLine("REMOTE PLAY decoder: " + why.Message + ". The other PC is asked for H.264.");
            (Hevc, _retryAt) = (default, retryAt);
        }

        private void LeaveCard(Exception why)
        {
            SdlDiagLog.WriteLine("REMOTE PLAY decoder: " + why.Message + ". The processor decodes H.264.");
            (OnProcessor, _troubles) = (true, 0);
            if (_codec == PictureCodec.H264) _worked = null;
        }

        private void Trouble(Exception what, long now)
        {
            SdlDiagLog.WriteLine("REMOTE PLAY decoder: " + what.Message);
            if (Again(now)) (Failed, OnProcessor) = (OnProcessor, true);
            _worked = null; // Dispose counts a hang by itself, and this trouble has been counted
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

        /// <summary>Lets go of the decoders, and with them of the device, which the
        /// player still has. The driver ends it two seconds after a decoder hung
        /// the card, and the next device's decoder would hang the card again, with
        /// the picture still for seconds each time.</summary>
        public void Dispose()
        {
            long? worked = _worked;
            _decoder?.Dispose();
            _spare?.Dispose();
            (_decoder, _spare, _new, _worked) = (null, null, false, null);
            if (worked is not { } at || _gpu.EndedBy is not (StreamGpu.CardHung or StreamGpu.DriverFailed) || !Again(at)) return;
            var why = new InvalidOperationException($"the driver ended the device twice, 0x{_gpu.EndedBy:X8}");
            if (_codec == PictureCodec.Hevc) DropHevc(why, long.MaxValue);
            else LeaveCard(why);
        }
    }
}
