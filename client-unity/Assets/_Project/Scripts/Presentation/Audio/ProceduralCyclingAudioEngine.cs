using System;
using UnityEngine;
using Velo.Core.Data;

namespace Velo.Presentation.Audio
{
    /// <summary>
    /// Zero-GC Procedural Cycling Sound Engine (Sprint D):
    /// Synthesizes authentic real-time cycling audio inside `OnAudioFilterRead` with 0 external audio files:
    /// - Surface-modulated tire rolling hum (Asphalt smooth / Cobblestone rumble / Gravel crunch)
    /// - Aerodynamic wind rush proportional to v^2 and attenuated dynamically by drafting!
    /// - Authentic freehub ratchet clicks when coasting (CadenceRpm == 0 &amp;&amp; SpeedMps &gt; 3)
    /// - Crisp interval countdown / segment arch chime beeps
    /// Strictly 0 B GC Alloc on both main thread and audio DSP thread!
    /// </summary>
    [RequireComponent(typeof(AudioSource))]
    public sealed class ProceduralCyclingAudioEngine : MonoBehaviour
    {
        private AudioSource _source;
        private volatile bool _isMuted;
        private volatile float _speedMps;
        private volatile float _cadenceRpm;
        private volatile float _draftFactor;
        private volatile int _surfaceType;
        private volatile float _beepFreqHz;
        private volatile float _beepRemainingSec;
        private volatile float _crowdIntensity;
        private volatile float _fanfareRemainingSec;

        // Audio DSP thread state (pure primitives, 0 B GC)
        private float _sampleRate = 48000.0f;
        private uint _rngState = 0x12345678u;
        private float _windLpState;
        private float _tireLpState;
        private float _crowdLpState;
        private float _crowdLpState2;
        private float _cowbellPhase;
        private float _cowbellTimer;
        private float _cobblePhase;
        private float _freehubPhase;
        private float _beepPhase;
        private float _fanfarePhase;

        public bool IsMuted => _isMuted;

        public void Initialize()
        {
            if (Application.isBatchMode)
            {
                enabled = false;
                return;
            }

            _sampleRate = Mathf.Max(22050.0f, AudioSettings.outputSampleRate);
            _source = GetComponent<AudioSource>();
            if (_source == null) _source = gameObject.AddComponent<AudioSource>();
            _source.playOnAwake = false;
            _source.loop = true;
            _source.spatialBlend = 0.0f;
            _source.volume = 0.42f;

            // Attach a tiny silent loop clip so Unity invokes OnAudioFilterRead reliably across platforms
            AudioClip silent = AudioClip.Create("VeloProceduralStream", 1024, 1, (int)_sampleRate, stream: false);
            _source.clip = silent;
            _source.Play();
        }

        public void SetMuted(bool muted)
        {
            _isMuted = muted;
        }

        public void ToggleMute()
        {
            _isMuted = !_isMuted;
        }

        /// <summary>
        /// Feeds latest ride telemetry from main thread (Zero-GC, lock-free).
        /// </summary>
        public void UpdateTelemetry(float speedMps, float cadenceRpm, float draftFactor, RoadSurfaceType surface)
        {
            _speedMps = speedMps > 0.0f ? speedMps : 0.0f;
            _cadenceRpm = cadenceRpm > 0.0f ? cadenceRpm : 0.0f;
            _draftFactor = draftFactor;
            _surfaceType = (int)surface;
        }

        public void TriggerChime(float frequencyHz = 880.0f, float durationSec = 0.14f)
        {
            _beepFreqHz = frequencyHz;
            _beepRemainingSec = durationSec;
        }

        /// <summary>
        /// Sets ambient roadside Tour-de-France crowd cheer &amp; cowbell intensity in [0..1] (0 B GC).
        /// </summary>
        public void SetCrowdIntensity(float intensity01)
        {
            _crowdIntensity = intensity01 < 0f ? 0f : (intensity01 > 1f ? 1f : intensity01);
        }

        /// <summary>
        /// Plays a crisp 3-note ascending synth fanfare for Power-Up activation or Level-Up (0 B GC).
        /// </summary>
        public void TriggerPowerUpFanfare()
        {
            _fanfareRemainingSec = 0.36f;
        }

