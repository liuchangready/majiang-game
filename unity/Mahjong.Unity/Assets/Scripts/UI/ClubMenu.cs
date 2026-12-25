#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.InputSystem;
using Mahjong.Domain;
using Mahjong.Domain.Stacking;

namespace Mahjong.Unity.UI
{
    // The club artwork is exported from the local menu design. All choices,
    // timing and seat bindings below are native Unity controls.
    public sealed class ClubMenu : MonoBehaviour
    {
        public static readonly string[] Characters = { "octopus", "snail", "skunk", "owl" };
        static readonly string[] Names = { "章鱼", "蜗牛", "臭鼬", "猫头鹰" };
        static readonly string[] Traits = { "三腕藏花", "一路留痕", "余味悠长", "明察秋毫" };
        static readonly string[] Art = { "Octopus", "Snail", "Skunk", "Owl" };
        static readonly string[] Targets = { "清一色 · 万", "清一色 · 索", "清一色 · 筒", "大三元", "国士无双", "大四喜" };
        static readonly int[] TargetCodes = { 1, 4, 5, 2, 0, 3 };
        public static bool AiCheats { get; private set; }
        public static bool AutoTimer { get; private set; }
        static readonly int[] Seats = { 0, 1, 2, 3 };
        public static int CharacterAt(int seat) => Seats[seat];
        public static int OpponentMask(string character)
        {
            if (!AiCheats) return 0;
            int mask = 0;
            for (int i = 1; i < 4; i++) if (Characters[Seats[i]] == character) mask |= 1 << i;
            return mask;
        }

        readonly Dictionary<string,Texture2D> _loaded = new Dictionary<string,Texture2D>();
        Transform _page = null!;
        Font _font = null!;
        string _screen = "";
        bool _short, _help, _busy, _eye;
        int _target = -1;
        Text? _timer;
        Func<ILocalLiteOpeningPreparation>? _begin;
        ILocalLiteOpeningPreparation? _choice;
        Action<string,MatchLength,ILocalLiteOpeningPreparation>? _start;
        Action? _next;
        static readonly Color Cream = new Color(1f,.91f,.71f);
        static readonly Color Gold = new Color(1f,.75f,.33f);
        static readonly Color Ink = new Color(.11f,.075f,.06f,.97f);
        static readonly Color Jade = new Color(.04f,.31f,.27f,.98f);
        static readonly Color Red = new Color(.65f,.12f,.045f,.99f);

