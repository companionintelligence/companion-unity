using System;
using System.Collections;
using System.IO;
using Companion.AI.Net;
using Companion.Core.Net;
using UnityEngine;
using UnityEngine.Networking;

namespace Companion.AI.Unity
{
    /// <summary>
    /// Says text aloud: the speech server's <c>/v1/audio/speech</c> (<see cref="SpeechClient"/>), played through this
    /// object's AudioSource, the source the avatar's lip sync reads. WAV (the default) is decoded in memory
    /// (<see cref="WavCodec"/>); MP3 goes through a temporary file and Unity's decoder. A <see cref="Stop"/> also drops
    /// audio still on its way, so a hidden reply is never heard. Ported from companion-agent-unity's <c>CloudTts</c>.
    /// </summary>
    [RequireComponent(typeof(AudioSource))]
    public sealed class SpeechPlayer : MonoBehaviour, ISpeaker
    {
        [SerializeField] private VoiceConfig config;

        private AudioSource _source;
        private SpeechClient _client;
        private IHttpTransport _transport;
        private System.Threading.CancellationTokenSource _pending;
        private int _generation; // every Speak and Stop moves it on; audio for an older one is dropped
        private AudioClip _clip;
        private bool _playing;

        public event Action Started;
        public event Action Finished;

        /// <summary>Why the last line could not be said.</summary>
        public event Action<string> Failed;

        public AudioSource Source => _source != null ? _source : (_source = GetComponent<AudioSource>());
        public TimedVisemes Timings { get; private set; }
        public bool IsSpeaking => _playing || _pending != null;

        public void Configure(VoiceConfig voiceConfig, IHttpTransport transport = null)
        {
            config = voiceConfig;
            _transport = transport;
            _client = null;
        }

        private SpeechClient Client =>
            _client ?? (config != null ? _client = new SpeechClient(config.settings, _transport ?? AiRuntime.Transport) : null);

        private void Awake()
        {
            Source.playOnAwake = false;
            Source.loop = false;
        }

        public void Speak(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var client = Client;
            if (client == null)
            {
                Fail("speech has no VoiceConfig.");
                return;
            }

            Stop(); // a newer line replaces the one playing or on its way
            int generation = ++_generation;
            var pending = new System.Threading.CancellationTokenSource();
            _pending = pending;
            client.Synthesize(text, result =>
            {
                if (generation != _generation) return; // stopped or replaced while the audio was on its way
                _pending = null;
                if (!result.IsSuccess)
                {
                    Fail(result.Error);
                    return;
                }
                if (result.Format == "wav") PlayWav(result.Audio, generation, result.Timings);
                else StartCoroutine(PlayCompressed(result.Audio, generation));
            }, pending.Token);
        }

        public void Stop()
        {
            _generation++;
            var pending = _pending;
            _pending = null;
            pending?.Cancel();
            StopPlayback();
        }

        private void PlayWav(byte[] bytes, int generation, TimedVisemes timings)
        {
            var audio = WavCodec.Decode(bytes, out string error);
            if (audio == null || audio.Frames == 0)
            {
                Fail("the speech server's audio could not be read (" + (error ?? "empty") + ").");
                return;
            }
            var clip = AudioClip.Create("Speech", audio.Frames, audio.Channels, audio.SampleRate, false);
            clip.SetData(audio.Samples, 0);
            if (timings != null && timings.EndSeconds <= clip.length + .1)
            {
                Timings = timings;
                Debug.Log("[SpeechPlayer] Timed speech: " + timings.Count + " visemes.");
            }
            Play(clip, generation);
        }

        private IEnumerator PlayCompressed(byte[] bytes, int generation)
        {
            string path = Path.Combine(Application.temporaryCachePath, "companion-speech-" + generation + ".mp3");
            File.WriteAllBytes(path, bytes);
            using (var request = UnityWebRequestMultimedia.GetAudioClip("file://" + path, AudioType.MPEG))
            {
                yield return request.SendWebRequest();
                TryDelete(path);
                if (generation != _generation) yield break;
                if (request.result != UnityWebRequest.Result.Success)
                {
                    Fail("the speech server's audio could not be played (" + request.error + ").");
                    yield break;
                }
                Play(DownloadHandlerAudioClip.GetContent(request), generation);
            }
        }

        private void Play(AudioClip clip, int generation)
        {
            if (generation != _generation || clip == null)
            {
                if (clip != null) Destroy(clip);
                return;
            }
            ReleaseClip();
            _clip = clip;
            Source.clip = clip;
            Source.Play();
            _playing = true;
            Debug.Log("[SpeechPlayer] Speaking " + clip.length.ToString("0.0") + " s of audio (" + clip.frequency + " Hz).");
            Started?.Invoke();
        }

        private void Update()
        {
            if (_playing && !Source.isPlaying)
            {
                Timings = null;
                _playing = false;
                Finished?.Invoke();
            }
        }

        private void StopPlayback()
        {
            Timings = null;
            if (_source != null && _source.isPlaying) _source.Stop();
            if (_playing)
            {
                _playing = false;
                Finished?.Invoke();
            }
        }

        private void ReleaseClip()
        {
            if (_clip == null) return;
            if (Source.clip == _clip) Source.clip = null;
            Destroy(_clip);
            _clip = null;
        }

        private void Fail(string reason)
        {
            Debug.LogWarning("[SpeechPlayer] " + reason);
            Failed?.Invoke(reason);
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private void OnDestroy()
        {
            Stop();
            ReleaseClip();
        }
    }
}