        private void OnAudioFilterRead(float[] data, int channels)
        {
            if (_isMuted || data == null || channels <= 0)
            {
                if (data != null)
                {
                    Array.Clear(data, 0, data.Length);
                }
                return;
            }

            float v = _speedMps;
            float rpm = _cadenceRpm;
            float draft = _draftFactor;
            int surface = _surfaceType;
            float invSr = 1.0f / _sampleRate;

            // Wind scales with v^2 and drops noticeably when tucked inside the draft!
            float windNorm = Math.Clamp((v * v) / 260.0f, 0.0f, 1.0f) * Math.Clamp(1.0f - draft * 1.15f, 0.28f, 1.0f);
            float windGain = windNorm * 0.22f;
            float windCutoff = 0.025f + windNorm * 0.09f;

            // Tire rolling hum modulated by speed and surface
            float speedNorm = Math.Clamp(v / 14.0f, 0.0f, 1.0f);
            float tireGain = speedNorm * (surface == (int)RoadSurfaceType.Asphalt ? 0.08f : 0.16f);
            float tireCutoff = surface == (int)RoadSurfaceType.Gravel ? 0.24f : (surface == (int)RoadSurfaceType.Cobblestone ? 0.07f : 0.05f);

            // Freehub coasting clicks when not pedaling above 3 m/s
            bool isCoasting = v > 3.0f && rpm < 5.0f;
            float freehubClicksPerSec = Math.Clamp(v * 6.5f, 14.0f, 72.0f);

            float beepFreq = _beepFreqHz;
            float beepRem = _beepRemainingSec;
            float crowd = _crowdIntensity;
            float fanfareRem = _fanfareRemainingSec;

            int frameCount = data.Length / channels;
            for (int f = 0; f < frameCount; f++)
            {
                float white = NextWhiteNoise();

                // 1. Wind rush (low-pass filtered white noise)
                _windLpState += (white - _windLpState) * windCutoff;
                float sample = _windLpState * windGain;

                // 2. Surface rolling sound
                _tireLpState += (white - _tireLpState) * tireCutoff;
                float tireSig = _tireLpState * tireGain;
                if (surface == (int)RoadSurfaceType.Cobblestone && v > 1.0f)
                {
                    _cobblePhase += (v * 3.8f) * invSr;
                    if (_cobblePhase >= 1.0f) _cobblePhase -= 1.0f;
                    float thump = (float)Math.Sin(_cobblePhase * Math.PI * 2.0) * 0.55f + 0.45f;
                    tireSig *= (0.5f + thump * 1.4f);
                }
                sample += tireSig;

                // 3. Freehub coasting ratchet clicks
                if (isCoasting)
                {
                    _freehubPhase += freehubClicksPerSec * invSr;
                    if (_freehubPhase >= 1.0f)
                    {
                        _freehubPhase -= 1.0f;
                    }
                    if (_freehubPhase < 0.08f)
                    {
                        float clickEnv = 1.0f - (_freehubPhase / 0.08f);
                        float clickTone = (float)Math.Sin(_freehubPhase * 85.0) * clickEnv;
                        sample += clickTone * 0.10f;
                    }
                }

                // 4. Workout / Segment arch chime
                if (beepRem > 0.0f)
                {
                    _beepPhase += beepFreq * invSr;
                    if (_beepPhase >= 1.0f) _beepPhase -= 1.0f;
                    float env = Math.Min(1.0f, beepRem * 25.0f);
                    sample += (float)Math.Sin(_beepPhase * Math.PI * 2.0) * 0.16f * env;
                    beepRem -= invSr;
                }

                // 5. Power-up / Level-up 3-note ascending synth fanfare (C5 -> E5 -> G5)
                if (fanfareRem > 0.0f)
                {
                    float freq = fanfareRem > 0.24f ? 523.25f : (fanfareRem > 0.12f ? 659.25f : 783.99f);
                    _fanfarePhase += freq * invSr;
                    if (_fanfarePhase >= 1.0f) _fanfarePhase -= 1.0f;
                    float env = Math.Min(1.0f, fanfareRem * 16.0f);
                    sample += (float)Math.Sin(_fanfarePhase * Math.PI * 2.0) * 0.14f * env;
                    fanfareRem -= invSr;
                }

                // 6. Tour-de-France roadside cheering crowd & metallic cowbell near arches / finish chute
                if (crowd > 0.02f)
                {
                    // Bandpass-shaped warm cheering roar
                    _crowdLpState += (white - _crowdLpState) * 0.14f;
                    _crowdLpState2 += (_crowdLpState - _crowdLpState2) * 0.028f;
                    float crowdBand = (_crowdLpState - _crowdLpState2);
                    sample += crowdBand * crowd * 0.18f;

                    // Periodic Alpine cowbell clang (~2.6 clangs/sec)
                    _cowbellTimer += invSr;
                    if (_cowbellTimer >= 0.38f) _cowbellTimer -= 0.38f;
                    if (_cowbellTimer < 0.11f)
                    {
                        float bellEnv = (1.0f - (_cowbellTimer / 0.11f));
                        bellEnv *= bellEnv;
                        _cowbellPhase += 587.0f * invSr;
                        if (_cowbellPhase >= 1.0f) _cowbellPhase -= 1.0f;
                        float bellSig = (float)Math.Sin(_cowbellPhase * Math.PI * 2.0)
                                      + 0.45f * (float)Math.Sin(_cowbellPhase * Math.PI * 3.16);
                        sample += bellSig * bellEnv * crowd * 0.065f;
                    }
                }

                sample = Math.Clamp(sample, -0.85f, 0.85f);
                int baseIdx = f * channels;
                for (int c = 0; c < channels; c++)
                {
                    data[baseIdx + c] = sample;
                }
            }

            _beepRemainingSec = beepRem > 0.0f ? beepRem : 0.0f;
            _fanfareRemainingSec = fanfareRem > 0.0f ? fanfareRem : 0.0f;
        }

        private float NextWhiteNoise()
        {
            // Fast xorshift32 PRNG (Zero-GC, audio-thread safe)
            uint x = _rngState;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            _rngState = x;
            return ((x & 0xFFFFu) / 32767.5f) - 1.0f;
        }
    }
}
