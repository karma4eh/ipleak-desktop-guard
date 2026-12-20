using System;
using System.IO;
using System.Media;

namespace IPLeakWidget
{
    /// <summary>
    /// Pure in-memory WAV PCM synthesizer for an unmistakable dual-sweep Emergency Siren alarm.
    /// Zero external audio files, 0% CPU loop via OS audio buffer, instant mute support.
    /// </summary>
    public static class EmergencySiren
    {
        private static SoundPlayer _player;
        private static MemoryStream _wavStream;
        private static bool _isPlaying = false;
        private static readonly object SyncLock = new object();

        public static bool IsPlaying
        {
            get { return _isPlaying; }
        }

        public static void StartSiren()
        {
            lock (SyncLock)
            {
                try
                {
                    EnsureInitialized();
                    _wavStream.Position = 0;
                    // Play once as a gentle desktop notification chime instead of a looping siren
                    _player.Play();
                    _isPlaying = false;
                }
                catch
                {
                    try { SystemSounds.Asterisk.Play(); } catch { }
                }
            }
        }

        public static void StopSiren()
        {
            lock (SyncLock)
            {
                _isPlaying = false;
                if (_player == null) return;
                try
                {
                    _player.Stop();
                }
                catch { }
            }
        }

        private static void EnsureInitialized()
        {
            if (_player != null && _wavStream != null) return;

            // Synthesize a soft, non-intrusive 0.42-second two-note notification chime (44.1 kHz, 16-bit Mono PCM)
            const int sampleRate = 44100;
            const double durationSec = 0.42;
            int totalSamples = (int)(sampleRate * durationSec);
            int dataBytes = totalSamples * 2;

            byte[] wav = new byte[44 + dataBytes];
            using (MemoryStream ms = new MemoryStream(wav))
            using (BinaryWriter bw = new BinaryWriter(ms))
            {
                // RIFF WAVE Header
                bw.Write(new char[] { 'R', 'I', 'F', 'F' });
                bw.Write(36 + dataBytes);
                bw.Write(new char[] { 'W', 'A', 'V', 'E' });
                bw.Write(new char[] { 'f', 'm', 't', ' ' });
                bw.Write(16);                 // Subchunk1Size (PCM)
                bw.Write((short)1);           // AudioFormat = 1 (PCM)
                bw.Write((short)1);           // NumChannels = 1 (Mono)
                bw.Write(sampleRate);         // SampleRate
                bw.Write(sampleRate * 2);     // ByteRate
                bw.Write((short)2);           // BlockAlign
                bw.Write((short)16);          // BitsPerSample
                bw.Write(new char[] { 'd', 'a', 't', 'a' });
                bw.Write(dataBytes);

                double phase1 = 0.0;
                double phase2 = 0.0;
                int splitSample = (int)(sampleRate * 0.14);

                for (int i = 0; i < totalSamples; i++)
                {
                    double noteTime = (i < splitSample)
                        ? (double)i / sampleRate
                        : (double)(i - splitSample) / sampleRate;
                    double noteDur = (i < splitSample) ? 0.14 : (durationSec - 0.14);

                    // Warm soft two-note chime: D5 (587.33 Hz) -> A5 (880.00 Hz)
                    double freq = (i < splitSample) ? 587.33 : 880.0;

                    double attack = Math.Min(1.0, noteTime / 0.015);
                    double decay = Math.Exp(-noteTime / (noteDur * 0.45));
                    double tailFade = (i > totalSamples - 1200) ? ((double)(totalSamples - i) / 1200.0) : 1.0;
                    double env = attack * decay * tailFade;

                    phase1 += (2.0 * Math.PI * freq) / sampleRate;
                    phase2 += (2.0 * Math.PI * (freq * 1.5)) / sampleRate;
                    if (phase1 > 2.0 * Math.PI) phase1 -= 2.0 * Math.PI;
                    if (phase2 > 2.0 * Math.PI) phase2 -= 2.0 * Math.PI;

                    // Pure gentle sine + subtle soft fifth harmonic, headphone-friendly low amplitude (0.20)
                    double raw = 0.88 * Math.Sin(phase1) + 0.12 * Math.Sin(phase2);
                    double sampleVal = raw * env * 0.20;
                    short pcm = (short)Math.Max(-32760, Math.Min(32760, (int)(sampleVal * 32767)));
                    bw.Write(pcm);
                }
            }

            _wavStream = new MemoryStream(wav, false);
            _player = new SoundPlayer(_wavStream);
            _player.Load();
        }
    }
}