        static ClubMenu Create()
        {
            var go = new GameObject("AnimalClub", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            var canvas = go.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 1250;
            var scale = go.GetComponent<CanvasScaler>();
            scale.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scale.referenceResolution = new Vector2(1440,810);
            scale.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
            var view = go.AddComponent<ClubMenu>();
            view._font = Font.CreateDynamicFontFromOSFont(new[]{"KaiTi","Microsoft YaHei","SimHei","SimSun","Arial"},32);
            var backdrop = new GameObject("Backdrop",typeof(RectTransform),typeof(Image)).GetComponent<Image>();
            backdrop.transform.SetParent(go.transform,false);
            backdrop.rectTransform.anchorMin = Vector2.zero;
            backdrop.rectTransform.anchorMax = Vector2.one;
            backdrop.rectTransform.sizeDelta = Vector2.zero;
            backdrop.color = new Color(.065f,.036f,.026f);
            return view;
        }

        public static ClubMenu Show(Func<ILocalLiteOpeningPreparation> begin, Action<string,MatchLength,ILocalLiteOpeningPreparation> start)
        {
            var view = Create();
            view._begin = begin;
            view._start = start;
            int hero = Array.IndexOf(Characters,PlayerPrefs.GetString("LocalLite.SelectedCharacter","octopus"));
            Seats[0] = Math.Max(0, hero);
            for (int i = 1; i < 4; i++) Seats[i] = (Seats[0]+i)%4;
            view._short = PlayerPrefs.GetInt("LocalLite.MatchLength",0)==0;
            view.Home();
            return view;
        }

        public static ClubMenu Continue(ILocalLiteOpeningPreparation choice, Action ready)
        {
            var view = Create();
            view._choice = choice;
            view._next = ready;
            view.Deal();
            return view;
        }

        void OnDestroy()
        {
            foreach(var texture in _loaded.Values) if (texture != null) Destroy(texture);
            if (_font != null) Destroy(_font);
        }

        T Item<T>(string name,float x,float y,float w,float h) where T:Graphic
        {
            var go = new GameObject(name,typeof(RectTransform));
            go.transform.SetParent(_page,false);
            var g = go.AddComponent<T>();
            g.rectTransform.sizeDelta = new Vector2(w,h);
            g.rectTransform.anchoredPosition = new Vector2(x-720,405-y);
            g.raycastTarget = false;
            return g;
        }
        Text Label(string value,float x,float y,float w,float h,int size,Color? color=null)
        {
            var t = Item<Text>("Caption",x,y,w,h);
            t.font = _font;
            t.fontSize = size;
            t.color = color ?? Cream;
            t.alignment = TextAnchor.MiddleCenter;
            t.text = value;
            return t;
        }
        void Box(float x,float y,float w,float h,Color color) => Item<Image>("Panel",x,y,w,h).color=color;
        void Outline(float x,float y,float w,float h)
        {
            Box(x,y-h/2,w,3,Gold); Box(x,y+h/2,w,3,Gold);
            Box(x-w/2,y,3,h,Gold); Box(x+w/2,y,3,h,Gold);
        }
        void Tap(string name,float x,float y,float w,float h,Action click)
        {
            var image = Item<Image>(name,x,y,w,h);
            image.raycastTarget = true;
            image.color = Color.white;
            var b = image.gameObject.AddComponent<Button>();
            b.targetGraphic = image;
            var c = b.colors;
            c.fadeDuration=.08f;
            c.normalColor = Color.clear;
            c.highlightedColor = new Color(1,.82f,.44f,.12f);
            c.selectedColor = Color.clear;
            c.pressedColor = new Color(1,.77f,.37f,.28f);
            b.colors=c;
            image.canvasRenderer.SetColor(Color.clear);
            b.onClick.AddListener(()=> { if (!_busy && b!=null && b.isActiveAndEnabled) click(); });
        }
        void Plate(string name,string text,float x,float y,float w,Action click,Color color)
        {
            Box(x,y,w,59,Gold); Box(x,y,w-3,56,color);
            Label(text,x,y,w-6,53,25);
            Tap(name,x,y,w,59,click);
        }
        Texture2D Load(string key)
        {
            if (_loaded.TryGetValue(key,out var t)) return t;
            var bytes = Resources.Load<TextAsset>("Club/"+key+".png");
            if (bytes == null) throw new InvalidOperationException("Missing club artwork: "+key);
            t = new Texture2D(2,2,TextureFormat.RGBA32,false);
            t.LoadImage(bytes.bytes,true);
            t.wrapMode = TextureWrapMode.Clamp;
            _loaded[key]=t;
            return t;
        }
        void Hero(int id,float x,float y,float size)
        {
            var tex = id==0 ? Load("Octopus") : Resources.Load<Texture2D>(Art[id]+"Portrait");
            if (tex == null) return;
            float scale = size / Mathf.Max(tex.width,tex.height);
            Item<RawImage>("Portrait-"+Characters[id],x,y,tex.width*scale,tex.height*scale).texture=tex;
        }
        void Page(string screen, Action? back)
        {
            _timer=null;
            if (_page!=null) { _page.gameObject.SetActive(false); Destroy(_page.gameObject); }
            _screen=screen;
            _page=new GameObject("Club"+screen,typeof(RectTransform)).transform;
            _page.SetParent(transform,false);
            Item<RawImage>("Art",720,405,1440,810).texture=Load(screen);
            if(screen!="Home")
            {
                if(back!=null) Tap("ClubBack",134,61,165,65,back);
                else {Box(134,61,162,60,Ink); Label("下一局",134,60,160,55,23);}
                Tap("ClubHelp",1350,61,70,70,Help);
            }
            Debug.Log("CLUB_PAGE "+screen+" role="+Characters[Seats[0]]);
        }
        void Select(int index)
        {
            int old=Seats[0];
            int duplicate=Array.IndexOf(Seats,index);
            if(duplicate>0) Seats[duplicate]=old;
            Seats[0]=index;
            if (Array.IndexOf(Environment.GetCommandLineArgs(),"-club-check") >= 0) return;
            PlayerPrefs.SetString("LocalLite.SelectedCharacter",Characters[index]);
            PlayerPrefs.Save();
        }
        void Home()
        {
            _choice=null;
            Page("Home",null);
            int id=Seats[0];
            Hero(id,1054,399,id==0?650:580);
            Label(Names[id]+"  |  "+Traits[id],1053,730,290,65,29);
            Tap("ClubSolo",395,408,464,92,Room);
            Tap("ClubSettings",395,520,464,92,Settings);
            Tap("ClubRoles",395,632,464,92,()=>Roles(false));
            Tap("ClubPrev",890,730,70,70,()=>{Select((id+3)%4);Home();});
            Tap("ClubNext",1217,730,70,70,()=>{Select((id+1)%4);Home();});
            Tap("ClubHero",1054,733,248,65,()=>Roles(false));
            Tap("ClubHelp",1293,68,62,62,Help);
            Tap("ClubGear",1367,68,62,62,Settings);
        }
        void Roles(bool room)
        {
            Action back = room ? (Action)Room : Home;
            Page("Roles",back);
            for(int i=0;i<4;i++)
            {
                int k=i;float x=237+i*322;
                Hero(i,x,324,259);
                if(Seats[0]==i) Outline(x,394,298,423);
                Tap("ClubRole-"+Characters[i],x,393,300,425,()=>{Select(k);Roles(room);});
            }
            Label("出战角色   "+Names[Seats[0]]+"  ·  "+Traits[Seats[0]],536,703,680,66,29,Gold);
            Plate("ClubAccept","确认出战",1130,704,275,back,Red);
        }
        void Length()
        {
            _short=!_short;
            PlayerPrefs.SetInt("LocalLite.MatchLength",_short?0:1);
            PlayerPrefs.Save();
        }
        void Room()
        {
            _choice=null;
            Page("Room",Home);
            for(int i=0;i<4;i++)
            {
                int seat=i;float x=237+i*322;
                Hero(Seats[i],x,324,259);
                Label((i==0?"我":"电脑")+" · "+Names[Seats[i]],x,538,285,55,25,Gold);
                Label(i==0?"点击更换角色":"点击更换对手",x,578,285,37,18);
                Tap("ClubSeat"+i,x,394,300,425,()=>{
                    if(seat==0)Roles(true);
                    else { Seats[seat]=(Seats[seat]+1)%4; Room(); }
                });
            }
            Plate("ClubLength",_short?"东风战  ›":"半庄战  ›",215,705,240,()=>{Length();Room();},Jade);
            Plate("ClubAI","AI 千术   "+(AiCheats?"开":"关"),491,705,240,()=>{AiCheats=!AiCheats;Room();},AiCheats?Jade:Ink);
            Label("每局 120 点",818,706,300,64,25);
            Plate("ClubBegin","开始对局   ›",1178,705,320,()=>{_target=-1;_eye=false;if(AutoTimer) _choice=_begin!(); Deal();},Red);
        }
        void Modal()
        {
            _help=true;
            var g=Item<Image>("Curtain",720,405,1440,810);
            g.raycastTarget=true;
            g.color=new Color(0,0,0,.76f);
            Box(720,405,814,528,Gold); Box(720,405,808,522,Ink);
        }
        void Settings()
        {
            Modal();
            Label("对局设置",720,207,600,72,38,Gold);
            Plate("ClubLength",_short?"局数    东风战":"局数    半庄战",720,294,510,()=>{Length();Close();Settings();},Jade);
            Plate("ClubAI","AI 千术     "+(AiCheats?"开":"关"),720,373,510,()=>{AiCheats=!AiCheats;Close();Settings();},Jade);
            Plate("ClubTimerToggle","开局倒计时     "+(AutoTimer?"自动开始":"默认暂停"),720,452,510,()=>{AutoTimer=!AutoTimer;Close();Settings();},Jade);
            Plate("ClubExit","退出游戏",581,581,225,()=>Application.Quit(),Ink);
            Plate("ClubDone","完成",859,581,225,Close,Red);
        }
        void Help()
        {
            Modal();
            Label("千术对决",720,206,692,61,40,Gold);
            Label("开局可选一种码牌目标（30 点）和看破（10 点）。\n看破可清除对手的落汗，并阻止对手码牌。\n\n轮到自己时，花 10 点给 3 张手牌落汗，最多 12 张。\n打出后仍能追踪这张牌，之后还能看到两局。\n牌角数字表示剩余局数。蜗牛一次可选 4 张。\n\n袖里藏花与移花接木在牌桌上选择，按提示操作。",720,392,770,300,23);
            Plate("ClubDone","知道了",720,595,235,Close,Red);
        }
        void Close()
        {
            _help=false;
            if(_screen=="Home")Home();else if(_screen=="Room")Room();else if(_screen=="Roles")Roles(false);else Deal();
        }
        void Deal()
        {
            Page("Deal",_next==null?(Action)Room:null);
            for(int i=0;i<6;i++)
            {
                int k=i;
                float x=246+(i%3)*281,y=319+(i/3)*231;
                if(_target==i) {Outline(x,y,258,206);Box(x,y,255,202,new Color(1,.72f,.15f,.14f));}
                Tap("ClubTarget"+i,x,y,264,210,()=>{_target=_target==k?-1:k;Deal();});
            }
            if(_eye) Outline(1145,311,355,187);
            Label(_eye?"已开启":"未开启",1254,269,124,40,22,_eye?Gold:Cream);
            Tap("ClubEye",1145,310,360,192,()=>{_eye=!_eye;Deal();});
            int cost=(_target<0?0:ShuffleSelection.TargetCost)+(_eye?ShuffleSelection.SeeThroughCost:0);
            Label("本局选择  ·  仅自己可见",1145,466,348,46,21,Gold);
            Label((_target<0?(_eye?"看破":"不施术"):Targets[_target]+(_eye?" + 看破":"")),1145,521,349,58,27);
            Label("消耗  "+cost+" 点     余  "+(120-cost)+" 点",1145,597,352,54,23,Gold);
            _timer=Label("已暂停   ·   点击计时 10 秒",1119,164,410,58,23,Gold);
            Tap("ClubTimer",1119,164,410,57,()=>{if(_choice==null)_choice=_begin!();});
            Tap("ClubSkip",972,734,219,65,()=>Submit(true));
            Tap("ClubConfirm",1211,734,227,65,()=>Submit(false));
        }
        void Update()
        {
            if(_busy)return;
            if(Keyboard.current!=null && Keyboard.current.escapeKey.wasPressedThisFrame)
            {
                if(_help) Close(); else if(_screen=="Home")Settings(); else if(_screen=="Deal" && _next==null) Room();
                else if(_screen!="Deal")Home();
            }
            if(_choice==null || _screen!="Deal")return;
            if(_timer!=null)_timer.text="超时自动跳过   "+((_choice.RemainingMilliseconds+999)/1000)+" 秒";
            if(_choice.CanFinalize)Submit(true);
        }
        void Submit(bool skip)
        {
            if(_busy)return;
            var choice = _choice ??= _begin!();
            ShuffleTarget? target = skip||_target<0 ? null : (ShuffleTarget?)TargetCodes[_target];
            if(!choice.CanFinalize && !choice.SubmitOwn(target,!skip&&_eye) && !choice.CanFinalize)return;
            if(!choice.CanFinalize)return;
            _busy=true;
            if(_next!=null){Destroy(gameObject);_next();return;}
            Label("正在入座…",720,680,450,39,22);
            _start!(Characters[Seats[0]],_short?MatchLength.Tonpuusen:MatchLength.Hanchan,choice);
        }
        public void Fail(string message)
        {
            _busy=false;Home();
            Box(396,730,565,57,Ink);
            Label(message,396,730,558,55,18);
        }
    }
}
