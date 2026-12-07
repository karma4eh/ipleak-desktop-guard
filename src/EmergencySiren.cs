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
                if (_isPlaying) return;
                try
                {
                    EnsureInitialized();
                    _wavStream.Position = 0;
                    _player.PlayLooping();
                    _isPlaying = true;
                }
                catch
                {
                    try { SystemSounds.Hand.Play(); } catch { }
                }
            }
        }

        public static void StopSiren()
        {
            lock (SyncLock)
            {
                if (!_isPlaying && _player == null) return;
                try
                {
                    if (_player != null)
                        _player.Stop();
                }
                catch { }
                _isPlaying = false;
            }
        }

        private static void EnsureInitialized()
        {
            if (_player != null && _wavStream != null) return;

            // Synthesize a 1.1-second urgent emergency klaxon / red-alert wail (44.1 kHz, 16-bit Mono PCM)
            const int sampleRate = 44100;
            const double durationSec = 1.10;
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
                double phase3 = 0.0;

                for (int i = 0; i < totalSamples; i++)
                {
                    double t = (double)i / totalSamples; // 0.0 -> 1.0

                    // Emergency Red-Alert pattern:
                    // First 0.72s: intense rising urgent siren sweep (660 Hz -> 1480 Hz)
                    // Next 0.28s: sharp high- urgency double pulse (1250 Hz / 920 Hz)
                    // Final 0.10s: brief tactical gap before next wail cycle
                    double freq;
                    double env = 1.0;

                    if (t < 0.68)
                    {
                        double p = t / 0.68;
                        // Smooth exponential-like sweep up + rapid vibrato modulation for urgency
                        double vibrato = Math.Sin(2.0 * Math.PI * 18.0 * t) * 28.0;
                        freq = 640.0 + (860.0 * Math.Pow(p, 0.82)) + vibrato;
                        if (p < 0.04) env = p / 0.04;
                        else if (p > 0.95) env = (1.0 - p) / 0.05;
                    }
                    else if (t < 0.81)
                    {
                        freq = 1380.0;
                        double local = (t - 0.68) / 0.13;
                        if (local < 0.08) env = local / 0.08;
                        else if (local > 0.88) env = (1.0 - local) / 0.12;
                    }
                    else if (t < 0.94)
                    {
                        freq = 980.0;
                        double local = (t - 0.81) / 0.13;
                        if (local < 0.08) env = local / 0.08;
                        else if (local > 0.88) env = (1.0 - local) / 0.12;
                    }
                    else
                    {
                        freq = 640.0;
                        env = 0.0;
                    }

                    phase1 += (2.0 * Math.PI * freq) / sampleRate;
                    phase2 += (2.0 * Math.PI * freq * 2.0) / sampleRate;
                    phase3 += (2.0 * Math.PI * freq * 3.0) / sampleRate;

                    if (phase1 > 2.0 * Math.PI) phase1 -= 2.0 * Math.PI;
                    if (phase2 > 2.0 * Math.PI) phase2 -= 2.0 * Math.PI;
                    if (phase3 > 2.0 * Math.PI) phase3 -= 2.0 * Math.PI;

                    // Rich klaxon waveform (fundamental + odd/even harmonics) so it cuts through clearly
                    double raw = 0.62 * Math.Sin(phase1) +
                                 0.25 * Math.Sin(phase2) +
                                 0.13 * Math.Sin(phase3);

                    double sampleVal = raw * env * 0.85; // Strong loud amplitude without clipping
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
