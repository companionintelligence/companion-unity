using System;
using Companion.AI.Net;
using Companion.Core.Net;
using Companion.AI.Permissions;
using UnityEngine;

namespace Companion.AI.Unity
{
    /// <summary>
    /// Push-to-talk speech-to-text: records the microphone while the user holds the talk control, encodes 16-bit PCM
    /// WAV and sends it to the speech server's <c>/v1/audio/transcriptions</c> (<see cref="SpeechClient"/>).
    /// <list type="bullet">
    /// <item>It asks for the microphone permission the first time the user talks, and on a denial never opens the
    /// microphone and says why.</item>
    /// <item>It records nothing while the speech endpoint is unusable (not set, blocked by the transport policy, or a
    /// cloud provider without the opt-in), so no audio is captured that could not be processed where the user chose.</item>
    /// </list>
    /// Ported from companion-agent-unity's <c>CloudWhisperStt</c> and <c>PermissionGatedSpeechToText</c> (f49ab18).
    /// </summary>
    public sealed class SpeechToText : MonoBehaviour
    {
        [SerializeField] private VoiceConfig config;

        [Tooltip("Shortest recording sent (seconds); a shorter tap is dropped.")]
        [SerializeField] private float minimumSeconds = 0.3f;

        private SpeechClient _client;
        private IHttpTransport _transport;
        private PlatformPermissions _platform;
        private PermissionTracker _permissions;
        private AudioClip _clip;
        private SpeechOnset _onset;
        private string _device;
        private double _startedAt;
        private bool _awaitingPermission;
        private bool _stopRequested;
        private System.Threading.CancellationTokenSource _pending;

        public enum Phase { Idle, AskingPermission, Listening, Transcribing }

        public Phase State { get; private set; }

        /// <summary>What the user said.</summary>
        public event Action<string> Transcribed;

        /// <summary>Why nothing was transcribed, as the user can read it.</summary>
        public event Action<string> Failed;

        /// <summary>Raised when <see cref="State"/> changes.</summary>
        public event Action<Phase> StateChanged;

        public VoiceConfig Config => config;

        public void Configure(VoiceConfig voiceConfig, IHttpTransport transport = null)
        {
            config = voiceConfig;
            _transport = transport;
            _client = null;
        }

        private SpeechClient Client =>
            _client ?? (config != null ? _client = new SpeechClient(config.settings, _transport ?? AiRuntime.Transport) : null);

        private PermissionTracker Permissions
        {
            get
            {
                if (_permissions == null)
                {
                    _platform = PlatformPermissions.Create();
                    _permissions = new PermissionTracker(_platform, () => Time.realtimeSinceStartupAsDouble);
                }
                return _permissions;
            }
        }

        /// <summary>The talk control went down: start recording (asking for the microphone first, once).</summary>
        public void StartListening()
        {
            if (State != Phase.Idle) return;
            var client = Client;
            if (client == null)
            {
                Fail("speech has no VoiceConfig.");
                return;
            }
            if (!client.CanTranscribe(out string problem))
            {
                Fail("speech-to-text is unavailable: " + problem);
                return;
            }

            _stopRequested = false;
            _awaitingPermission = true;
            SetState(Phase.AskingPermission);
            Permissions.Ensure(AppPermissions.Microphone, state =>
            {
                _awaitingPermission = false;
                if (state != PermissionState.Granted)
                {
                    SetState(Phase.Idle);
                    Fail(PermissionTracker.Describe(AppPermissions.Microphone, state));
                    return;
                }
                if (_stopRequested)
                {
                    SetState(Phase.Idle); // released before the prompt was answered: nothing to record
                    return;
                }
                BeginRecording();
            });
        }

        /// <summary>The talk control came up: stop recording and transcribe.</summary>
        public void StopListening()
        {
            if (_awaitingPermission)
            {
                _stopRequested = true;
                return;
            }
            if (State != Phase.Listening) return;

            int position = Microphone.GetPosition(_device);
            Microphone.End(_device);
            double seconds = Time.realtimeSinceStartupAsDouble - _startedAt;
            if (_clip == null || position <= 0 || seconds < minimumSeconds)
            {
                DropClip();
                SetState(Phase.Idle);
                return;
            }

            var samples = new float[position * _clip.channels];
            _clip.GetData(samples, 0);
            byte[] wav = WavCodec.Encode(samples, _clip.channels, _clip.frequency);
            DropClip();

            SetState(Phase.Transcribing);
            var pending = new System.Threading.CancellationTokenSource();
            _pending = pending;
            Client.Transcribe(wav, result =>
            {
                if (!ReferenceEquals(_pending, pending)) return; // cancelled when the component was disabled
                _pending = null;
                SetState(Phase.Idle);
                if (result.IsSuccess) Transcribed?.Invoke(result.Text);
                else Fail(result.Error);
            }, pending.Token);
        }

        public void Toggle()
        {
            if (State == Phase.Listening || State == Phase.AskingPermission) StopListening();
            else StartListening();
        }

        private void BeginRecording()
        {
            if (Microphone.devices.Length == 0)
            {
                SetState(Phase.Idle);
                Fail("no microphone was found.");
                return;
            }
            _device = Microphone.devices[0];
            var settings = config.settings;
            int length = Mathf.Clamp(settings.maxRecordingLength, 1, 60);
            int rate = SampleRate(_device, settings.sampleRate);
            _clip = Microphone.Start(_device, false, length, rate);
            if (_clip == null)
            {
                SetState(Phase.Idle);
                Fail("the microphone could not start.");
                return;
            }
            _startedAt = Time.realtimeSinceStartupAsDouble;
            SetState(Phase.Listening);
        }

        /// <summary>The wanted rate if the device supports it, else the nearest it does (0 and 0 mean any).</summary>
        private static int SampleRate(string device, int wanted)
        {
            Microphone.GetDeviceCaps(device, out int min, out int max);
            if (min == 0 && max == 0) return wanted;
            return Mathf.Clamp(wanted, min, max);
        }

        internal bool SpeechStarted()
        {
            if (State != Phase.Listening || _clip == null || _device == null) return false;
            _onset ??= new SpeechOnset(_clip.frequency, _clip.channels);
            int written = Microphone.GetPosition(_device);
            // Bound work after a long headset frame. A failed read leaves normal transcription alone.
            for (int i = 0; i < 4 && _onset.Available(written); i++)
            {
                if (!_clip.GetData(_onset.Window, _onset.Offset)) break;
                if (_onset.Advance()) return true;
            }
            return false;
        }

        private void Update()
        {
            _platform?.Pump();
            // A recording that reached its maximum length stops by itself; send what was said.
            if (State == Phase.Listening && _device != null && !Microphone.IsRecording(_device)) StopListening();
        }

        private void Fail(string reason)
        {
            Debug.LogWarning("[SpeechToText] " + reason);
            UserNotices.Post(reason);
            Failed?.Invoke(reason);
        }

        private void SetState(Phase phase)
        {
            if (State == phase) return;
            State = phase;
            StateChanged?.Invoke(phase);
        }

        private void DropClip()
        {
            _onset = null;
            if (_clip != null) Destroy(_clip);
            _clip = null;
        }

        private void OnDisable()
        {
            if (State == Phase.Listening && _device != null) Microphone.End(_device);
            var pending = _pending;
            _pending = null;
            pending?.Cancel();
            DropClip();
            State = Phase.Idle;
        }
    }
}
