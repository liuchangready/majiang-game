#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using Mahjong.Unity.UI;
using Mahjong.Unity.UI.Prototype;
using Object = UnityEngine.Object;

namespace Mahjong.Unity.Spectator
{
    // Decorative ring behind the winning portrait. One mesh, no pointer targets.
    internal sealed class ClubHalo : MaskableGraphic
    {
        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            float radius = rectTransform.rect.width / 2;
            Vector2 Point(int i, float r) => new Vector2(Mathf.Sin(i * Mathf.PI / 180), Mathf.Cos(i * Mathf.PI / 180)) * r;
            void Band(int i, float a, float b, int step)
            {
                int k = mesh.currentVertCount;
                foreach (var v in new[] {Point(i,a),Point(i,b),Point(i+step,b),Point(i+step,a)})
                    mesh.AddVert(v,color,Vector2.zero);
                mesh.AddTriangle(k,k+1,k+2); mesh.AddTriangle(k,k+2,k+3);
            }
            for (int i = 0; i < 360; i+=2)
            {
                Band(i,radius-1,radius,2);
                if (i%60<54) Band(i,radius-25,radius-23,2);
                if (i%6==0) Band(i,radius-(i%30==0?21:11),radius-5,1);
            }
        }
    }

    internal sealed class ClubSettlementView : IDisposable
    {
        static readonly Color Gold = C(255,215,136), Ivory = C(255,241,209), Red = C(255,150,132),
            Jade = C(136,232,215), Ink = C(4,15,30), Line = C(203,165,94,150);
        static readonly string[] Names = { "章鱼","蜗牛","臭鼬","猫头鹰" };
        static readonly string[] Portraits = { "", "SnailPortrait","SkunkPortrait","OwlPortrait" };
        static Color C(byte r,byte g,byte b,byte a=255) => new Color32(r,g,b,a);
        static string N(long n) => n.ToString("N0",CultureInfo.InvariantCulture);
        static string Delta(long? n) => n.HasValue ? (n > 0 ? "+" : "") + N(n.Value) : "—";
        static float Step(float t,float a,float length) => Mathf.Clamp01((t-a)/length);
        static float Ease(float t,float a,float length) => 1-Mathf.Pow(1-Step(t,a,length),3);
        static float Smooth(float t,float a,float length) => Mathf.SmoothStep(0,1,Step(t,a,length));

        readonly ClubSettlementData data;
        readonly List<Action<float>> tracks = new List<Action<float>>();
        readonly List<Texture2D> owned = new List<Texture2D>();
        readonly Font font, digits;
        readonly Canvas canvas;
        readonly RectTransform stage;
        readonly V3TableGraphic board;
        readonly Texture2D background, octopus;
        readonly Action next, back;
        readonly Action<float> resetClock;
        readonly bool animate;
        RectTransform page = null!;
        CanvasGroup panel = null!, scenery = null!, actions = null!;
        Button confirm = null!;
        Text status = null!;
        double started;
        float duration, lastTime = -1;
        bool ranking, peek, stopped;
        string buttonTitle = "";
        public bool Peeking => peek;
        public bool HasRanks => data.Finished && data.Ranks.Length == 4 && data.Finals.Length == 4;
        public float ReadingDelay => animate && !data.Fast ? Lead+data.Duration : 0;
        public string RoundId => data.Round.RoundId;

        public ClubSettlementView(ClubSettlementData model, Action continueGame, Action menu, Action<float> reset)
        {
            data = model; next=continueGame; back=menu; resetClock=reset;
            animate = LocalLiteRunContext.MotionMode == V3MotionMode.Normal;
            var go = new GameObject("ClubSettlement",typeof(RectTransform),typeof(Canvas),typeof(CanvasScaler),typeof(GraphicRaycaster));
            canvas = go.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 510;
            var scale = go.GetComponent<CanvasScaler>();
            scale.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scale.referenceResolution = new Vector2(1600,900);
            scale.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
            try
            {
                font = Font.CreateDynamicFontFromOSFont(new[]{"KaiTi","Microsoft YaHei","SimHei","Arial"},34);
                digits = Font.CreateDynamicFontFromOSFont(new[]{"Georgia","Times New Roman","Arial"},36);
                var root=(RectTransform)go.transform;
                var baseFill=go.AddComponent<Image>();
                baseFill.color=Ink;
                stage=Node(root,"Stage",0,0,1600,900,true);
                background = LoadArt("Settlement");
                octopus = LoadArt("Octopus");
                Box(stage,800,450,1600,900,C(18,44,79));
                var theme=V3TableThemeLoader.Load();
                if(theme.FeltSprite!=null)
                    Graphic<Image>(stage,"Felt",800,450,1600,900).sprite=theme.FeltSprite;
                board=Graphic<V3TableGraphic>(stage,"LastBoard",800,450,1600,900);
                board.Model=data.Board;
                board.Init(theme.FaceSprites);
                SetUpShowdown();
                Build(false);
            }
            catch { Dispose(); throw; }
        }

        Texture2D LoadArt(string key)
        {
            var asset = Resources.Load<TextAsset>("Club/"+key+".png");
            if (asset == null) throw new InvalidOperationException("Missing club artwork: "+key);
            var tex=new Texture2D(2,2,TextureFormat.RGBA32,false);
            owned.Add(tex);
            tex.LoadImage(asset.bytes,true);
            tex.wrapMode=TextureWrapMode.Clamp;
            return tex;
        }

        public void Dispose()
        {
            if (canvas != null) { canvas.gameObject.SetActive(false); Object.Destroy(canvas.gameObject); }
            foreach (var tex in owned) Object.Destroy(tex);
            if (font != null) Object.Destroy(font);
            if (digits != null) Object.Destroy(digits);
            tracks.Clear();
        }

        static RectTransform Node(Transform parent,string name,float x,float y,float w,float h,bool center=false)
        {
            var rt=new GameObject(name,typeof(RectTransform)).GetComponent<RectTransform>();
            rt.SetParent(parent,false);
            rt.anchorMin=rt.anchorMax=center ? Vector2.one*.5f : Vector2.up;
            rt.anchoredPosition=new Vector2(x,-y);
            rt.sizeDelta=new Vector2(w,h);
            return rt;
        }
        static T Graphic<T>(Transform parent,string name,float x,float y,float w,float h) where T:Graphic
        {
            var g=Node(parent,name,x,y,w,h).gameObject.AddComponent<T>();
            g.raycastTarget=false;
            return g;
        }
        static Image Box(Transform p,float x,float y,float w,float h,Color c)
        {
            var g=Graphic<Image>(p,"Fill",x,y,w,h);
            g.color=c;
            return g;
        }
        static RawImage Picture(Transform p,Texture tex,float x,float y,float w,float h)
        {
            var g=Graphic<RawImage>(p,"Art",x,y,w,h);
            g.texture=tex;
            return g;
        }
        Text Label(Transform p,string value,float x,float y,float w,int size,Color c,
            TextAnchor align=TextAnchor.MiddleCenter,bool number=false)
        {
            var label=Graphic<Text>(p,"Caption",x,y,w,size*1.6f);
            label.font=number?digits:font;
            label.fontStyle=number||size>=30?FontStyle.Bold:FontStyle.Normal;
            label.alignment=align;
            label.resizeTextForBestFit=true;
            label.resizeTextMinSize=Math.Min(14,size);
            label.resizeTextMaxSize=size;
            label.fontSize=size;
            label.color=c;
            label.text=value;
            return label;
        }
        static void Stroke(Transform p,float x,float y,float w,float h,Color c,float thickness=1)
        {
            Box(p,x,y-h/2,w,thickness,c); Box(p,x,y+h/2,w,thickness,c);
            Box(p,x-w/2,y,thickness,h,c); Box(p,x+w/2,y,thickness,h,c);
        }
        void Rise(RectTransform rt,float at,float distance=32,float length=.34f)
        {
            var group=rt.gameObject.AddComponent<CanvasGroup>();
            var pos=rt.anchoredPosition;
            tracks.Add(t=>{
                float k=Ease(t,at,length);
                group.alpha=k;
                rt.anchoredPosition=pos-Vector2.up*((1-k)*distance);
            });
        }
        void Portrait(Transform parent,int seat,float x,float y,float size)
        {
            int index=data.Characters[seat];
            var tex=index==0?octopus:Resources.Load<Texture2D>(Portraits[index]);
            if(tex==null)return;
            float s=size/Mathf.Max(tex.width,tex.height);
            Picture(parent,tex,x,y,tex.width*s,tex.height*s);
        }
        void Wind(Transform p,int seat,float x,float y,int size)
        {
            Box(p,x,y,size,size,C(140,39,25));
            Stroke(p,x,y,size,size,Gold,2);
            Label(p,data.Wind(seat),x,y,size,size-7,Ivory);
        }
        readonly List<(CanvasGroup tag,float start)> markers=new List<(CanvasGroup,float)>();
        float Lead => data.Showdown.Duration;
        void SetUpShowdown()
        {
            var state=data.Showdown;
            if(state.Count==0)
            {
                Label(stage,data.Heading,800,395,260,37,Ivory);
                Label(stage,"余 "+data.Board.Remaining,800,445,240,29,Jade);
                return;
            }
            board.Showdown=state;
            string title=state.Winner<0?"荒牌流局":data.Round.Kind==WinKind.Tsumo?"自摸":"荣和";
            Label(stage,data.Heading,800,343,226,23,Ivory);
            Label(stage,title,800,390,242,42,state.Winner<0?Ivory:Gold);
            Label(stage,state.Winner<0?state.Count+" 家听牌":data.Wind(data.Round.WinnerSeat)+"家和牌",800,460,195,22,Jade);
            for(int s=0;s<4;s++)
            {
                if(state.Hands[s]==null)continue;
                int seat=(data.Viewer-s+4)%4;
                float x=s switch {1=>244,2=>1274,3=>1400,_=>790};
                float y=s switch {1=>44,2=>84,3=>207,_=>725};
                var tag=Node(stage,"Reveal"+s,x,y,178,46);
                var tint=s==state.Winner?Gold:Jade;
                Box(tag,89,23,145,42,C(4,18,31,216));
                foreach(int side in new[]{-1,1})
                {
                    Box(tag,89+side*90,23,29,1,tint);
                    Box(tag,89+side*72,23,6,6,tint).rectTransform.localRotation=Quaternion.Euler(0,0,45);
                }
                Wind(tag,seat,39,23,30);
                Label(tag,s==state.Winner?title:"听牌",108,23,96,35,tint);
                markers.Add((tag.gameObject.AddComponent<CanvasGroup>(),state.Starts[s]+.58f));
            }
        }
        void Build(bool showRanks)
        {
            if (page!=null) { page.gameObject.SetActive(false); Object.Destroy(page.gameObject); }
            ranking=showRanks;
            hasFocusRequest=true;
            peek=false;
            tracks.Clear();
            duration=ranking?3.2f:Lead+data.Duration;
            page=Node(stage,"Result",800,450,1600,900);
            panel=page.gameObject.AddComponent<CanvasGroup>();
            var backdrop=Node(page,"Scenery",800,450,1600,900);
            scenery=backdrop.gameObject.AddComponent<CanvasGroup>();
            var shade=Box(backdrop,800,450,1600,900,Ink);
            shade.raycastTarget=true;
            Picture(backdrop,background,800,450,1600,900);
            Box(backdrop,800,450,1600,900,ranking?C(19,13,25,221):C(2,16,31,224));
            Box(backdrop,800,760,1600,280,C(4,12,24,222));

            if(!ranking && data.Round.Kind!=WinKind.Draw)
                Box(backdrop,1050,353,970,524,C(3,18,33,197));
            Stroke(backdrop,800,450,1556,856,Line);
            foreach(int x in new[]{22,1578})
                foreach(int y in new[]{22,878})
                {
                    Box(backdrop,x+(x<800?43:-43),y,87,3,Gold);
                    Box(backdrop,x,y+(y<450?31:-31),3,63,Gold);
                    Box(backdrop,x+(x<800?17:-17),y+(y<450?17:-17),8,8,Gold).rectTransform.localRotation=Quaternion.Euler(0,0,45);
                }
            Box(backdrop,800,88,1480,1,Line);
            Label(backdrop,ranking?"整场结算":"本局结算",205,56,268,25,Gold,TextAnchor.MiddleLeft);
            Label(backdrop,ranking?"终局排名":data.Heading,800,56,580,38,Ivory);
            foreach(int x in new[]{682,918}) Box(backdrop,x,56,11,11,Gold).rectTransform.localRotation=Quaternion.Euler(0,0,45);
            Label(backdrop,ranking?"对局结束":data.Counters,1304,56,435,23,Ivory,TextAnchor.MiddleRight);
            if(ranking) Rankings();
            else if(data.Round.Kind==WinKind.Draw) Draw();
            else Win();
            Footer();
            started=Time.realtimeSinceStartupAsDouble;
            lastTime=-1;
            stopped=!animate;
            Paint(stopped ? duration : 0);
        }

        void Hero(int seat)
        {
            float x=ranking?418:315, size=ranking?694:560;
            var ring=Graphic<ClubHalo>(page,"GoldRing",x,ranking?425:363,size+22,size+22);
            ring.color=Line;
            var portrait=Node(page,"Winner",x,ranking?430:357,size,size);
            Portrait(portrait,seat,size/2,size/2,size);
            var alpha=portrait.gameObject.AddComponent<CanvasGroup>();
            var pos=portrait.anchoredPosition;
            tracks.Add(t=>{
                float k=Ease(t,.475f,.695f);
                alpha.alpha=k;
                portrait.anchoredPosition=pos-Vector2.right*(158*(1-k));
                ring.rectTransform.localRotation=Quaternion.Euler(0,0,35*(1-Ease(t,.5f,1.93f)));
                ring.color=Color.Lerp(Color.clear,Line,k);
            });
            var tag=Node(page,"WinnerName",x,ranking?639:571,360,80);
            Box(tag,180,40,360,80,C(4,11,21,209));
            Box(tag,180,80,360,2,Line);
            if(!ranking) Wind(tag,seat,62,40,46);
            Label(tag,ranking?"第一位":Names[data.Characters[seat]],ranking?180:202,40,245,ranking?65:52,ranking?Gold:Ivory);
            Rise(tag,ranking?1.42f:.91f);
        }

        void Win()
        {
            var r=data.Round;
            int winner=r.WinnerSeat;
            bool ron=r.Kind!=WinKind.Tsumo;
            Hero(winner);
            var art=V3ShoutArt.For(ron?V3DeclarationEffect.Ron:V3DeclarationEffect.Tsumo);
            if(art.Texture!=null)
            {
                var shout=Picture(page,art.Texture,759,202,314,314/art.Aspect);
                shout.uvRect=art.UV;
                tracks.Add(t=>{
                    float k=Smooth(t,.468f,.582f);
                    shout.color=new Color(1,1,1,Step(t,.06f,.09f));
                    shout.rectTransform.anchoredPosition=Vector2.Lerp(new Vector2(800,-445),new Vector2(759,-202),k);
                    shout.rectTransform.localScale=Vector3.one*Mathf.Lerp(2.04f+1.75f*(1-Ease(t,.09f,.173f)),1,k);
                    shout.rectTransform.localRotation=Quaternion.Euler(0,0,6*(1-k));
                });
            }
            else Label(page,r.SummaryText,748,205,284,64,Gold);
            float lag=data.Lag;
            var total=Node(page,"Total",1213,196,560,130);
            var points=Label(total,"",290,65,433,100,Gold,TextAnchor.MiddleRight,true);
            Label(total,"点",539,89,47,40,Gold);
            Rise(total,1.27f+lag);
            tracks.Add(t=>{
                float k=Ease(t,1.29f+lag,.79f);
                points.text=N(k>=1?r.Score:(long)Math.Round(r.Score*k/100.0)*100);
            });
            string limit = data.Cap switch
            {
                "YAKUMAN" => "役满", "KAZOE_YAKUMAN" => "累计役满", "SANBAIMAN" => "三倍满",
                "BAIMAN" => "倍满", "HANEMAN" => "跳满", "MANGAN" => "满贯", _ => ""
            };
            if(limit!="")
            {
                var seal=Node(total,"Seal",60,65,58,112);
                Box(seal,29,56,58,112,C(151,36,23)); Stroke(seal,29,56,58,112,Gold,2);
                for(int j=0;j<limit.Length;j++)
                    Label(seal,limit[j].ToString(),29,10+(j+.5f)*92/limit.Length,50,limit.Length>3?22:30,Ivory);
                seal.localRotation=Quaternion.Euler(0,0,7);
                var sealAlpha=seal.gameObject.AddComponent<CanvasGroup>();
                tracks.Add(t=>{
                    float k=Ease(t,1.96f+lag,.24f);
                    seal.localScale=Vector3.one*(2.8f-1.8f*k); sealAlpha.alpha=k;
                });
            }
            string pay=ron && r.LoserSeat is >=0 and <4 ? data.Wind(r.LoserSeat)+"家放铳" : "自摸";
            if(!ron && r.Payments.Count==3 && r.Payments[0].Amount==r.Payments[1].Amount &&
                r.Payments[0].Amount==r.Payments[2].Amount) pay="每家支付 "+N(r.Payments[0].Amount)+" 点";
            if(r.Kind==WinKind.ChankanRon)pay="抢杠  "+pay;
            string stats = data.Cap=="YAKUMAN" ? "役满" : $"{data.Han} 番   {r.Fu} 符";
            var detail=Label(page,$"{stats}   ｜   {pay}",1100,288,776,27,Ivory,TextAnchor.MiddleRight);
            Rise(detail.rectTransform,1.39f+lag);
            Hand();
            Yaku();
            for(int i=0;i<4;i++) Seat(i);
            // A soft sweep through the background while the score lands.
            for(int i=0;i<34;i++)
            {
                int j=i;
                var spark=Box(page,0,0,3+j%3,3+j%3,Gold);
                tracks.Add(t=>{
                    float k=Step(t,.34f+j*311%1450*.001f,1.65f);
                    spark.color=new Color(1,.84f,.46f,.78f*Mathf.Sin(k*Mathf.PI));
                    spark.rectTransform.anchoredPosition=new Vector2(47+j*727%1490+((j%2)*2-1)*k*49,-188-j*147%504+k*166);
                    spark.rectTransform.localRotation=Quaternion.Euler(0,0,45+k*231);
                });
            }
        }

        void Hand()
        {
            float width=0;
            foreach(var tile in data.Tiles) width+=(tile.called?80:60)+(tile.gap?17:0);
            float s=Mathf.Min(1,880/Mathf.Max(1,width)), x=1060-width*s/2;
            for(int j=0;j<data.Tiles.Count;j++)
            {
                var tile=data.Tiles[j];
                float w=(tile.called?76:56)*s, h=(tile.called?56:76)*s;
                if(tile.gap)x+=17*s;
                var card=Node(page,tile.win?"WinningTile":"Tile",x+w/2,413-h/2,w,h);
                x+=w+4*s;
                Box(card,w/2,h/2+6,w,h,C(148,95,46));
                Box(card,w/2,h/2,w,h,tile.face<0?C(215,144,51):C(255,249,231));
                Stroke(card,w/2,h/2,w,h,tile.win?Gold:C(228,209,168),tile.win?5:1);
                if(tile.face>=0)
                {
                    var art=Picture(card,board.mainTexture,w/2,h/2,48*s,64*s);
                    art.uvRect=V3FaceSheet.UV(tile.face,0);
                    if(tile.called)art.rectTransform.localRotation=Quaternion.Euler(0,0,90);
                }
                else Stroke(card,w/2,h/2,w-8,h-8,Gold);
                var pos=card.anchoredPosition;
                var alpha=card.gameObject.AddComponent<CanvasGroup>();
                float at=tile.win?1.48f:.775f+.039f*j;
                tracks.Add(t=>{
                    float k=Ease(t,at,tile.win?.42f:.39f);
                    alpha.alpha=Step(t,at,.21f);
                    card.anchoredPosition=pos+new Vector2(tile.win?45:32,tile.win?82:-58)*(1-k);
                    card.localRotation=Quaternion.Euler(0,0,(tile.win?-12:7)*(1-k));
                    card.localScale=Vector3.one*Mathf.Lerp(tile.win?1.35f:.88f,1,k);
                });
            }
        }

        void Yaku()
        {
            int count=data.Lines.Count;
            int cols=count==1?1:count<=6?2:count<=12?3:4;
            int rows=Mathf.Max(1,(count+cols-1)/cols);
            float columnGap=cols<=2?54:22;
            float step=(860f-columnGap*(cols-1))/cols,height=122f/rows;
            int size=count==1?39:count<=4?26:Mathf.Min(22,(int)height-2);
            foreach(float y in new[]{458f,598f}) Rise(Box(page,1059,y,860,1,Line).rectTransform,1.45f,0);
            for(int j=0;j<count;j++)
            {
                var item=data.Lines[j];
                float x=630+(step+columnGap)*(j%cols)+6, y=467+height*(j/cols+.5f);
                float at=data.LineStart(j);
                var name=Label(page,item.name,x+step*.31f,y,step*.62f,size,Ivory,TextAnchor.MiddleLeft);
                name.name="YakuName";
                var home=name.rectTransform.anchoredPosition;
                var points=Label(page,item.han==0?"役满":item.han+" 番",x+step-60,y,90,size,Gold,TextAnchor.MiddleRight);
                points.name="YakuHan";
                float from=x+Mathf.Min(step*.62f,item.name.Length*size+16);
                float length=Mathf.Max(8,x+step-103-from);
                var dash=Box(page,from,y+2,0,2,Line);
                var glint=Box(page,from,y+2,7,7,Gold);
                glint.rectTransform.localRotation=Quaternion.Euler(0,0,45);
                var trail=Box(page,from,y+2,40,2,Gold);
                tracks.Add(t=>{
                    float f=Step(t,at,.515f),d=(1-f)*(1-f),arc=Mathf.Sin(f*Mathf.PI);
                    name.rectTransform.anchoredPosition=home+new Vector2((count==1?182:126)*d-7*arc,8*arc-31*d);
                    name.rectTransform.localScale=Vector3.one*(1+.21f*arc-.12f*d);
                    var c=Color.Lerp(Ivory,Gold,arc); c.a=Smooth(t,at,.185f); name.color=c;
                    float k=Smooth(t,at+.275f,.295f);
                    dash.rectTransform.sizeDelta=new Vector2(length*k,2);
                    dash.rectTransform.anchoredPosition=new Vector2(from+length*k*.5f,-y-2);
                    glint.rectTransform.anchoredPosition=new Vector2(from+length*k,-y-2);
                    trail.rectTransform.anchoredPosition=glint.rectTransform.anchoredPosition-Vector2.right*20;
                    c=Gold; c.a=Mathf.Sin(k*Mathf.PI); glint.color=c;
                    c.a*=.65f; trail.color=c;
                    float land=Step(t,at+.475f,.28f);
                    c=Gold; c.a=Smooth(t,at+.475f,.125f); points.color=c;
                    points.rectTransform.localScale=Vector3.one*(1+.32f*Mathf.Sin(land*Mathf.PI)*(1-land));
                    points.rectTransform.anchoredPosition=new Vector2(x+step-60,-y+12*(1-Ease(land,0,1)));
                });
            }
        }

        void Draw()
        {
            var title=Label(page,"流 局",800,164,820,82,C(213,242,255));
            Rise(title.rectTransform,.19f,-36,.6f);
            string reason=data.Round.DrawReason switch
            {
                "FOUR_KANS"=>"四杠散了", "FOUR_RIIICHI"=>"四家立直",
                "NINE_TERMINALS"=>"九种九牌", _=>data.Round.DrawReasonText
            };
            if(reason=="荒牌流局")
            {
                bool repeated=false;
                foreach(int seat in data.Round.TenpaiSeats) if(seat==data.Dealer)repeated=true;
                reason+="   ·   "+data.Round.TenpaiSeats.Count+" 家听牌";
                if(!data.Finished && data.Dealer>=0) reason+=repeated?"   ·   庄家连庄":"   ·   庄家轮换";
            }
            var sub=Label(page,reason,800,242,1100,27,Ivory);
            Rise(sub.rectTransform,.66f);
            for(int i=0;i<4;i++) Seat(i);
        }

        void Seat(int i)
        {
            int seat=(data.Viewer+i)%4;
            bool draw=data.Round.Kind==WinKind.Draw;
            bool won=seat==data.Round.WinnerSeat;
            bool ready=false;
            foreach(int v in data.Round.TenpaiSeats) if(v==seat)ready=true;
            int w=draw?322:356,h=draw?424:118;
            var p=Node(page,"Seat"+seat,draw?275+i*350:248+i*368,draw?516:693,w,h);
            var color=won ? C(75,51,26,239):draw&&ready ? C(11,68,70,224):C(13,33,53,244);
            Box(p,w/2,h/2,w,h,color);
            foreach(int y in new[]{0,h})Box(p,w/2,y,w,2,won?Gold:draw&&ready?Jade:Line);
            Portrait(p,seat,draw?161:57,draw?139:58,draw?266:110);
            if(draw) Box(p,161,240,320,48,C(4,18,27,226));
            Wind(p,seat,draw?95:130,draw?240:33,29);
            Label(p,Names[data.Characters[seat]],draw?174:203,draw?240:33,104,draw?30:25,Ivory);
            if(seat==data.Viewer)Label(p,"本家",draw?272:284,draw?240:33,50,18,Jade);
            if(!draw && seat==data.Round.LoserSeat)Label(p,"放铳",330,33,46,18,Red);
            if(draw && (data.Round.TenpaiSeats.Count>0 || data.Round.DrawReasonText=="荒牌流局"))
                Rise(Label(p,ready?"听牌":"未听",161,298,280,40,ready?Jade:C(173,187,203)).rectTransform,1.33f+i*.125f);
            var sum=Label(p,"—",draw?94:175,draw?373:82,draw?162:132,draw?37:30,Ivory,TextAnchor.MiddleCenter,true);
            long? value=data.Scores[seat], delta=data.Deltas[seat];
            var change=Label(p,Delta(delta),draw?246:295,draw?373:82,draw?132:110,draw?28:23,
                delta<0?Red:delta>0?Gold:C(170,184,198),TextAnchor.MiddleCenter,true);
            Rise(p,draw?.71f+i*.137f:1.92f+data.Lag+i*.074f,draw?57:30);
            Rise(change.rectTransform,2.18f+data.Lag+i*.048f,12,.26f);
            if(value.HasValue)tracks.Add(t=>{
                float k=Smooth(t,2.26f+data.Lag,.66f);
                sum.text=N(value.Value-(long)Math.Round((delta??0)*(1-k)));
            });
        }

        void Rankings()
        {
            Hero(data.Ranks[0]);
            for(int i=0;i<4;i++)
            {
                int seat=data.Ranks[i];
                var p=Node(page,"Rank"+(i+1),1137,203+i*147,684,125);
                Box(p,342,62,684,125,i==0?C(109,68,36,188):C(30,27,44,204));
                Box(p,342,124,684,1,i==0?Gold:Line);
                Label(p,(i+1).ToString(),52,62,78,62,i==0?Gold:Ivory,TextAnchor.MiddleCenter,true);
                Portrait(p,seat,145,62,110);
                Label(p,Names[data.Characters[seat]],302,62,174,36,Ivory,TextAnchor.MiddleLeft);
                if(seat==data.Viewer) Label(p,"本家",404,63,75,22,Jade);
                Label(p,N(data.Finals[seat]),548,45,219,44,Gold,TextAnchor.MiddleRight,true);
                // The local club format starts each seat at 25,000.
                long change=data.Finals[seat]-25_000;
                Label(p,Delta(change),548,92,219,24,change>=0?Gold:Red,TextAnchor.MiddleRight,true);
                Rise(p,.55f+(3-i)*.256f);
            }
        }
        Button ActionButton(Transform parent,string name,float x,float y,float w,string label,Action click,bool primary=false)
        {
            var image=Box(parent,x,y,w,65,primary?C(231,182,101):Color.clear);
            image.name=name;
            image.raycastTarget=true;
            var button=image.gameObject.AddComponent<Button>();
            button.targetGraphic=image;
            image.gameObject.AddComponent<UiPointerLifecycleTrigger>();
            if(primary) Stroke(parent,x,y,w-8,57,Gold,2);
            Label(image.transform,label,w/2,32,w-8,primary?29:25,primary?C(55,30,12):Gold);
            button.onClick.AddListener(()=>{
                if(button.isActiveAndEnabled && UiInputLifecycle.Instance.ConsumeClickOrSubmit(button.gameObject)) click();
            });
            return button;
        }
        void Footer()
        {
            var row=Node(page,"Actions",800,807,1460,78);
            if(!ranking && (!data.Finished || HasRanks)) ActionButton(row,"Back",92,39,183,"返回大厅",back);
            ActionButton(row,"Replay",ranking || data.Finished && !HasRanks?92:344,39,190,"重看结算",()=>{Build(ranking);resetClock(ReadingDelay);});
            if(ranking) ActionButton(row,"Round",720,39,206,"查看本局",()=>Build(false));
            else if(data.Board.HasBoardData)
            {
                var hold=ActionButton(row,"HoldBoard",720,39,206,"按住看牌桌",()=>SetPeek(false));
                var trigger=hold.gameObject.AddComponent<EventTrigger>();
                void On(EventTriggerType id,bool down)
                {
                    var entry=new EventTrigger.Entry {eventID=id};
                    entry.callback.AddListener(_=>SetPeek(down));
                    trigger.triggers.Add(entry);
                }
                On(EventTriggerType.PointerDown,true);
                On(EventTriggerType.PointerUp,false);
            }
            buttonTitle=ranking || data.Finished && !HasRanks?"返回大厅":data.Finished?"查看排名":"下一局";
            confirm=ActionButton(row,"Confirm",1332,39,253,buttonTitle,()=>{
                if(data.Finished)
                {
                    if(!ranking && HasRanks) Build(true);
                    else back();
                }
                else next();
            },true);
            status=Label(row,"",1056,39,282,20,Ivory);
            Rise(row,ranking?1.86f:2.65f+data.Lag,24,.4f);
            actions=row.GetComponent<CanvasGroup>();
            // The transparent skip target only covers the presentation, never the action row.
            var skip=Box(page,800,384,1600,768,Color.clear);
            skip.name="Skip";
            skip.raycastTarget=true;
            var skipButton=skip.gameObject.AddComponent<Button>();
            skip.gameObject.AddComponent<UiPointerLifecycleTrigger>();
            skipButton.targetGraphic=skip;
            skipButton.navigation=new Navigation {mode=Navigation.Mode.None};
            skipButton.onClick.AddListener(()=>{
                if(UiInputLifecycle.Instance.ConsumeClickOrSubmit(skip.gameObject) && !stopped && lastTime<duration)
                {
                    stopped=true;
                    Paint(duration);
                    resetClock(0);
                }
            });
        }

        void SetPeek(bool value)
        {
            peek=value;
            panel.alpha=value?0:1;
        }

        void Paint(float seconds)
        {
            float t=Mathf.Min(duration,seconds);
            if(lastTime==t)return;
            lastTime=t;
            if(Lead>0)
            {
                float tableTime=ranking ? Lead : Mathf.Min(t,Lead);
                board.ShowAt(tableTime);
                foreach(var marker in markers) marker.tag.alpha=Smooth(tableTime,marker.start,.3f);
                if(!ranking)t=Mathf.Max(0,t-Lead);
            }
            if(data.Fast && !ranking)t=t/duration*3.2f;
            scenery.alpha=Smooth(t,.37f,.53f);
            actions.interactable=actions.blocksRaycasts=t>=(ranking?1.86f:2.65f+data.Lag);
            foreach(var track in tracks)track(t);
        }

        public void Tick(double now,double deadline,bool canAdvance,string? error)
        {
            if(peek && !Application.isFocused)SetPeek(false);
            if(!stopped)Paint((float)(now-started));
            if(hasFocusRequest && actions.interactable)
            {
                hasFocusRequest=false;
                if(EventSystem.current!=null)EventSystem.current.SetSelectedGameObject(confirm.gameObject);
            }
            confirm.interactable=canAdvance || data.Finished;
            status.text=error ?? (double.IsInfinity(deadline) || data.Finished ? "" :
                Math.Max(0,Math.Ceiling(deadline-now)).ToString("0")+" 秒后自动继续");
        }

        bool hasFocusRequest=true;
    }
}
