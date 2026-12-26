#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.InputSystem;
using Mahjong.Domain;
using Mahjong.Domain.Stacking;
using Mahjong.Domain.Cheat;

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
        static MatchLength _activeLength;
        public static bool AutoTimer { get; private set; }
        const int RandomRole = -1;
        static readonly string[] Winds = { "东", "南", "西", "北" };
        // Room choices can be random. The match and settlement always see concrete roles.
        readonly int[] _opponents = { RandomRole, RandomRole, RandomRole };
        static readonly int[] Seats = new int[4];
        public static int CharacterAt(int seat) => Seats[seat];
        public static int OpponentMask(string character)
        {
            int mask = 0;
            for (int i = 1; i < 4; i++) if (Characters[Seats[i]] == character) mask |= 1 << i;
            return mask;
        }

        readonly Dictionary<string,Texture2D> _loaded = new Dictionary<string,Texture2D>();
        Transform _page = null!;
        Font _font = null!;
        string _screen = "";
        bool _short, _busy, _eye, _prefsDirty;
        RectTransform? _modal;
        Transform? _container;
        Transform Parent => _container ?? _modal ?? _page;
        int _target = -1;
        Text? _timer;
        Func<ILocalLiteOpeningPreparation>? _begin;
        ILocalLiteOpeningPreparation? _choice;
        Action<SeatCharacters,MatchLength,ILocalLiteOpeningPreparation>? _start;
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

        public static ClubMenu Show(Func<ILocalLiteOpeningPreparation> begin, Action<SeatCharacters,MatchLength,ILocalLiteOpeningPreparation> start)
        {
            var view = Create();
            view._begin = begin;
            view._start = start;
            int hero = Array.IndexOf(Characters,PlayerPrefs.GetString("LocalLite.SelectedCharacter","octopus"));
            Seats[0] = Math.Max(0, hero);
            view._short = Array.IndexOf(Environment.GetCommandLineArgs(),"-club-check") >= 0 || PlayerPrefs.GetInt("LocalLite.MatchLength",0)==0;
            view.Home();
            return view;
        }

        public static ClubMenu Continue(ILocalLiteOpeningPreparation choice, Action ready)
        {
            var view = Create();
            view._short = _activeLength == MatchLength.Tonpuusen;
            view._choice = choice;
            view._next = ready;
            view.Deal();
            return view;
        }

        void OnDestroy()
        {
            foreach(var texture in _loaded.Values) if (texture != null) Destroy(texture);
            if (_font != null) Destroy(_font);
            if (_disc != null) Destroy(_disc);
        }

        T Item<T>(string name,float x,float y,float w,float h) where T:Graphic
        {
            var go = new GameObject(name,typeof(RectTransform));
            go.transform.SetParent(Parent,false);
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
        RectTransform Group(string name, Action draw)
        {
            var root=new GameObject(name,typeof(RectTransform)).GetComponent<RectTransform>();
            root.SetParent(Parent,false);
            Transform? previous=_container;
            _container=root;
            try { draw(); }
            finally { _container=previous; }
            return root;
        }
        void Outline(float x,float y,float w,float h)
        {
            Box(x,y-h/2,w,3,Gold); Box(x,y+h/2,w,3,Gold);
            Box(x-w/2,y,3,h,Gold); Box(x+w/2,y,3,h,Gold);
        }
        Image Tap(string name,float x,float y,float w,float h,Action click)
        {
            var image = Item<Image>(name,x,y,w,h);
            image.raycastTarget = true;
            image.color = Color.white;
            var b = image.gameObject.AddComponent<Button>();
            b.targetGraphic = image;
            var c = b.colors;
            // A fading hit area can still tint the seat when a fast picker closes.
            c.fadeDuration=0f;
            c.normalColor = Color.clear;
            c.disabledColor = Color.clear;
            c.highlightedColor = new Color(1,.82f,.44f,.12f);
            c.selectedColor = Color.clear;
            c.pressedColor = new Color(1,.77f,.37f,.28f);
            // Set the initial tint before assigning colors, so Unity never starts a white-to-clear tween.
            image.canvasRenderer.SetColor(Color.clear);
            b.colors=c;
            b.onClick.AddListener(()=> { if (!_busy && b!=null && b.isActiveAndEnabled && b.IsInteractable()) click(); });
            return image;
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
        void Hero(int id,float x,float y,float size) =>
            SetPortrait(Item<RawImage>("Portrait-"+Characters[id],x,y,size,size),id,size);

        void SetPortrait(RawImage image,int id,float size)
        {
            var tex=id==0 ? Load("Octopus") : Resources.Load<Texture2D>(Art[id]+"Portrait");
            image.enabled=tex!=null;
            if(tex==null) return;
            float scale=size/Mathf.Max(tex.width,tex.height);
            image.rectTransform.sizeDelta=new Vector2(tex.width*scale,tex.height*scale);
            image.texture=tex;
        }
        void SavePreferences()
        {
            if(!_prefsDirty) return;
            PlayerPrefs.Save();
            _prefsDirty=false;
        }
        void Page(string screen, Action? back)
        {
            Close();
            SavePreferences();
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
            Seats[0]=index;
            if (Array.IndexOf(Environment.GetCommandLineArgs(),"-club-check") >= 0) return;
            PlayerPrefs.SetString("LocalLite.SelectedCharacter",Characters[index]);
            _prefsDirty=true;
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
            Tap("ClubRoles",395,632,464,92,Roles);
            Tap("ClubHero",1054,730,396,70,Roles);
            Tap("ClubHelp",1293,68,62,62,Help);
            Tap("ClubGear",1367,68,62,62,Settings);
        }
        void Roles()
        {
            Page("Roles",Home);
            var border=Group("ClubRoleBorder",()=>Outline(720,405,298,423));
            var selected=Label("",536,703,680,66,29,Gold);
            void Refresh()
            {
                int id=Seats[0];
                border.anchoredPosition=new Vector2(237+id*322-720,405-394);
                selected.text="出战角色   "+Names[id]+"  ·  "+Traits[id];
            }
            for(int i=0;i<4;i++)
            {
                int k=i;float x=237+i*322;
                Hero(i,x,324,259);
                Tap("ClubRole-"+Characters[i],x,393,300,425,()=>{Select(k);Refresh();});
            }
            Refresh();
            Plate("ClubAccept","确认出战",1130,704,275,Home,Red);
        }
        MatchLength SelectedLength => _short ? MatchLength.Tonpuusen : MatchLength.Hanchan;
        GameRuleConfig SelectedRules => GameRuleConfig.Product(SelectedLength);
        int StartingPoints => SelectedRules.Economy.InitialPoints;
        static string OpponentName(int id) => id == RandomRole ? "随机" : Names[id];
        string LengthName => _short ? "1/4 庄" : "半庄";
        void LengthControl(bool settings)
        {
            // Keep the button, its focus and the surrounding artwork alive across clicks.
            float x=settings?720:255, y=settings?320:705, width=settings?510:320;
            Box(x,y,width,59,Gold);
            Box(x,y,width-3,56,Jade);
            var length=Label(LengthName,settings?593:236,y,120,53,25);
            length.name="ClubLengthName";
            if(settings) Label("·",668,y,30,53,25);
            else Label("›",319,y,32,53,25);

            Color color=settings?Cream:Gold;
            int size=settings?25:26;
            Label("千术值",settings?750:663,y,100,53,size,color);
            var points=Label(StartingPoints.ToString(),settings?833:753,y,60,53,size,color);
            points.name="ClubLengthPoints";
            Label("点",settings?881:802,y,38,53,size,color);

            Tap("ClubLength",x,y,width,59,()=>{
                _short=!_short;
                length.text=LengthName;
                points.text=StartingPoints.ToString();
                if (Array.IndexOf(Environment.GetCommandLineArgs(),"-club-check") >= 0) return;
                PlayerPrefs.SetInt("LocalLite.MatchLength",_short?0:1);
                _prefsDirty=true;
            });
        }
        void Room()
        {
            _choice=null;
            Page("Room",Home);
            Hero(Seats[0],237,324,259);
            Label("我 · "+Names[Seats[0]],237,538,285,55,25,Gold);
            Label(Traits[Seats[0]],237,578,285,37,18);
            for(int seat=1;seat<4;seat++) OpponentSeat(seat);
            LengthControl(settings:false);
            Plate("ClubBegin","开始对局   ›",1178,705,320,()=>{_target=-1;_eye=false;if(AutoTimer) _choice=_begin!(); Deal();},Red);
        }
        void OpponentSeat(int seat)
        {
            float x=237+seat*322;
            var mystery=Group("Mystery"+seat,()=>Mystery(x,324,206,"ClubRandom"+seat));
            var portrait=Item<RawImage>("OpponentPortrait"+seat,x,324,259,259);
            var caption=Label("",x,538,285,55,25,Gold);
            Label("点击选择角色",x,578,285,37,18);
            void Refresh(int id)
            {
                _opponents[seat-1]=id;
                mystery.gameObject.SetActive(id==RandomRole);
                portrait.gameObject.SetActive(id!=RandomRole);
                if(id!=RandomRole) SetPortrait(portrait,id,259);
                caption.text="电脑 · "+OpponentName(id);
            }
            Refresh(_opponents[seat-1]);
            Tap("ClubSeat"+seat,x,394,300,425,()=>OpponentPicker(seat,Refresh));
        }
        void Mystery(float x,float y,float size,string name)
        {
            void Diamond(float side,Color color)
            {
                var image=Item<Image>("Medallion",x,y,side,side);
                image.color=color;
                image.rectTransform.localRotation=Quaternion.Euler(0,0,45);
            }
            Diamond(size*.72f,new Color(.76f,.49f,.2f));
            Diamond(size*.70f,new Color(.25f,.10f,.06f));
            Diamond(size*.63f,new Color(.56f,.32f,.13f));
            Diamond(size*.62f,new Color(.13f,.065f,.047f));
            var mark=Label("?",x,y-size*.043f,size,size,Mathf.RoundToInt(size*.65f),Gold);
            mark.name=name;
        }

        Sprite? _disc;
        Sprite Disc
        {
            get
            {
                if(_disc!=null) return _disc;
                const int side=320;
                var tex=new Texture2D(side,side,TextureFormat.RGBA32,false);
                var pixels=new Color32[side*side];
                for(int y=0;y<side;y++)
                for(int x=0;x<side;x++)
                {
                    float dx=x+.5f-side/2,dy=y+.5f-side/2;
                    float a=Mathf.Clamp01((side/2-Mathf.Sqrt(dx*dx+dy*dy))*.55f);
                    pixels[y*side+x]=new Color32(255,255,255,(byte)(a*255));
                }
                tex.wrapMode=TextureWrapMode.Clamp;
                tex.SetPixels32(pixels);
                tex.Apply(false,true);
                _loaded["Disc"]=tex;
                _disc=Sprite.Create(tex,new Rect(0,0,side,side),new Vector2(.5f,.5f),100,0,SpriteMeshType.FullRect);
                return _disc;
            }
        }
        Image Circle(float x,float y,float size,Color color)
        {
            var g=Item<Image>("Circle",x,y,size,size);
            g.sprite=Disc;
            g.color=color;
            return g;
        }
        void Avatar(int id,float x,float y,bool current)
        {
            var rim=current?Gold:new Color(.78f,.5f,.24f);
            if(current) Circle(x,y,167,Gold);
            Circle(x,y,163,current?Jade:rim);
            Circle(x,y,159,new Color(.13f,.057f,.033f));
            Circle(x,y,151,rim);
            var face=Circle(x,y,147,current?Jade:new Color(.27f,.13f,.078f));
            if(id==RandomRole)
            {
                Label("?",x,y-6,148,148,99,Gold).name="ClubPickerRandom";
                return;
            }
            face.gameObject.AddComponent<Mask>().showMaskGraphic=true;
            var tex=id==0?Load("Octopus"):Resources.Load<Texture2D>(Art[id]+"Portrait");
            if(tex==null) return;
            float zoom=id==0?1.43f:id==1?1.52f:id==2?1.44f:1.36f;
            float scale=147*zoom/Mathf.Max(tex.width,tex.height);
            var portrait=Item<RawImage>("Face-"+Characters[id],720,405,tex.width*scale,tex.height*scale);
            portrait.texture=tex;
            portrait.transform.SetParent(face.transform,false);
            float dx=id==0?6:id==1?-9:id==2?-15:11;
            portrait.rectTransform.anchoredPosition=new Vector2(dx,(id==0?85:id==3?65:61)-tex.height*scale/2);
        }
        void OpponentPicker(int seat,Action<int> select)
        {
            const int columns=5, pitch=166;
            int total=Characters.Length+1;
            int rows=(total+columns-1)/columns;
            int visible=Math.Min(rows,2)*pitch;
            float height=visible+204,top=405-height/2;
            Modal(898,height);
            Label(Winds[seat]+"家 · 选择角色",720,top+61,600,64,34,Gold);
            foreach(int side in new[]{-1,1})
            {
                Box(720+side*274,top+61,210,1,new Color(.76f,.48f,.18f));
                var accent=Item<Image>("Jewel",720+side*164,top+61,8,8);
                accent.color=Gold;
                accent.rectTransform.localRotation=Quaternion.Euler(0,0,45);
            }
            var surface=Item<Image>("ClubList",720,top+100+visible/2,800,visible);
            surface.raycastTarget=true;
            surface.color=Color.clear;
            var viewport=surface.rectTransform;
            surface.gameObject.AddComponent<RectMask2D>();
            var body=new GameObject("Rows",typeof(RectTransform)).GetComponent<RectTransform>();
            body.SetParent(viewport,false);
            body.anchorMin=body.anchorMax=body.pivot=new Vector2(.5f,1);
            body.sizeDelta=new Vector2(800,rows*pitch);
            body.anchoredPosition=Vector2.zero;
            if(rows>2)
            {
                var scroll=surface.gameObject.AddComponent<ScrollRect>();
                scroll.viewport=viewport;
                scroll.content=body;
                scroll.horizontal=false;
                scroll.vertical=true;
                scroll.movementType=ScrollRect.MovementType.Clamped;
                scroll.scrollSensitivity=42;
                scroll.decelerationRate=.09f;
                float length=visible-24,bar=length*2/rows;
                Box(1130,top+100+visible/2,3,length,new Color(.38f,.21f,.12f));
                var thumb=Item<Image>("ScrollThumb",1130,top+112+bar/2,5,bar);
                thumb.color=Gold;
                var start=thumb.rectTransform.anchoredPosition;
                scroll.onValueChanged.AddListener(pos=>thumb.rectTransform.anchoredPosition=start+Vector2.down*((1-pos.y)*(length-bar)));
            }
            for(int n=0;n<total;n++)
            {
                int id=n-1;
                bool current=_opponents[seat-1]==id;
                var cell=new GameObject("Option-"+n,typeof(RectTransform)).GetComponent<RectTransform>();
                cell.SetParent(body,false);
                cell.anchorMin=cell.anchorMax=new Vector2(.5f,1);
                cell.anchoredPosition=new Vector2((n%columns-2)*160,-68-(n/columns)*pitch);
                cell.sizeDelta=new Vector2(160,pitch);
                var icon=new GameObject("Icon",typeof(RectTransform)).GetComponent<RectTransform>();
                icon.SetParent(cell,false);
                icon.localScale=Vector3.one*.69f;
                _container=icon;
                Avatar(id,720,405,current);
                _container=cell;
                Label(OpponentName(id),720,476,151,34,23,current?Gold:Cream);
                string key=id<0?"random":Characters[id];
                Action choose=()=>{select(id);Close();};
                var pick=Tap("ClubPick-"+key,720,405,118,118,choose);
                pick.sprite=Disc;
                Tap("ClubName-"+id,720,476,136,32,choose).color=Color.clear;
            }
            _container=null;
            Plate("ClubCancel","取消",720,top+height-59,190,Close,Ink);
        }
        void Modal(float width=814,float height=528)
        {
            // Keep the current page intact while the sibling overlay owns input.
            var input=_page.GetComponent<CanvasGroup>() ?? _page.gameObject.AddComponent<CanvasGroup>();
            input.interactable=false;
            input.blocksRaycasts=false;
            _modal=new GameObject("ClubModal",typeof(RectTransform)).GetComponent<RectTransform>();
            _modal.SetParent(transform,false);
            var curtain=Item<Image>("Curtain",720,405,1440,810);
            curtain.color=new Color(0,0,0,.76f);
            curtain.raycastTarget=true;
            var dismiss=curtain.gameObject.AddComponent<Button>();
            dismiss.transition=Selectable.Transition.None;
            dismiss.onClick.AddListener(Close);
            var frame=Item<Image>("ModalFrame",720,405,width,height);
            frame.color=Gold;
            frame.raycastTarget=true;
            Box(720,405,width-5,height-5,new Color(.105f,.047f,.042f));
            Box(720,405,width-22,height-22,new Color(.48f,.275f,.128f));
            Box(720,405,width-25,height-25,new Color(.133f,.063f,.049f));
            foreach(int horizontal in new[]{-1,1})
            foreach(int vertical in new[]{-1,1})
            {
                float x=720+horizontal*(width/2-12), y=405+vertical*(height/2-12);
                Box(x-horizontal*18,y,38,3,Gold);
                Box(x,y-vertical*18,3,38,Gold);
            }
        }
        void Settings()
        {
            Modal();
            Label("对局设置",720,207,600,72,38,Gold);
            LengthControl(settings:true);
            Box(720,420,510,59,Gold);
            Box(720,420,507,56,Jade);
            Label("开局倒计时",638,420,180,53,25);
            var mode=Label(AutoTimer?"自动开始":"默认暂停",813,420,150,53,25);
            mode.name="ClubTimerMode";
            Tap("ClubTimerToggle",720,420,510,59,()=>{
                AutoTimer=!AutoTimer;
                mode.text=AutoTimer?"自动开始":"默认暂停";
            });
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
            if(_modal==null) return;
            _modal.gameObject.SetActive(false);
            Destroy(_modal.gameObject);
            _modal=null;
            var input=_page.GetComponent<CanvasGroup>();
            input.interactable=true;
            input.blocksRaycasts=true;
            SavePreferences();
        }
        void Deal()
        {
            Page("Deal",_next==null?(Action)Room:null);
            Box(1218,61,136,36,new Color(.10196f,.06667f,.0549f));
            Label("千术值  "+StartingPoints,1218,60,136,36,22,Gold);
            var highlight=Group("ClubTargetHighlight",()=>{
                Outline(720,405,258,206);
                Box(720,405,255,202,new Color(1,.72f,.15f,.14f));
            });
            var eyeBorder=Group("ClubEyeBorder",()=>Outline(1145,311,355,187));
            var eyeState=Label("",1254,269,124,40,22);
            Label("本局选择  ·  仅自己可见",1145,466,348,46,21,Gold);
            var summary=Label("",1145,521,349,58,27);
            Label("消耗",1021,597,60,54,23,Gold);
            var spent=Label("",1080,597,46,54,23,Gold);
            spent.name="ClubSpent";
            Label("点",1116,597,32,54,23,Gold);
            Label("余",1190,597,32,54,23,Gold);
            var balance=Label("",1244,597,54,54,23,Gold);
            balance.name="ClubBalance";
            Label("点",1286,597,32,54,23,Gold);
            void Refresh()
            {
                highlight.gameObject.SetActive(_target>=0);
                if(_target>=0)
                    highlight.anchoredPosition=new Vector2(246+(_target%3)*281-720,405-319-(_target/3)*231);
                eyeBorder.gameObject.SetActive(_eye);
                eyeState.text=_eye?"已开启":"未开启";
                eyeState.color=_eye?Gold:Cream;
                int cost=(_target<0?0:SelectedRules.TargetCost)+(_eye?SelectedRules.SeeThroughCost:0);
                summary.text=_target<0?(_eye?"看破":"不施术"):Targets[_target]+(_eye?" + 看破":"");
                spent.text=cost.ToString();
                balance.text=(StartingPoints-cost).ToString();
            }
            for(int i=0;i<Targets.Length;i++)
            {
                int k=i;
                Tap("ClubTarget"+i,246+(i%3)*281,319+(i/3)*231,264,210,()=>{
                    _target=_target==k?-1:k;
                    Refresh();
                });
            }
            Tap("ClubEye",1145,310,360,192,()=>{_eye=!_eye;Refresh();});
            Refresh();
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
                if(_modal!=null) Close(); else if(_screen=="Home")Settings(); else if(_screen=="Deal" && _next==null) Room();
                else if(_screen!="Deal")Home();
            }
            if(_choice==null || _screen!="Deal")return;
            if(_timer!=null)_timer.text="超时自动跳过   "+((_choice.RemainingMilliseconds+999)/1000).ToString().PadLeft(2)+" 秒";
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
            Close();
            if(_next!=null){Destroy(gameObject);_next();return;}
            // Resolve once for the whole match, after the player commits the opening.
            for(int seat=1;seat<Seats.Length;seat++)
            {
                int id=_opponents[seat-1];
                Seats[seat]=id==RandomRole ? UnityEngine.Random.Range(0,Characters.Length) : id;
            }
            Label("正在入座…",720,680,450,39,22);
            _activeLength=SelectedLength;
            _start!(new SeatCharacters(Array.ConvertAll(Seats, id => Characters[id])),_activeLength,choice);
        }
        public void Fail(string message)
        {
            _busy=false;Home();
            Box(396,730,565,57,Ink);
            Label(message,396,730,558,55,18);
        }
    }
}
