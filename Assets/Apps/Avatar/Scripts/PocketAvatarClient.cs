using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Companion.Avatar
{
    /// <summary>
    /// A local talking portrait. Nothing connects on startup. Put Portrait on a RawImage or
    /// material and call Connect with a user-configured loopback URL. Disconnect owns teardown.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class PocketAvatarClient : MonoBehaviour
    {
        [Serializable] public class Character { public string id, name, voice; }
        [Serializable] class Catalog { public Character[] characters; }
        [Serializable] class State { public string character, phase, text; public int audio; public long sequence; }
        [Serializable] class SelectBody { public string op = "select", id; }
        [Serializable] class SayBody { public string op = "speak", text; }
        [Serializable] class AskBody { public string op = "ask", text, jpeg; }

        public Texture2D Portrait { get; private set; }
        public long Sequence { get; private set; }
        public int FramesReceived { get; private set; }
        public Character[] Characters { get; private set; } = Array.Empty<Character>();
        public string CurrentId { get; private set; }
        public string Phase { get; private set; }
        public string Transcript { get; private set; }
        public string Notice { get; private set; }
        public bool Connected => _transport != null;
        public bool ReadOnly { get; private set; }
        public bool Ready => Connected && _lastAudio >= 0 && !_stopping;
        public bool CommandPending => _command != null;

        PocketProtocol _transport;
        CancellationTokenSource _session;
        AudioSource _voice;
        Task<PocketProtocol.Reply> _portrait, _state, _catalog, _command, _wav;
        int _lastAudio, _availableAudio;
        bool _stopping;
        double _nextFrame, _nextState, _nextCatalog;

        public bool Connect(string origin, bool readOnly = false)
        {
            if (!isActiveAndEnabled || !PocketProtocol.ValidOrigin(origin)) return false;
            Disconnect();
            _transport = new PocketProtocol(origin);
            _session = new CancellationTokenSource();
            Portrait = new Texture2D(2, 2, TextureFormat.RGB24, false) {
                name = "Local portrait", wrapMode = TextureWrapMode.Clamp
            };
            ReadOnly = readOnly;
            _lastAudio = -1;
            _availableAudio = 0;
            _nextFrame = _nextState = _nextCatalog = 0;
            if (!readOnly && !_voice)
            {
                _voice = gameObject.AddComponent<AudioSource>();
                _voice.playOnAwake = false;
                _voice.spatialBlend = 0;
            }
            return true;
        }

        void DropAudio()
        {
            _wav = null;
            _lastAudio = -1;
            if (!_voice) return;
            _voice.Stop();
            if (_voice.clip) Destroy(_voice.clip);
            _voice.clip = null;
        }

        public void Disconnect()
        {
            DropAudio();
            _session?.Cancel();
            _session?.Dispose();
            _session = null;
            _transport?.Dispose();
            _transport = null;
            _state = _portrait = _catalog = _command = null;
            _stopping = false;
            if (Portrait) Destroy(Portrait);
            Portrait = null;
            Characters = Array.Empty<Character>();
            FramesReceived = 0;
            Sequence = 0;
            CurrentId = Transcript = Phase = Notice = "";
        }

        void OnDisable() => Disconnect();
        void OnDestroy() { if (_voice) Destroy(_voice); }

        public bool Select(string id)
        {
            if (string.IsNullOrEmpty(id) || !Array.Exists(Characters, c => c.id == id)) return false;
            return Send(JsonUtility.ToJson(new SelectBody { id = id }));
        }

        public bool Speak(string text) => ValidText(text) && Send(JsonUtility.ToJson(new SayBody { text = text.Trim() }));

        // Only the panel's explicit send button should call this after a preview.
        internal bool Ask(string text, byte[] jpeg)
        {
            if (!ValidText(text) || jpeg == null || jpeg.Length == 0 || jpeg.Length > PocketProtocol.StillLimit) return false;
            return Send(JsonUtility.ToJson(new AskBody { text = text.Trim(), jpeg = Convert.ToBase64String(jpeg) }));
        }

        static bool ValidText(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 400;

        bool Send(string json)
        {
            if (ReadOnly || !Ready || CommandPending) return false;
            Notice = "";
            _command = _transport.Request("command", _session.Token, body: json);
            return true;
        }

        public void Stop()
        {
            if (!Connected || ReadOnly || _stopping) return;
            DropAudio();
            _stopping = true;
            _command = _transport.Request("command", _session.Token, body: "{\"op\":\"stop\"}");
        }

        void Update()
        {
            if (!Connected) return;
            double now = Time.realtimeSinceStartupAsDouble;
            if (Take(ref _portrait, out var frame) && frame.status == 200 && frame.sequence > Sequence &&
                PocketProtocol.Portrait(frame.bytes) && Portrait.LoadImage(frame.bytes, false))
            {
                Sequence = frame.sequence;
                FramesReceived++;
            }
            if (Take(ref _state, out var state))
            {
                if (state.status == 200) ApplyState(Parse<State>(state.Text));
                else Phase = "offline";
            }
            if (Take(ref _catalog, out var catalog) && catalog.status == 200)
            {
                var all = Parse<Catalog>(catalog.Text)?.characters;
                if (all != null && all.Length <= 512 && Array.TrueForAll(all, c =>
                        c != null && !string.IsNullOrEmpty(c.id) && !string.IsNullOrWhiteSpace(c.name)))
                    Characters = all;
            }
            if (Take(ref _command, out var command))
            {
                Notice = command.status == 202 ? "" : command.status == 409 ? "Busy. Try again." : "Command declined.";
                if (_stopping)
                {
                    // A pending pre-stop snapshot cannot safely establish a new audio baseline.
                    _state = null;
                    _stopping = false;
                    _lastAudio = -1;
                    _nextState = 0;
                }
            }
            if (_portrait == null && now >= _nextFrame)
            {
                _nextFrame = Math.Max(_nextFrame + .04, now + .005);
                _portrait = _transport.Request("frame.jpg?after=" + Sequence, _session.Token, 2 * 1024 * 1024);
            }
            if (_state == null && now >= _nextState)
            {
                _nextState = now + 1.0 / 6;
                _state = _transport.Request("state", _session.Token);
            }
            if (_catalog == null && Characters.Length == 0 && now >= _nextCatalog)
            {
                _nextCatalog = now + 2;
                _catalog = _transport.Request("characters", _session.Token);
            }
            if (!ReadOnly && Ready) PumpVoice();
        }

        void ApplyState(State state)
        {
            if (state == null) { Phase = "offline"; return; }
            if (state.sequence > 0 && state.sequence < Sequence)
            {
                // A state response can predate a newer JPEG. Reset only if the service has restarted.
                if (state.audio < _availableAudio) { Sequence = 0; DropAudio(); }
            }
            Phase = state.phase;
            CurrentId = state.character;
            Transcript = state.text;
            _availableAudio = Math.Max(0, state.audio);
            if (!_stopping && (_lastAudio < 0 || _availableAudio < _lastAudio)) _lastAudio = _availableAudio;
        }

        void PumpVoice()
        {
            if (Take(ref _wav, out var wave) && wave.status == 200)
            {
                float[] samples = PocketProtocol.DecodeWave(wave.bytes);
                if (samples == null) { Notice = "Unsupported voice format."; return; }
                if (_voice.clip) Destroy(_voice.clip);
                _voice.clip = AudioClip.Create("Local voice", samples.Length, 1, 24000, false);
                _voice.clip.SetData(samples, 0);
                _voice.Play();
            }
            if (!_voice.isPlaying && _wav == null && _lastAudio < _availableAudio)
                _wav = _transport.Request("audio/" + (++_lastAudio) + ".wav", _session.Token, PocketProtocol.WaveLimit);
        }

        static T Parse<T>(string json) where T : class
        {
            try { return JsonUtility.FromJson<T>(json); }
            catch (ArgumentException) { return null; }
        }

        static bool Take(ref Task<PocketProtocol.Reply> task, out PocketProtocol.Reply value)
        {
            value = default;
            if (task == null || !task.IsCompleted) return false;
            if (task.Status == TaskStatus.RanToCompletion) value = task.Result;
            else if (task.IsFaulted) _ = task.Exception;
            task = null;
            return true;
        }
    }
}
