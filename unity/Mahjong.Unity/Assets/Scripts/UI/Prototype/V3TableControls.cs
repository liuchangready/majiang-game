#nullable enable
using System;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Mahjong.Unity.UI.Prototype
{
    public sealed class V3TableControls : MonoBehaviour
    {
        private V3TableGraphic table=null!;
        private V3TablePreview M=>table.Model;
        private Font? font;
        private RectTransform drawer=null!,tiles=null!,compass=null!;
        private Text tileTab=null!,compassTab=null!,round=null!,remaining=null!,deposits=null!,repeats=null!;
        private Text projection=null!,title=null!,action=null!,cancel=null!,prompt=null!,status=null!,tune=null!;
        private readonly Text[] badges=new Text[4], winds=new Text[4], fields=new Text[17];
        private Slider meld=null!,river=null!;
        private bool right,adjust;
        private static readonly Color Ink=new Color32(13,32,55,255);
        private static readonly Color Blue=new Color32(38,70,104,250);
        private static readonly Color Jade=new Color32(19,110,103,255);
        private static readonly Color Gold=new Color32(255,221,148,255);
        private static readonly string[][] Names={
            new[]{"象牙白","青瓷","墨金"},new[]{"暖灰","竹青","黄铜"},new[]{"琥珀","松绿","靛蓝"}
        };
        private string SavePath=>Path.Combine(Application.persistentDataPath,"v3-tile-preview.json");

        private static RectTransform Node(string name,Transform parent,float x,float y,float w,float h)
        {
            var t=(RectTransform)new GameObject(name,typeof(RectTransform)).transform;
            t.SetParent(parent,false);
            t.anchorMin=t.anchorMax=t.pivot=new Vector2(0,1);
            t.sizeDelta=new Vector2(w,h); t.anchoredPosition=new Vector2(x,-y);
            return t;
        }
        private static Image Block(Transform parent,float x,float y,float w,float h,Color c,bool hit=false)
        {
            var image=Node("Plate",parent,x,y,w,h).gameObject.AddComponent<Image>();
            image.raycastTarget=hit; image.color=c;
            return image;
        }
        private Text Label(Transform parent,string content,float x,float y,float w,float h,int size,Color? color=null)
        {
            var text=Node(content,parent,x,y,w,h).gameObject.AddComponent<Text>();
            text.font=font; text.text=content; text.color=color??Color.white; text.fontSize=size;
            text.alignment=TextAnchor.MiddleCenter; text.raycastTarget=false;
            text.horizontalOverflow=HorizontalWrapMode.Overflow; text.verticalOverflow=VerticalWrapMode.Overflow;
            return text;
        }
        private Text ButtonAt(Transform parent,string content,float x,float y,float w,Action run,bool main=false,float h=34)
        {
            var bg=Block(parent,x,y,w,h,main?Jade:Blue,true);
            var b=bg.gameObject.AddComponent<Button>();
            b.targetGraphic=bg;
            b.navigation=new Navigation {mode=Navigation.Mode.None};
            b.onClick.AddListener(()=>{run();Refresh();});
            return Label(bg.transform,content,0,0,w,h,16);
        }
        private Slider Depth(string label,int index,float y,int max,Action<int> setter)
        {
            fields[index]=Label(tiles,label,6,y,140,30,15,Gold);
            var root=Node(label,tiles,148,y,178,30);
            var slider=root.gameObject.AddComponent<Slider>();
            Block(root,0,0,178,30,Color.clear,true);
            Block(root,0,13,178,4,Blue);
            var handle=Node("Handle area",root,6,0,166,30);
            var knob=Block(handle,0,0,14,18,Gold,true);
            knob.rectTransform.pivot=Vector2.one*.5f;
            knob.rectTransform.anchoredPosition=Vector2.zero;
            knob.rectTransform.sizeDelta=new Vector2(14,-10);
            slider.handleRect=knob.rectTransform;slider.targetGraphic=knob;
            slider.minValue=20;slider.maxValue=max/5;slider.wholeNumbers=true;
            slider.onValueChanged.AddListener(v=>{setter((int)v*5);Refresh();});
            return slider;
        }
        private void Step(RectTransform page,int index,string caption,int y,Action<int> move)
        {
            Label(page,caption,10,y,80,31,15);
            fields[index]=Label(page,"Value",130,y,162,31,15,Gold);
            ButtonAt(page,"−",94,y,34,()=>move(-1),false,31);
            ButtonAt(page,"+",294,y,34,()=>move(1),false,31);
        }
        private static int Cycle(int n,int d,int size)=>(n+d+size)%size;
        private void Scene(V3Scene scene)
        {
            M.Reset(scene);adjust=false;
        }
        private Text CompassText(string name,int size,Color color,int seat=0)
        {
            var text=Label(transform,name,0,0,104,28,size,color);
            text.fontStyle=FontStyle.Bold;
            var t=text.rectTransform;
            t.pivot=new Vector2(.5f,.5f);
            t.localRotation=Quaternion.Euler(0,0,-90*seat);
            return text;
        }
        private void CompassLabels()
        {
            for(int s=0;s<4;s++)
                winds[s]=CompassText("Seat wind",19,Color.white,s);
            var cyan=new Color32(108,236,244,255);
            round=CompassText("Round",20,cyan);
            remaining=CompassText("Tiles left",16,cyan);
            deposits=CompassText("Riichi sticks",14,Color.white);
            repeats=CompassText("Honba",14,Color.white);
        }
        private void PositionCompassLabels()
        {
            void Place(Text label,Vector2 at) =>
                label.rectTransform.anchoredPosition=new Vector2(at.x*1280/1080,-at.y*720/600);
            for(int s=0;s<4;s++)Place(winds[s],table.WindPoint(s));
            Place(round,table.DialPoint(0,-16));
            Place(remaining,table.DialPoint(0,1));
            Place(deposits,table.DialPoint(-13,18));
            Place(repeats,table.DialPoint(34,18));
        }
        private void SwitchPage(bool showCompass)
        {
            tiles.gameObject.SetActive(!showCompass);
            compass.gameObject.SetActive(showCompass);
            tileTab.color=showCompass?Color.white:Gold;
            compassTab.color=showCompass?Gold:Color.white;
        }
        private void CompassDrawer()
        {
            Step(compass,8,"场局",53,d=>M.RoundIndex=Cycle(M.RoundIndex,d,16));
            Step(compass,9,"庄家",90,d=>M.OpeningDealer=Cycle(M.OpeningDealer,d,4));
            Step(compass,10,"余牌",127,d=>M.Remaining=Mathf.Clamp(M.Remaining+d,0,70));
            Step(compass,11,"本场",164,d=>M.Honba=Mathf.Clamp(M.Honba+d,0,99));
            Step(compass,12,"上局供托",201,d=>M.CarriedSticks=Mathf.Clamp(M.CarriedSticks+d,0,95));
            Label(compass,"四家分数    /    每次增减 100 点",10,246,322,30,16,Gold);
            for(int s=0;s<4;s++)
            {
                int k=s;
                Step(compass,13+k,V3TablePreview.Seats[k],282+37*k,d=>
                    M.StartScores[k]=Mathf.Clamp(M.StartScores[k]+100*d,-99000,999900));
            }
            Label(compass,"东家以红底标记，场局变化时轮庄",8,442,326,27,15);
            Label(compass,"立直扣 1000 点，棒数包含上局供托",8,470,326,27,15);
            Label(compass,"红点棒为供托，八点棒为本场",8,498,326,27,15);
            ButtonAt(compass,"东一局初始",12,550,154,()=>{M.CompassExample(false);adjust=false;});
            ButtonAt(compass,"南二局示例",175,550,153,()=>{M.CompassExample(true);adjust=false;},true);
            Label(compass,"局况仅用于当前预览",8,595,326,26,14,Gold);
        }
        private void Drawer()
        {
            drawer=Block(transform,12,61,342,640,Ink,true).rectTransform;
            Block(drawer,0,0,342,3,Gold);
            tileTab=ButtonAt(drawer,"牌组",12,9,74,()=>SwitchPage(false));
            compassTab=ButtonAt(drawer,"罗盘",91,9,74,()=>SwitchPage(true));
            ButtonAt(drawer,"换边",184,9,65,()=>{right=!right;drawer.anchoredPosition=new Vector2(right?926:12,-61);});
            ButtonAt(drawer,"收起",254,9,74,()=>drawer.gameObject.SetActive(false));
            tiles=Node("Tile controls",drawer,0,0,342,640);
            compass=Node("Compass controls",drawer,0,0,342,640);
            CompassDrawer();
            SwitchPage(false);
            Step(tiles,0,"场景",53,d=>Scene((V3Scene)Cycle((int)M.Scene,d,V3TablePreview.Scenes.Length)));
            Step(tiles,1,"座位",90,d=>{
                if(M.Scene==V3Scene.Choice2||M.Scene==V3Scene.Choice3)return;
                M.Seat=Cycle(M.Seat,d,4);
                Scene(M.Scene==V3Scene.Reference||M.Scene==V3Scene.ThreeMelds?V3Scene.Normal:M.Scene);
            });
            Step(tiles,2,"来牌",127,d=>{M.Source=Cycle(M.Source,d,3);Scene(M.Scene);});
            Step(tiles,3,"立直牌",164,d=>{M.MarkMode=Cycle(M.MarkMode,d,4);Scene(V3Scene.River);});
            Step(tiles,4,"第几张",201,d=>{M.MarkAt=Mathf.Clamp(M.MarkAt+d,1,V3TablePreview.MaxRiver);Scene(V3Scene.River);});
            Step(tiles,5,"留河数",238,d=>{M.SetRiverCount(M.Public[M.Seat].River.Count+d);adjust=false;});
            meld=Depth("副露",6,277,230,v=>M.Skin.meldDepth=v);
            river=Depth("牌河",7,312,220,v=>M.Skin.riverDepth=v);
            for(int j=0;j<3;j++)
            {
                int k=j;
                Label(tiles,new[]{"牌面","牌边","牌背"}[k],10,352+38*k,64,33,15);
                for(int t=0;t<3;t++)
                {
                    int option=t;
                    ButtonAt(tiles,Names[k][t],76+86*t,352+38*k,80,()=>{
                        if(k==0)M.Skin.face=option;
                        else if(k==1)M.Skin.edge=option;
                        else M.Skin.back=option;
                    });
                }
            }
            tune=ButtonAt(tiles,"布局",12,474,154,()=>adjust=!adjust,true);
            ButtonAt(tiles,"恢复默认",175,474,153,()=>{M.Skin=new V3Appearance();Scene(V3Scene.Reference);status.text="已还原外观和牌组位置";});
            ButtonAt(tiles,"保存   S",12,517,154,Save);
            ButtonAt(tiles,"读取   L",175,517,153,LoadLayout);
            status=Label(tiles,"拖动牌组定位，滚轮缩放",6,558,330,30,15,Gold);
            Label(tiles,"Tab 选牌    Esc 放回    C 截图",6,594,330,30,14);
        }
        private void Save()
        {
            try
            {
                File.WriteAllText(SavePath,JsonUtility.ToJson(M.Skin,true));
                status.text="已保存布局与外观";
                Debug.Log("[V3] Saved "+SavePath);
            }
            catch(Exception ex){status.text="保存失败";Debug.LogWarning(ex.Message);}
        }
        private void LoadLayout()
        {
            try
            {
                if(!File.Exists(SavePath)){status.text="尚无已保存的布局";return;}
                var next=JsonUtility.FromJson<V3Appearance>(File.ReadAllText(SavePath));
                if(next==null||!next.Valid())throw new InvalidDataException("Invalid V3 appearance");
                M.Skin=next;status.text="已载入布局与外观";
            }
            catch(Exception ex){status.text="读取失败，保留当前布局";Debug.LogWarning(ex.Message);}
        }
        public void Build(Sprite[] sprites,Font? source,string[] args)
        {
            font=source!=null?source:Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            var felt=Block(transform,0,0,1280,720,Color.white);
            felt.sprite=Resources.Load<Sprite>("Prototype/Table/mahjong-table-felt-inset");
            if(felt.sprite==null)felt.color=Blue;
            Block(transform,0,0,1280,720,new Color(.04f,.1f,.2f,.12f));
            table=Node("V3 continuous tile mesh",transform,0,0,1280,720).gameObject.AddComponent<V3TableGraphic>();
            table.Init(sprites);table.Changed=Refresh;
            table.Perspective=Array.IndexOf(args,"--v3-perspective")>=0;
            CompassLabels();
            projection=ButtonAt(transform,"投影",1131,13,135,()=>table.Perspective=!table.Perspective,false,38);
            int[] x={1066,15,791,1143},y={634,174,78,148};
            for(int s=0;s<4;s++)
            {
                var plate=Block(transform,x[s],y[s],118,59,Ink);
                badges[s]=Label(plate.transform,"Seat",0,0,118,59,16);
            }
            ButtonAt(transform,"牌桌编辑  F2",14,13,135,()=>drawer.gameObject.SetActive(!drawer.gameObject.activeSelf),true,38);
            ButtonAt(transform,"重置",155,13,73,()=>Scene(M.Scene),false,38);
            title=Label(transform,"Scene",436,69,312,34,17,Gold);
            cancel=ButtonAt(transform,"放回",859,541,113,()=>M.Selected=-1);
            action=ButtonAt(transform,"打出",981,541,119,()=>{
                if(M.Choosing)M.Take();
                else if(M.Finished)Scene(M.Scene);
                else if(M.Selected>=0)M.Discard();
                else { M.Seat=0;Scene(V3Scene.Draw);M.Pick(V3TablePreview.DrawSlot); }
            },true);
            prompt=Label(transform,"Private choices",168,435,316,29,16,Gold);
            Drawer();
            drawer.gameObject.SetActive(Array.IndexOf(args,"--v3-panel")>=0);
            int i=Array.IndexOf(args,"--v3-seat");
            if(i>=0&&i+1<args.Length&&int.TryParse(args[i+1],out var seat))M.Seat=Mathf.Clamp(seat,0,3);
            i=Array.IndexOf(args,"--v3-scene");
            if(i>=0&&i+1<args.Length&&Enum.TryParse<V3Scene>(args[i+1],true,out var scene)&&Enum.IsDefined(typeof(V3Scene),scene))Scene(scene);
            i=Array.IndexOf(args,"--v3-river-count");
            if(i>=0&&i+1<args.Length&&int.TryParse(args[i+1],out var count))M.SetRiverCount(count);
            if(Array.IndexOf(args,"--v3-compass-demo")>=0)M.CompassExample(true);
            SwitchPage(Array.IndexOf(args,"--v3-compass")>=0);
            Refresh();
            Debug.Log("[V3] Native table ready "+M.Scene+" seat "+M.Seat+" layout "+SavePath);
        }
        private void Refresh()
        {
            table.Editing=adjust;table.SetVerticesDirty();
            projection.text=table.Perspective?"桌面透视  P":"平行排列  P";
            PositionCompassLabels();
            bool picked=M.Selected>=0;
            cancel.transform.parent.gameObject.SetActive(picked&&!adjust);
            action.transform.parent.gameObject.SetActive(!adjust&&(!M.Choosing||picked)&&(!picked||M.Public[0].River.Count<V3TablePreview.MaxRiver));
            action.text=M.Choosing?"取回手牌":M.Finished?"重新演示":picked?"打出此牌":"本家摸牌";
            cancel.text=M.Choosing?"取消选择":"取回手牌";
            prompt.text=M.Choosing?"选一张取回    ·    仅本人可见":"";
            string scene=V3TablePreview.Scenes[(int)M.Scene];
            title.text=adjust?"布局调整中":M.Finished?"已出牌":M.Scene>=V3Scene.Choice2&&!M.Choosing?"本家回合":scene;
            for(int s=0;s<4;s++)
            {
                var p=M.Public[s];
                string tag=p.Riichi?" · 立直":p.Groups.Count>0?" · "+p.Groups.Count+" 组":"";
                badges[s].text=V3TablePreview.Seats[s]+tag+"\n"+(p.SplitDraw?(p.Count-1)+" + 1":p.Count+" 张");
                winds[s].text=V3TablePreview.Winds[M.Wind(s)].ToString();
                fields[13+s].text=winds[s].text+"   "+M.Score(s);
            }
            fields[8].text=round.text=M.RoundName;
            fields[9].text=V3TablePreview.Seats[M.Dealer];
            fields[10].text=M.Remaining.ToString();
            fields[11].text=M.Honba+" 本场";
            fields[12].text=M.CarriedSticks+" 根";
            remaining.text="余 "+M.Remaining;
            deposits.text="×"+M.RiichiSticks;
            repeats.text="×"+M.Honba;
            fields[0].text=scene;fields[1].text=V3TablePreview.Seats[M.Owner];
            fields[2].text=M.Scene==V3Scene.Chi?"上家":new[]{"上家","对家","下家"}[M.Source];
            fields[3].text=V3TablePreview.MarkModes[M.MarkMode];
            fields[4].text=M.MarkAt.ToString();fields[5].text=M.Public[M.Seat].River.Count.ToString();
            fields[6].text="副露厚度  "+M.Skin.meldDepth+"%";fields[7].text="牌河厚度  "+M.Skin.riverDepth+"%";
            meld.SetValueWithoutNotify(M.Skin.meldDepth/5f);river.SetValueWithoutNotify(M.Skin.riverDepth/5f);
            tune.text=adjust?"完成布局":"调整布局";
        }
        private void Update()
        {
            var k=Keyboard.current;
            if(k==null||table==null)return;
            if(k.f2Key.wasPressedThisFrame)drawer.gameObject.SetActive(!drawer.gameObject.activeSelf);
            else if(k.pKey.wasPressedThisFrame)table.Perspective=!table.Perspective;
            else if(k.sKey.wasPressedThisFrame)Save();
            else if(k.lKey.wasPressedThisFrame)LoadLayout();
            else if(k.escapeKey.wasPressedThisFrame)
            {
                if(adjust)adjust=false;
                else if(M.Selected>=0)M.Selected=-1;
                else drawer.gameObject.SetActive(false);
            }
            else if(k.rKey.wasPressedThisFrame)Scene(M.Scene);
            else if(k.tabKey.wasPressedThisFrame&&!adjust)
            {
                for(int i=1;i<=17;i++)
                {
                    int next=(M.Selected+i)%17;
                    if(M.CanPick(next)){M.Selected=next;break;}
                }
            }
            else if(k.enterKey.wasPressedThisFrame&&!adjust)M.Take();
            else if(k.spaceKey.wasPressedThisFrame&&!adjust)M.Discard();
            else return;
            Refresh();
        }
    }
}
