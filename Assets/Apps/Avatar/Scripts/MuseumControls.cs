using System;
using Companion.Core.UI;
using UnityEngine;
using UnityEngine.UI;

namespace Companion.Avatar
{
    public sealed class MuseumControls : MonoBehaviour
    {
        static readonly Color Base = new Color32(6, 25, 33, 239);
        static readonly Color Tile = new Color32(28, 61, 72, 255);
        static readonly Color Mint = new Color32(152, 235, 218, 255);
        readonly Button[] years = new Button[4];
        MuseumGuide app;
        Button show, quiz, next, prev, ask;
        Text title, status, caption, styleText, portraitText;
        Button breeze;
        InputField input;
        bool reveal;
        RectTransform header, footer;
        public Canvas Display { get; private set; }

        static void Box(RectTransform rect, float x, float y, float w, float h)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);
            rect.anchoredPosition = new Vector2(x,-y);
            rect.sizeDelta = new Vector2(w,h);
        }

        static Text TextAt(Transform parent, string value, float x, float y, float w, float h, int size, Color color)
        {
            var text = WorldUi.AddText(parent, "Label", value, size, color, TextAnchor.MiddleLeft);
            Box(text.rectTransform, x,y,w,h);
            text.raycastTarget = false;
            text.supportRichText = false;
            return text;
        }

        static Button ActionAt(Transform parent, string name, float x, float y, float width, Action press)
        {
            var fill = WorldUi.AddImage(parent, name, Tile);
            Box(fill.rectTransform,x,y,width,40);
            fill.raycastTarget = true;
            WorldUi.MakeRounded(fill,6);
            var text = TextAt(fill.transform,name,2,0,width-4,40,16,Color.white);
            text.alignment = TextAnchor.MiddleCenter;
            text.fontStyle = FontStyle.Bold;
            var button = fill.gameObject.AddComponent<Button>();
            button.targetGraphic = fill;
            button.onClick.AddListener(()=>press());
            return button;
        }

        public void Build(MuseumGuide guide)
        {
            app = guide;
            if (app.InHeadset)
            {
                Display = WorldUi.CreateCanvas("Museum controls", new Vector2(448, app.Hair ? 441 : 395), app.Viewer);
                var head = app.Viewer.transform;
                Display.transform.position = head.TransformPoint(new Vector3(-.39f,-.25f,.87f));
                Display.transform.rotation = Quaternion.LookRotation(Display.transform.position - head.position);
            }
            else
            {
                Display = new GameObject("Museum controls",typeof(RectTransform)).AddComponent<Canvas>();
                Display.renderMode = RenderMode.ScreenSpaceCamera;
                Display.worldCamera = app.Viewer;
                Display.planeDistance = .09f;
                Display.gameObject.AddComponent<GraphicRaycaster>();
                var scaler = Display.gameObject.AddComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1280,800);
                scaler.matchWidthOrHeight = 1;
            }
            header = WorldUi.AddImage(Display.transform,"Selection",Base).rectTransform;
            WorldUi.MakeRounded(header.GetComponent<Image>(), 10);
            float inset = app.InHeadset ? 0 : 16;
            Box(header,inset,inset,448,app.Hair ? 238 : 192);
            for (int i = 0; i < years.Length; i++)
            {
                int j = i;
                years[j] = ActionAt(header, (1960+j*10) + "s", 12+j*107,12,103,()=>{
                    reveal = false;
                    app.OpenRoom(j);
                    app.Play(0);
                });
            }
            title = TextAt(header,"",14,56,336,32,18,Mint);
            title.resizeTextForBestFit = true;
            title.resizeTextMinSize = 13;
            title.resizeTextMaxSize = 18;
            if (MuseumRoute.Available(MuseumRoute.Avatar))
                ActionAt(header,"Avatar",358,52,78,()=>{
                    app.Stop();
                    MuseumRoute.Open(MuseumRoute.Avatar);
                });
            title.fontStyle = FontStyle.Bold;
            prev = ActionAt(header,"<",12,93,44,()=>Visit(-1));
            next = ActionAt(header,">",60,93,44,()=>Visit(1));
            ActionAt(header,"Room",108,93,77,()=>app.View(-1));
            show = ActionAt(header,"Demonstrate",189,93,247,()=>app.Demonstrate());
            ActionAt(header,"Tour",12,139,76,()=>{app.View(-1);app.Play(0);});
            ActionAt(header,"Story",92,139,80,()=>app.Play(8));
            quiz = ActionAt(header,"Quiz",176,139,88,()=>{app.Play(reveal?7:6);reveal=!reveal;});
            ActionAt(header,"Explain",268,139,95,()=>app.Play(app.Selected + 1));
            ActionAt(header,"Stop",367,139,69,()=>app.Stop());

            if (app.Hair)
            {
                var hair = ActionAt(header,"Hair",12,185,app.InHeadset ? 216 : 166,()=>{
                    app.Hair.Select((app.Hair.Index+1) % app.Hair.Count);
                    if (app.Selected >= 0 && !app.InHeadset) app.ShowPortrait();
                });
                styleText = hair.GetComponentInChildren<Text>();
                breeze = ActionAt(header,"Breeze",app.InHeadset?232:182,185,app.InHeadset?100:79,
                    ()=>app.Hair.Breeze = !app.Hair.Breeze);
                ActionAt(header,"Walk",app.InHeadset ? 336 : 265,185,app.InHeadset ? 100 : 75,
                    app.WalkTour).interactable = app.motion && app.tourMotion;
                if (!app.InHeadset)
                {
                    var portrait = ActionAt(header,"Portrait",344,185,92,()=>{
                        if (app.Portrait) app.View(-1); else app.ShowPortrait();
                    });
                    portraitText = portrait.GetComponentInChildren<Text>();
                }
            }

            footer = WorldUi.AddImage(Display.transform,"Guide",Base).rectTransform;
            WorldUi.MakeRounded(footer.GetComponent<Image>(), 10);
            footer.anchorMin = footer.anchorMax = footer.pivot = new Vector2(.5f,0);
            footer.anchoredPosition = new Vector2(0,inset);
            var width = app.InHeadset ? 448 : 800;
            footer.sizeDelta = new Vector2(width,app.CanAsk ? 160 : 112);
            status = TextAt(footer,"",15,5,width-30,25,14,Mint);
            status.fontStyle = FontStyle.Bold;
            status.resizeTextForBestFit = true;
            status.resizeTextMinSize = 11;
            status.resizeTextMaxSize = 14;
            caption = TextAt(footer,"",15,30,width-30,73,21,Color.white);
            caption.resizeTextForBestFit = true;
            caption.resizeTextMinSize = 12;
            caption.resizeTextMaxSize = 21;
            if (!app.CanAsk) return;
            var field = WorldUi.AddImage(footer,"Question",Tile);
            Box(field.rectTransform,12,108,width-131,40);
            field.raycastTarget = true;
            input = field.gameObject.AddComponent<InputField>();
            input.textComponent = TextAt(field.transform,"",12,0,width-155,40,17,Color.white);
            input.placeholder = TextAt(field.transform,"Ask June about this room…",12,0,width-155,40,17,Mint);
            input.characterLimit = 500;
            input.onSubmit.AddListener(_=>Send());
            ask = ActionAt(footer,"Ask June",width-115,108,103,Send);
        }

        void Visit(int step)
        {
            int index = app.Selected < 0 ? (step < 0 ? 3 : 0) : (app.Selected + 4 + step) % 4;
            app.View(index);
            app.Play(index + 1);
        }

        void Send()
        {
            if (!app.Waiting && !string.IsNullOrWhiteSpace(input.text))
            {
                app.Ask(input.text);
                input.SetTextWithoutNotify("");
            }
        }

        int era = -1, selected = -2, style = -1;
        bool active;
        void Update()
        {
            if (!app || !status) return;
            if (!app.InHeadset)
            {
                var area = (RectTransform)Display.transform;
                float scale = Mathf.Min(1, (area.rect.width-32) / header.sizeDelta.x);
                header.localScale = Vector3.one * scale;
                footer.localScale = Vector3.one * Mathf.Min(1, (area.rect.width-32) / footer.sizeDelta.x);
            }
            if (era != app.Era || selected != app.Selected || active != app.Running)
            {
                era=app.Era;
                selected=app.Selected;
                active=app.Running;
                for(int i=0; i<4; i++)
                {
                    years[i].image.color = i == era ? Mint : Tile;
                    years[i].GetComponentInChildren<Text>().color = i == era ? Base : Color.white;
                }
                title.text = selected < 0 ? app.Current.label :
                    (selected+1) + " / 4    " + app.Current.things[selected].name;
                var demo = app.Current.things[app.Current.Demo].use;
                show.GetComponentInChildren<Text>().text = active ? demo.off : demo.on;
            }
            if (app.Hair)
            {
                if (style != app.Hair.Index)
                {
                    style = app.Hair.Index;
                    styleText.text = "Hair · " + app.Hair.Label;
                }
                breeze.interactable = style > 0 && app.motion;
                var on = breeze.interactable && app.Hair.Breeze;
                breeze.image.color = on ? Mint : Tile;
                breeze.GetComponentInChildren<Text>().color = on ? Base : Color.white;
                if (portraitText) portraitText.text = app.Portrait ? "Wide" : "Portrait";
            }
            quiz.GetComponentInChildren<Text>().text = reveal ? "Answer" : "Quiz";
            status.text = app.LastSafety ? "LOCAL SAFETY MESSAGE" :
                app.LastLive ? "JUNE   /   QWEN4   ·   BETA-MAX" +
                (app.LastQuestion.Length <= 68 && !app.InHeadset ? "      " + app.LastQuestion : "") :
                app.Waiting ? "JUNE    /    CONNECTING TO BETA-MAX" : "JUNE    /    GUIDED TOUR";
            caption.text = app.Caption;
            if (ask) ask.interactable = !app.Waiting;
        }

        void OnDestroy()
        {
            if (Display) Destroy(Display.gameObject);
        }
    }
}
