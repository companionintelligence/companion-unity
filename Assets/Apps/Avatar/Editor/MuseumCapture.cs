// Private editor-only walkthrough. No hardware, microphone, visitor files or release credentials.
using System;
using System.Collections;
using System.Globalization;
using System.IO;
using Companion.AI;
using Companion.AI.Avatar;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Avatar.EditorTools
{
    public static class MuseumCapture
    {
        static string Folder => Environment.GetEnvironmentVariable("COMPANION_MUSEUM_CAPTURE");
        static bool GuestTour => Environment.GetEnvironmentVariable("COMPANION_MUSEUM_GUESTS") == "1";
        static bool Live => Environment.GetEnvironmentVariable("COMPANION_MUSEUM_LIVE") == "1";
        static bool Stills => Environment.GetEnvironmentVariable("COMPANION_MUSEUM_STILLS") == "1";
        const int Rate = 20;
        static int frame;
        static RenderTexture target;
        static Texture2D image;
        static MuseumGuide app;
        static double deadline;

        public static void Run()
        {
            if (!Application.isBatchMode || string.IsNullOrEmpty(Folder))
                throw new InvalidOperationException("Choose a fresh capture directory in COMPANION_MUSEUM_CAPTURE and use batch mode.");
            Directory.CreateDirectory(Folder);
            if (Directory.GetFileSystemEntries(Folder).Length != 0)
                throw new IOException("Choose a new or empty capture directory.");
            MuseumSceneBuilder.Build();
            EditorApplication.EnterPlaymode();
        }

        [InitializeOnLoadMethod]
        static void Watch()
        {
            if (!Application.isBatchMode || string.IsNullOrEmpty(Folder)) return;
            EditorApplication.playModeStateChanged += OnTransition;
            deadline = EditorApplication.timeSinceStartup + 600;
            EditorApplication.update += Timeout;
        }

        static void Timeout()
        {
            if (EditorApplication.timeSinceStartup <= deadline) return;
            Debug.LogError("The Unity museum walkthrough timed out.");
            EditorApplication.Exit(4);
        }

        static void OnTransition(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.EnteredPlayMode) return;
            app = UnityEngine.Object.FindAnyObjectByType<MuseumGuide>();
            if (app) app.StartCoroutine(Capture());
            else EditorApplication.Exit(5);
        }

        static IEnumerator Capture()
        {
            yield return null;
            yield return null;
            if (GuestTour && Live)
                throw new InvalidOperationException("The guest check is offline. Run the live bridge separately.");
            if (Live && !app.CanAsk)
            {
                Debug.LogError("Qwen4 requested but no private bridge was configured.");
                EditorApplication.Exit(6);
                yield break;
            }
            target = new RenderTexture(1280,800,24);
            image = new Texture2D(1280,800,TextureFormat.RGB24,false);
            app.Viewer.targetTexture = target;
            Time.captureFramerate = Rate;
            frame=0;
            for (int n=0;n<4;n++)
            {
                if (Live || Stills) app.OpenRoom(n);
                else Click((1960+n*10)+"s");
                yield return null;
                if (app.Era != n) throw new InvalidOperationException("Room selection failed.");
                Debug.Log("Museum Play Mode " + app.Current.id + " / " + app.Current.parts.Length + " drives");
                if (GuestTour)
                {
                    yield return VisitGuest();
                    continue;
                }
                if (Stills)
                {
                    yield return Shoot(1.4f);
                    for (int i=0;i<4;i++)
                    {
                        app.View(i);
                        if (i==app.Current.Demo) app.Demonstrate();
                        yield return Shoot(.9f);
                    }
                    continue;
                }
                if (Live)
                {
                    app.Ask(Questions[n,0]);
                    yield return Talk();
                    app.Demonstrate();
                    app.Stop();
                    app.Ask(Questions[n,1]);
                    yield return Talk();
                }
                else
                {
                    yield return Voice();
                    Click(">");
                    if (app.Selected != 0) throw new InvalidOperationException("Next exhibit selection failed.");
                    yield return Voice();
                    Click("Demonstrate");
                    if (!app.Running || app.Selected != app.Current.Demo)
                        throw new InvalidOperationException("Exhibit did not start.");
                    yield return Voice();
                    Click("Demonstrate");
                    Click("Stop");
                    Click("Room");
                    if (app.Running || app.speech.clip || app.Selected != -1)
                        throw new InvalidOperationException("Exhibit did not reset.");
                }
                Debug.Log("Museum frame " + frame);
            }
            Time.captureFramerate=0;
            Debug.Log("Museum walkthrough complete. Frames " + frame + " at " + Rate + " fps.");
            EditorApplication.Exit(0);
        }

        static IEnumerator VisitGuest()
        {
            Click("Stop");
            if (app.Invited || app.Running || app.Walking) throw new InvalidOperationException("Stale visit.");
            Click("Invite guest");
            yield return Shoot(.8f);
            Click("Show guest");
            yield return Shoot(.55f);
            if (!app.Walking || app.Running) throw new InvalidOperationException("No cancellable approach.");
            Click("Stop");
            yield return null;
            Click("Ask guest");
            yield return Shoot(.8f);
            if (!app.GuestAnswer || app.Running || app.Caption != "I didn’t see a demonstration here.")
                throw new InvalidOperationException("Stopped action was remembered.");
            Click("Show guest");
            for (int step = 0; step < 18 && app.Walking; step++) yield return Shoot(.25f);
            if (!app.Running || app.Walking || app.Caption != app.Current.Line(5) || !app.speech.clip)
                throw new InvalidOperationException("The machine did not start and narrate.");
            yield return Voice();
            Click("Ask guest");
            yield return Shoot(1.8f);
            string expected = "I saw it. June started the " + app.MachineLabel + ".";
            if (!app.GuestAnswer || app.Caption != expected || !app.Running)
                throw new InvalidOperationException("Witness recall does not match the active machine.");
            Debug.Log("Museum verified " + app.Current.id + " / " + app.GuestName + " / " + app.Caption);
            Click("Invite guest");
            Click("Invite guest");
            yield return null;
            Click("Ask guest");
            if (app.Caption != expected) throw new InvalidOperationException("A rejoining guest forgot this visit.");
        }

        static void Click(string name)
        {
            var controls = app.GetComponent<MuseumControls>();
            var button = controls.Display.transform.Find("Selection/" + name).GetComponent<Button>();
            if (!button.IsInteractable()) throw new InvalidOperationException("Unavailable button " + name);
            button.onClick.Invoke();
            Debug.Log("Museum button " + name);
        }

        static readonly string[,] Questions = {
            { "How would you turn a pile of time cards into a paycheck?", "Why do those tape reels make it hard to find one person's record?" },
            { "Why is that Cray shaped like a horseshoe?", "How did someone give the Altair a program without a keyboard?" },
            { "How did people make music on a Commodore 64?", "What made the Amiga useful for animating a game?" },
            { "How did the first web server work at CERN?", "What happened when a family used that iMac to get online?" }
        };

        static IEnumerator Talk()
        {
            while (app.Waiting) yield return null;
            if (!app.LastLive || !app.speech.clip)
            {
                Debug.LogError("A live voice response on beta-max was not verified.");
                EditorApplication.Exit(7);
                yield break;
            }
            yield return Voice();
        }

        static IEnumerator Voice()
        {
            var clip=app.speech.clip;
            if (!clip) throw new InvalidOperationException("Missing spoken answer.");
            while (clip.loadState == AudioDataLoadState.Loading) yield return null;
            string id=frame.ToString("D5",CultureInfo.InvariantCulture);
            var data=new float[clip.samples*clip.channels];
            if (!clip.GetData(data,0)) throw new InvalidOperationException("Audio must be loaded before capture.");
            File.WriteAllBytes(Path.Combine(Folder,id+".wav"),WavCodec.Encode(data,clip.channels,clip.frequency));
            File.AppendAllText(Path.Combine(Folder,"segments.tsv"),string.Join("\t",id,app.Current.id,
                app.LastLive?"qwen4-beta-max":"recorded",app.LastQuestion,app.Caption.Replace("\n"," ").Replace("\t"," "))+"\n");
            yield return Shoot(clip.length+.43f, data, clip.frequency * clip.channels);
        }

        static IEnumerator Shoot(float seconds, float[] pcm = null, int samplesPerSecond = 0)
        {
            int count = Mathf.CeilToInt(seconds*Rate);
            var face = app.june.Face;
            int jaw = face.sharedMesh.GetBlendShapeIndex("jawOpen");
            if (jaw < 0) jaw = face.sharedMesh.GetBlendShapeIndex("mouthOpen");
            float scale = AvatarLipSync.PercentScale(face.sharedMesh,jaw);
            int shapes = face.sharedMesh.blendShapeCount;
            var viseme = new bool[shapes];
            for (int i = 0; i < shapes; i++)
                viseme[i] = face.sharedMesh.GetBlendShapeName(i).StartsWith("viseme_", StringComparison.Ordinal);
            Debug.Log("Museum captured jaw index " + jaw + ", weight scale " + scale);
            float weight = 0;
            for(int i=0; i<count; i++)
            {
                yield return null;
                if (Stills && i < count-1) continue;
                if (Live && app.Selected < 0 && i == Mathf.FloorToInt(count*.63f))
                    app.View(0);
                // Batch rendering and wall-clock playback run at different rates.
                // Drive the same amplitude fallback from the exact WAV frame being captured.
                if (pcm != null && jaw >= 0)
                {
                    int first = samplesPerSecond * i / Rate;
                    int end = Mathf.Min(pcm.Length, samplesPerSecond * (i+1) / Rate);
                    float energy = 0;
                    for (int j = first; j < end; j++) energy += pcm[j] * pcm[j];
                    float rms = Mathf.Sqrt(energy / Mathf.Max(1,end-first));
                    weight = Mathf.Lerp(weight,Mathf.Min(60,rms*325),.78f);
                    for (int j = 0; j < shapes; j++)
                        if (viseme[j]) face.SetBlendShapeWeight(j,0f);
                    face.SetBlendShapeWeight(jaw,weight*scale);
                }
                Canvas.ForceUpdateCanvases();
                app.Viewer.Render();
                var old=RenderTexture.active;
                RenderTexture.active=target;
                image.ReadPixels(new Rect(0,0,target.width,target.height),0,0);
                image.Apply();
                RenderTexture.active=old;
                File.WriteAllBytes(Path.Combine(Folder,"image-"+frame.ToString("D5")+".jpg"),image.EncodeToJPG(92));
                frame++;
            }
        }
    }
}
