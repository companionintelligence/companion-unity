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
        [Serializable] internal class Catalog { public Character[] characters; }
        [Serializable] class State
        {
            public string character, phase, text;
            public int audio;
            public long sequence;
            public bool localChat;
        }
        [Serializable] class SelectBody { public string op = "select", id; }
        [Serializable] class TextBody { public string op, text; }
        [Serializable] class AskBody { public string op = "ask", text, jpeg; }

        public const int TextLimit = 320;
        public Texture2D Portrait { get; private set; }
        public long Sequence { get; private set; }
        public int FramesReceived { get; private set; }
        public Character[] Characters { get; private set; } = Array.Empty<Character>();
        public string CurrentId { get; private set; }
        public string Phase { get; private set; }
        public string Transcript { get; private set; }
        public string Notice { get; private set; }
        public bool Connected => _transport != null || OnDevice;
        public bool OnDevice => _device != null;
        PocketDevice _device;
        bool _generating;
        public bool BundledVoice => _device?.Speech != null;
        public int VoiceIndex { get; private set; }
        public bool SetVoice(int voice)
        {
            if (!BundledVoice || voice < 0 || voice > 1 || !CanAskLocal) return false;
            VoiceIndex = voice;
            return true;
        }
        public bool ReadOnly { get; private set; }
        public bool Ready => Connected && _lastAudio >= 0 && !_stopping && Phase != "offline";
        public bool CommandPending => _command != null;
        public bool LocalChat { get; private set; }
        public bool CanResetChat => Ready && !ReadOnly && !CommandPending && LocalChat &&
            (Phase == "idle" || Phase == "error" || Phase == "thinking" || Phase == "speaking");
        public bool CanAskLocal => CanResetChat && (Phase == "idle" || Phase == "error");

        PocketProtocol _transport;
        CancellationTokenSource _session;
        AudioSource _voice;
        Task<PocketProtocol.Reply> _portrait, _state, _catalog, _command, _wav;
        int _lastAudio, _availableAudio;
        bool _stopping, _resetting;
        double _nextFrame, _nextState, _nextCatalog;

        // Explicit opt-in. No HTTP requests or bridge failover in this session.
        // The host may start the local model before creating a camera or canvas.
        // Dispose the preparation if the user leaves during scene loading.
        public sealed class DevicePreparation : IDisposable
        {
            internal readonly Character[] characters;
            internal readonly int selected;
            internal PocketDevice device;

            internal DevicePreparation(Character[] characters, int selected)
            {
                this.characters = characters;
                this.selected = selected;
                device = new PocketDevice();
                device.Open(characters[selected].name);
            }

            // Advance the asset lookup on the Unity thread while the world loads.
            public void Poll() => device?.Poll();
            public bool PromptReady => device?.Brain?.PromptReady == true;
            public void Dispose()
            {
                device?.Dispose();
                device = null;
            }
        }

        internal static int GuideIndex(Character[] characters, string id) =>
            string.IsNullOrEmpty(id) || characters == null ? 0 :
                Math.Max(0, Array.FindIndex(characters, person => person?.id == id));

        public static DevicePreparation PrepareDevice(string guideId = null)
        {
            if (!PocketDevice.Available) return null;
            var catalog = Parse<Catalog>(Resources.Load<TextAsset>(PocketDevice.Data + "catalog").text);
            if (catalog?.characters == null || catalog.characters.Length == 0) return null;
            return new DevicePreparation(catalog.characters, GuideIndex(catalog.characters, guideId));
        }

        public bool PromptReady => _device?.Brain?.PromptReady == true;

        public bool ConnectDevice() => ConnectDevice(null);

        public bool ConnectDevice(DevicePreparation prepared)
        {
            if (!isActiveAndEnabled || Connected) return false;
            prepared ??= PrepareDevice();
            if (prepared?.device == null) return false;
            Characters = prepared.characters;
            ReadOnly = false;
            _lastAudio = -1;
            _device = prepared.device;
            prepared.device = null;
            Phase = "Preparing on this device…";
            Portrait = new Texture2D(2, 2, TextureFormat.RGB24, false);
            if (BundledVoice) EnsureAudio();
            if (!ShowDevicePortrait(Characters[prepared.selected].id)) { Disconnect(); return false; }
            return true;
        }

        bool ShowDevicePortrait(string id)
        {
            var asset = Resources.Load<TextAsset>(PocketDevice.Data + id);
            if (!asset || !Portrait.LoadImage(asset.bytes, false)) return false;
            CurrentId = id;
            VoiceIndex = Array.FindIndex(Characters, item => item.id == id) % 2;
            FramesReceived++;
            Sequence++;
            return true;
        }

        bool SpeakDevice(string text)
        {
            int index = Array.FindIndex(Characters, item => item.id == CurrentId);
            if (index >= 0 && _device.Speak(text, BundledVoice ? VoiceIndex : index))
            {
                if (BundledVoice) Phase = "speaking";
                return true;
            }
            Notice = "No installed offline voice. Captions only.";
            return false;
        }

        void DeviceError()
        {
            Phase = "offline";
            Notice = "Device model unavailable. Disconnect and retry.";
            LocalChat = false;
        }

        void PollDevice()
        {
            if (Phase == "offline") return;
            _device.Poll();
            if (_device.Failure != null) { DeviceError(); return; }
            var brain = _device.Brain;
            if (brain == null) return;
            while (brain.Read(out var update))
            {
                switch (update.kind)
                {
                    case PocketDeviceBrain.Kind.Ready:
                        _lastAudio = 0;
                        LocalChat = true;
                        Phase = "idle";
                        break;
                    case PocketDeviceBrain.Kind.Exhibit:
                        Transcript = "Museum label · " + update.text;
                        SpeakDevice(update.text);
                        break;
                    case PocketDeviceBrain.Kind.Sentence:
                        Transcript = string.IsNullOrEmpty(Transcript) ? update.text : Transcript + " " + update.text;
                        Phase = "speaking";
                        SpeakDevice(update.text);
                        break;
                    case PocketDeviceBrain.Kind.Complete:
                        _generating = false;
                        if (!BundledVoice || Phase != "speaking") Phase = "idle";
                        break;
                    case PocketDeviceBrain.Kind.Failed:
                        _generating = false;
                        Phase = "error";
                        Notice = "Could not answer locally. Please try again.";
                        break;
                    case PocketDeviceBrain.Kind.Unavailable:
                        DeviceError();
                        return;
                }
            }
            if (BundledVoice) PumpDeviceVoice();
        }

        void EnsureAudio()
        {
            if (_voice) return;
            _voice = gameObject.AddComponent<AudioSource>();
            _voice.playOnAwake = false;
            _voice.spatialBlend = 0;
        }

        void PumpDeviceVoice()
        {
            if (_voice.isPlaying) return;
            if (_voice.clip)
            {
                Destroy(_voice.clip);
                _voice.clip = null;
            }
            if (_device.Speech.Read(out var chunk))
            {
                if (chunk.samples == null)
                {
                    Notice = "Local voice unavailable. Captions only.";
                    return;
                }
                _voice.clip = AudioClip.Create("Pocket speech", chunk.samples.Length, 1, chunk.rate, false);
                _voice.clip.SetData(chunk.samples, 0);
                _voice.Play();
                return;
            }
            if (!_device.Speech.Pending && !_generating && Phase == "speaking") Phase = "idle";
        }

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
            if (!readOnly) EnsureAudio();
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
            _device?.Dispose();
            _device = null;
            _generating = false;
            _session?.Cancel();
            _session?.Dispose();
            _session = null;
            _transport?.Dispose();
            _transport = null;
            _state = _portrait = _catalog = _command = null;
            _stopping = _resetting = LocalChat = false;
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
            if (OnDevice)
            {
                if (!CanAskLocal || !ShowDevicePortrait(id)) return false;
                Interrupt(true);
                return true;
            }
            return Send(JsonUtility.ToJson(new SelectBody { id = id }));
        }

        public bool Speak(string text)
        {
            if (!ValidText(text)) return false;
            if (!OnDevice) return Send(JsonUtility.ToJson(new TextBody { op = "speak", text = text.Trim() }));
            if (!CanAskLocal) return false;
            _device.Stop();
            Transcript = text.Trim();
            return SpeakDevice(Transcript);
        }

        public bool AskLocal(string text)
        {
            if (!CanAskLocal || !ValidText(text)) return false;
            if (!OnDevice) return Send(ChatCommand(text));
            var person = Array.Find(Characters, item => item.id == CurrentId);
            if (person == null) return false;
            _device.Stop();
            Notice = Transcript = "";
            Phase = "thinking";
            _generating = true;
            _device.Brain.Ask(person.name, text.Trim());
            return true;
        }

        internal static string ChatCommand(string text) =>
            ValidText(text)
                ? JsonUtility.ToJson(new TextBody { op = "chat", text = text.Trim() })
                : null;

        public bool ResetChat()
        {
            if (!CanResetChat) return false;
            Interrupt(true);
            return true;
        }

        // Only the panel's explicit send button should call this after a preview.
        internal bool Ask(string text, byte[] jpeg)
        {
            if (!ValidText(text) || jpeg == null || jpeg.Length == 0 || jpeg.Length > PocketProtocol.StillLimit) return false;
            return Send(JsonUtility.ToJson(new AskBody { text = text.Trim(), jpeg = Convert.ToBase64String(jpeg) }));
        }

        internal static bool ValidText(string value) =>
            !string.IsNullOrWhiteSpace(value) && value.Length <= TextLimit && value.IndexOf('\0') < 0;

        bool Send(string json)
        {
            if (OnDevice || json == null || ReadOnly || !Ready || CommandPending) return false;
            Notice = "";
            _command = _transport.Request("command", _session.Token, body: json);
            return true;
        }

        public void Stop()
        {
            if (!Connected || ReadOnly || _stopping) return;
            Interrupt(false);
        }

        void Interrupt(bool reset)
        {
            if (OnDevice)
            {
                _device.Stop();
                if (_voice)
                {
                    _voice.Stop();
                    if (_voice.clip) Destroy(_voice.clip);
                    _voice.clip = null;
                }
                if (!Ready) return;
                if (reset || _generating)
                    _device.Brain.Clear(Array.Find(Characters, person => person.id == CurrentId)?.name);
                _generating = false;
                if (reset) Transcript = "";
                Phase = "idle";
                Notice = "";
                return;
            }
            DropAudio();
            _stopping = true;
            _resetting = reset;
            _command = _transport.Request("command", _session.Token,
                body: reset ? "{\"op\":\"reset\"}" : "{\"op\":\"stop\"}");
        }

        void Update()
        {
            if (!Connected) return;
            if (OnDevice) { PollDevice(); return; }
            double now = Time.realtimeSinceStartupAsDouble;
            if (Take(ref _portrait, out var frame) && frame.status == 200 && frame.sequence > Sequence &&
                PocketProtocol.Portrait(frame.bytes) && Portrait.LoadImage(frame.bytes, false))
            {
                Sequence = frame.sequence;
                FramesReceived++;
            }
            if (Take(ref _state, out var state) && !_stopping)
                ApplyState(state.status == 200 ? state.Text : null);
            if (Take(ref _catalog, out var catalog) && catalog.status == 200)
            {
                var all = Parse<Catalog>(catalog.Text)?.characters;
                if (all != null && all.Length <= 512 && Array.TrueForAll(all, c =>
                        c != null && !string.IsNullOrEmpty(c.id) && !string.IsNullOrWhiteSpace(c.name)))
                    Characters = all;
            }
            if (Take(ref _command, out var command))
            {
                Notice = command.status == 202 ? "" : command.status == 409 ? "Busy. Try again." :
                    command.status == 0 ? "Bridge did not respond. Check the connection." : "Command declined.";
                // A pre-command idle snapshot could enable a duplicate turn, or replay
                // old audio after an interrupt. Wait for a fresh bridge state.
                if (_stopping || command.status == 202)
                {
                    Phase = "updating";
                    _state = null;
                    _nextState = 0;
                }
                if (_stopping)
                {
                    if (_resetting && command.status == 202) Transcript = "";
                    _stopping = _resetting = false;
                    _lastAudio = -1;
                }
            }
            if (_portrait == null && now >= _nextFrame)
            {
                _nextFrame = Math.Max(_nextFrame + .04, now + .005);
                _portrait = _transport.Request("frame.jpg?after=" + Sequence, _session.Token, 2 * 1024 * 1024);
            }
            if (!_stopping && _state == null && now >= _nextState)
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

        internal void ApplyState(string json)
        {
            var state = string.IsNullOrEmpty(json) ? null : Parse<State>(json);
            LocalChat = state?.localChat == true;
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
