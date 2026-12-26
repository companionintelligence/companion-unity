#if COMPANION_ULIPSYNC
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Companion.AI;
using Companion.AI.Avatar;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Companion.Avatar.EditorTools
{
    // Render the same museum walk as the app. The offline timeline feeds the recording and
    // the viseme analyser from one PCM buffer, independent of editor stalls or speaker output.
    public static class MuseumWalkCapture
    {
        const int Rate=24, Width=1440, Height=810;
        static string Folder => Environment.GetEnvironmentVariable("COMPANION_WALK_CAPTURE");
        static bool Stills => Environment.GetEnvironmentVariable("COMPANION_WALK_STILLS") == "1";
        public static void Run()
        {
            if (!Application.isBatchMode || string.IsNullOrEmpty(Folder))
                throw new InvalidOperationException("Use batch mode and set COMPANION_WALK_CAPTURE.");
            Directory.CreateDirectory(Folder);
            if (Directory.GetFileSystemEntries(Folder).Length > 0)
                throw new IOException("Choose a new or empty output folder.");
            EditorSceneManager.OpenScene(MuseumSceneBuilder.Path);
            EditorApplication.EnterPlaymode();
        }

        [InitializeOnLoadMethod]
        static void Watch()
        {
            if (!Application.isBatchMode || string.IsNullOrEmpty(Folder)) return;
            EditorApplication.playModeStateChanged += state => {
                if (state != PlayModeStateChange.EnteredPlayMode) return;
                var app=UnityEngine.Object.FindAnyObjectByType<MuseumGuide>();
                if (!app) EditorApplication.Exit(2);
                else app.StartCoroutine(Record(app));
            };
            double deadline=EditorApplication.timeSinceStartup+720;
            EditorApplication.update += () => {
                if (EditorApplication.timeSinceStartup>deadline) EditorApplication.Exit(3);
            };
        }

        static IEnumerator Record(MuseumGuide app)
        {
            Time.captureFramerate=Rate;
            yield return null;
            yield return null;
            var camera=app.Viewer;
            if (!camera || app.InHeadset) throw new InvalidOperationException("Use desktop Play Mode.");
            app.GetComponent<MuseumControls>().Display.enabled=false;
            app.june.GetComponent<BlinkController>().enabled=false;
            app.speech.mute=true;
            app.enabled=false; // Manually advance the pose, face and guide solvers at capture time.
            var target=new RenderTexture(Width,Height,24) { antiAliasing=4 };
            var pixels=new Texture2D(Width,Height,TextureFormat.RGB24,false);
            camera.targetTexture=target;
            var face=app.june.Face;
            for (int room=0;room<4;room++)
            {
                app.OpenRoom(room);
                app.Hair.Select((room+1)%app.Hair.Count);
                app.WalkTour();
                if (!app.Walking) throw new InvalidOperationException("Missing museum walk.");
                app.speech.Stop();
                var intro=app.tour[room*MuseumGuide.ClipsPerRoom];
                var story=app.tour[room*MuseumGuide.ClipsPerRoom+8];
                foreach (var source in new[] {intro,story})
                {
                    source.LoadAudioData();
                    while(source.loadState==AudioDataLoadState.Loading) yield return null;
                }
                var sampleRate=AudioSettings.outputSampleRate;
                int start=8, next=start+Mathf.CeilToInt(intro.length*Rate)+9;
                int frames=next+Mathf.CeilToInt(story.length*Rate)+14;
                var pcm=new float[frames*sampleRate/Rate];
                Mix(intro,pcm,sampleRate,start);
                Mix(story,pcm,sampleRate,next);
                var speech=Analyse(pcm,sampleRate);
                var file=Path.Combine(Folder,room.ToString(CultureInfo.InvariantCulture));
                File.WriteAllBytes(file+".wav",WavCodec.Encode(pcm,1,sampleRate));
                File.AppendAllText(Path.Combine(Folder,"captions.tsv"),
                    $"{room}\t{frames}\t{start}\t{next}\t{app.Current.Line(0)}\t{app.Current.Line(8)}\n");
                Debug.Log($"WALK {room} {app.Hair.Label} frames={frames} pcm={pcm.Length} rate={sampleRate}");
                float peak=0;
                using var log=new StreamWriter(file+".tsv");
                log.WriteLine("frame\tx\ty\tz\tjaw\tvowel\tstrength");
                for (int frame=0;frame<frames;frame++)
                {
                    yield return null;
                    float t=frame/(float)Rate;
                    var root=app.WalkPosition(t);
                    var eye=Compose(camera,root,t,room,next/(float)Rate,frames/(float)Rate);
                    float glance=Pulse(t,1,1.8f,2.7f) - .55f*Pulse(t,6.4f,7.2f,8.1f) +
                        .68f*Pulse(t,9.2f,10,11);
                    app.SampleWalk(t,eye+Vector3.right*(1.12f*glance));
                    int index=Mathf.Clamp(Mathf.RoundToInt((t+.05f)*60),0,speech.Length-1);
                    var sample=speech[index];
                    peak=Mathf.Max(peak,sample.level);
                    Speak(face,sample,t);
                    app.Hair.Tick(1f/Rate,true,true);
                    log.WriteLine(FormattableString.Invariant($"{frame}\t{root.x:F4}\t{root.y:F4}\t{root.z:F4}\t{sample.level:F3}\t{sample.vowel}\t{sample.peak:F3}"));
                    if(Stills && frame%12!=0) continue;
                    camera.Render();
                    var old=RenderTexture.active;
                    RenderTexture.active=target;
                    pixels.ReadPixels(new Rect(0,0,Width,Height),0,0);
                    RenderTexture.active=old;
                    File.WriteAllBytes($"{file}-{frame:D4}.jpg",pixels.EncodeToJPG(95));
                }
                if(peak<.35f) throw new InvalidOperationException("Speech analysis was silent.");
            }
            camera.targetTexture=null;
            target.Release();
            UnityEngine.Object.Destroy(target);
            UnityEngine.Object.Destroy(pixels);
            Time.captureFramerate=0;
            Debug.Log("WALK complete");
            EditorApplication.Exit(0);
        }

        static float Ease(float t,float a,float b) => Mathf.SmoothStep(0,1,Mathf.InverseLerp(a,b,t));
        static float Pulse(float t,float a,float b,float c) => Ease(t,a,b)-Ease(t,b,c);

        static Vector3 Compose(Camera camera,Vector3 root,float t,int room,float second,float end)
        {
            float side=room==1 || room==3 ? -1 : 1;
            float close=Ease(t,1.35f,4.65f);
            float arc=side*Mathf.Lerp(room==3?9:-7,room==3?36:22,Ease(t,.63f,4.4f));
            float range=Mathf.Lerp(3.32f,1.22f,close);
            float elevation=Mathf.Lerp(1.12f,1.59f,close);
            float aim=Mathf.Lerp(.872f,1.405f,close);
            float pan=Mathf.Lerp(-.14f,.04f,close)*side;
            if (t>=second-.12f)
            {
                float slide=Ease(t,second-.12f,end-.45f);
                arc=side*Mathf.Lerp(room==3?-28:-55,room==3?18:7,slide);
                range=Mathf.Lerp(1.225f,.74f,slide);
                elevation=Mathf.Lerp(1.49f,1.61f,slide);
                aim=Mathf.Lerp(1.405f,1.552f,slide);
                pan=side*Mathf.Lerp(.075f,-.009f,slide);
            }
            var eye=root+Quaternion.Euler(0,arc,0)*new Vector3(0,elevation,range);
            camera.fieldOfView=43;
            camera.transform.SetPositionAndRotation(eye,Quaternion.LookRotation(root+new Vector3(pan,aim,0)-eye));
            return eye;
        }

        static void Mix(AudioClip source,float[] track,int sampleRate,int firstFrame)
        {
            var raw=new float[source.samples*source.channels];
            if(!source.GetData(raw,0)) throw new InvalidOperationException("Narration is unreadable.");
            int start=firstFrame*sampleRate/Rate;
            for(int i=0; i<source.samples*(double)sampleRate/source.frequency; i++)
            {
                double pos=i*(double)source.frequency/sampleRate;
                int index=(int)pos;
                for(int ch=0;ch<source.channels;ch++)
                {
                    int a=index*source.channels+ch,b=Math.Min(index+1,source.samples-1)*source.channels+ch;
                    track[start+i]+=Mathf.Lerp(raw[a],raw[b],(float)(pos-index))/source.channels;
                }
            }
        }

        struct Mouth
        {
            public string vowel;
            public float[] weights;
            public float level, peak;
        }

        static Mouth[] Analyse(float[] pcm,int sampleRate)
        {
            var data=new Mouth[pcm.Length*60/sampleRate];
            var block=new float[sampleRate/60];
            var analyser=new GameObject("June speech analysis").AddComponent<uLipSync.uLipSync>();
            analyser.OnBakeStart(AvatarLipSyncProfile.Load());
            try
            {
                float level=0;
                for(int i=0;i<data.Length;i++)
                {
                    Array.Copy(pcm,i*block.Length,block,0,block.Length);
                    analyser.OnBakeUpdate(block,1);
                    var result=analyser.result;
                    var frame=new Mouth{weights=new float[Visemes.PhonemeMap.Count]};
                    level=Mathf.Lerp(level,Mathf.Clamp01(result.rawVolume*10f),.55f);
                    frame.level=level;
                    for(int k=0;k<frame.weights.Length;k++)
                    {
                        var key=Visemes.PhonemeMap[k].Key;
                        result.phonemeRatios.TryGetValue(key,out float value);
                        frame.weights[k]=Mathf.Lerp(i>0?data[i-1].weights[k]:0,value,.48f);
                        if (value>frame.peak) { frame.vowel=key;frame.peak=value; }
                    }
                    data[i]=frame;
                }
            }
            finally
            {
                analyser.OnBakeEnd();
                UnityEngine.Object.Destroy(analyser.gameObject);
            }
            return data;
        }

        static void Speak(SkinnedMeshRenderer face,Mouth speech,float t)
        {
            var mesh=face.sharedMesh;
            void Set(string name,float value)
            {
                int i=mesh.GetBlendShapeIndex(name);
                if(i>=0) face.SetBlendShapeWeight(i,Mathf.Clamp01(value)*100f*AvatarLipSync.PercentScale(mesh,i));
            }
            for(int k=0;k<speech.weights.Length;k++)
                Set(Visemes.PhonemeMap[k].Value,speech.weights[k]*speech.level*.91f);
            Set("jawOpen",speech.level*.36f);
            float blink=0;
            foreach(float onset in new[]{.95f,3.07f,5.73f,8.36f,11.02f})
                blink+=Pulse(t,onset,onset+.075f,onset+.20f);
            Set("eyeBlinkLeft",blink);
            Set("eyeBlinkRight",blink);
            float smile=.19f+.13f*Mathf.Cos(1.27f*t)-.06f*speech.level;
            Set("mouthSmileLeft",smile);
            Set("mouthSmileRight",smile*.93f);
            Set("browInnerUp",.08f+speech.level*.08f);
            Set("browOuterUpRight",.14f+.16f*Pulse(t,3.6f,4.1f,4.8f));
        }
    }
}
#endif
