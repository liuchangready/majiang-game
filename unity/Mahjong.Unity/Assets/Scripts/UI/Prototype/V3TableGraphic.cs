#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Mahjong.Unity.UI.Prototype
{
    // Single uGUI mesh. All geometry and hit tests use the same 1080 x 600
    // top-left table coordinates as the design sheets.
    public sealed partial class V3TableGraphic : MaskableGraphic, IPointerClickHandler, IBeginDragHandler, IDragHandler, IScrollHandler
    {
        public V3TablePreview Model = new V3TablePreview();
        public Action? Changed;
        public bool Editing, Perspective;
        private Texture2D? sheet;
        private VertexHelper mesh=null!;
        private V3Appearance Skin=>Model.Skin;
        public override Texture mainTexture => sheet!=null?sheet:Texture2D.whiteTexture;
        public void Init(Sprite[] sprites)
        {
            sheet=V3FaceSheet.Pack(sprites);
            SetAllDirty();
        }
        protected override void OnDestroy()
        {
            if(sheet!=null) Destroy(sheet);
            base.OnDestroy();
        }

        private static Color C(uint rgb,float alpha=1) => new Color(((rgb>>16)&255)/255f,((rgb>>8)&255)/255f,(rgb&255)/255f,alpha);
        private static readonly Color[] Faces={C(0xfffdf6),C(0xd4eee9),C(0x213242)};
        private static readonly Color[] Backs={C(0xe49a32),C(0x126455),C(0x283e81)};
        private static readonly Color[] Edges={C(0xbaaa91),C(0x5ca88e),C(0xdca34f)};
        private Color Paper=>Faces[Skin.face];
        private Color Back=>Backs[Skin.back];
        private Color Edge=>Edges[Skin.edge];
        private Color Seam=>Color.Lerp(Edge,Color.black,.46f);
        private static readonly Color Gold=C(0xffd782), Shadow=C(0x081326,.58f);
        private static readonly Vector2[] Anchors={new Vector2(1015,566),new Vector2(32,519),new Vector2(228,18),new Vector2(882,10)};
        private static readonly Vector2[] Homes={
            new Vector2(540,550),new Vector2(162,185),new Vector2(540,32),new Vector2(960,314),
            new Vector2(540,350),new Vector2(390,265),new Vector2(540,180),new Vector2(690,265),
            Anchors[0],Anchors[1],Anchors[2],Anchors[3]};
        private readonly Dictionary<int,Rect> slots=new Dictionary<int,Rect>();
        private readonly List<(int id,Rect rect)> hits=new List<(int,Rect)>();
        private int group=-1,drag=-1;
        private Vector2 start,origin;
        private Vector2 Map(Vector2 p)=>group<0?p:Homes[group]+(p-Homes[group])*Skin.scales[group]+Skin.offsets[group];
        private Vector2 Local(PointerEventData e)
        {
            RectTransformUtility.ScreenPointToLocalPointInRectangle(rectTransform,e.position,e.pressEventCamera,out var p);
            var r=rectTransform.rect;
            return new Vector2((p.x-r.xMin)*1080/r.width,(r.yMax-p.y)*600/r.height);
        }
        private int Hit(Vector2 p)
        {
            for(int i=hits.Count-1;i>=0;i--) if(hits[i].rect.Contains(p))return hits[i].id;
            return -1;
        }
        public void OnBeginDrag(PointerEventData e)
        {
            drag=-1;
            if(!Editing)return;
            start=Local(e);
            drag=Hit(start);
            if(drag>=0)origin=Skin.offsets[drag];
        }
        public void OnDrag(PointerEventData e)
        {
            if(!Editing||drag<0)return;
            Vector2 delta=origin+Local(e)-start;
            Skin.offsets[drag]=new Vector2(Mathf.Clamp(delta.x,42-Homes[drag].x,1038-Homes[drag].x),
                Mathf.Clamp(delta.y,32-Homes[drag].y,568-Homes[drag].y));
            SetVerticesDirty();
        }
        public void OnScroll(PointerEventData e)
        {
            if(!Editing)return;
            int id=Hit(Local(e));
            if(id<0)return;
            Skin.scales[id]=Mathf.Clamp(Skin.scales[id]+Mathf.Sign(e.scrollDelta.y)*.05f,.6f,1.5f);
            SetVerticesDirty();
        }
        public void OnPointerClick(PointerEventData e)
        {
            if(Editing||e.dragging)return;
            Vector2 p=Local(e);
            int pick=-1;
            foreach(var entry in slots) if(entry.Value.Contains(p))pick=entry.Key;
            if(pick>=0)Model.Pick(pick);
            else Model.Selected=-1;
            Changed?.Invoke();
        }
        private Rect screen;
        private void Vert(Vector2 p,Color tint,Vector2 uv)
        {
            p=Map(p);
            mesh.AddVert(new Vector3(screen.xMin+p.x*screen.width/1080,screen.yMax-p.y*screen.height/600,0),tint,uv);
        }
        private void Quad(Vector2 a,Vector2 b,Vector2 c,Vector2 d,Color tint,Color? lower=null,int tile=-1)
        {
            int i=mesh.currentVertCount;
            if(tile>=0)
            {
                Rect uv=V3FaceSheet.UV(tile,Skin.face);
                Vert(a,tint,new Vector2(uv.xMin,uv.yMax));
                Vert(b,tint,uv.max);
                Vert(c,tint,new Vector2(uv.xMax,uv.yMin));
                Vert(d,tint,uv.min);
            }
            else
            {
                var white=V3FaceSheet.White;
                Vert(a,tint,white);Vert(b,tint,white);Vert(c,lower??tint,white);Vert(d,lower??tint,white);
            }
            mesh.AddTriangle(i,i+1,i+2);
            mesh.AddTriangle(i,i+2,i+3);
        }
        private void Box(float x,float y,float w,float h,Color color,Color? lower=null) =>
            Quad(new Vector2(x,y),new Vector2(x+w,y),new Vector2(x+w,y+h),new Vector2(x,y+h),color,lower);
        private void Line(Vector2 a,Vector2 b,Color color,float width=1)
        {
            Vector2 normal=Vector2.Perpendicular(b-a).normalized;
            var n=normal*(width*.5f);
            Quad(a-n,b-n,b+n,a+n,color);
            // Feather both sides, including the outer contour of diagonal strips.
            var fade=new Color(color.r,color.g,color.b,0);
            var m=n+normal*.65f;
            Quad(a+n,b+n,b+m,a+m,color,fade);
            Quad(a-n,b-n,b-m,a-m,color,fade);
        }
        private void Outline(Vector2 a,Vector2 b,Vector2 c,Vector2 d,Color color,float w=.65f)
        {
            Line(a,b,color,w);Line(b,c,color,w);Line(c,d,color,w);Line(d,a,color,w);
        }
        private void Glyph(Vector2 a,Vector2 b,Vector2 c,Vector2 d,int tile,bool side=false)
        {
            Vector2 center=(a+b+c+d)*.25f;
            if(tile<0){Motif(center,(b-a)*.2f,(d-a)*.19f);return;}
            float f=.89f;
            a=Vector2.Lerp(center,a,f);b=Vector2.Lerp(center,b,f);
            c=Vector2.Lerp(center,c,f);d=Vector2.Lerp(center,d,f);
            if(side)Quad(d,a,b,c,Color.white,null,tile);
            else Quad(a,b,c,d,Color.white,null,tile);
        }
        private void Motif(Vector2 p,Vector2 x,Vector2 y)
        {
            Color shine=C(0xffffff,.24f);
            if(Skin.back==0)Outline(p-x,p-y,p+x,p+y,shine,.5f);
            else if(Skin.back==1)Outline(p-x-y,p+x-y,p+x+y,p-x+y,shine,.55f);
            else {Line(p-x,p+x,shine);Line(p-y,p+y,shine);}
        }
        private void HitBox(Vector2 a,Vector2 b,Vector2 c,Vector2 d)
        {
            if(group<0)return;
            Vector2 min=Map(Vector2.Min(Vector2.Min(a,b),Vector2.Min(c,d)));
            Vector2 max=Map(Vector2.Max(Vector2.Max(a,b),Vector2.Max(c,d)));
            hits.Add((group,new Rect(min-Vector2.one*3,max-min+Vector2.one*6)));
        }
        private void Standing(float x,float y,int count,bool hidden,int slot=0,bool lifted=false)
        {
            if(count<=0)return;
            float w=hidden?26.6f:54,h=hidden?36:86,cap=hidden?6.5f:6,end=x+w*count;
            Color surface=hidden?Back:Paper;
            Vector2 Top(float u)=>new Vector2(u+(540-u)*cap/1450,y);
            Vector2 Face(float u)=>new Vector2(u,y+cap);
            Vector2 Base(float u)=>new Vector2(u,y+h);
            Box(x+1,y+4,end-x,h,Shadow);
            Quad(Top(x),Top(end),Face(end),Face(x),hidden?Color.Lerp(Edge,Color.white,.84f):Back,hidden?Edge:Color.Lerp(Back,Seam,.3f));
            Quad(Face(x),Face(end),Base(end),Base(x),surface,Color.Lerp(surface,Color.black,.065f));
            Line(Top(x),Top(end),C(0xffffff,.65f),.8f);
            Line(Face(x),Face(end),C(0xffffff,.6f),1);
            Line(Base(x),Base(end),Seam,1);
            HitBox(Top(x),Top(end),Base(end),Base(x));
            for(int j=0;j<=count;j++)
            {
                float u=x+w*j;
                Line(Top(u),Face(u),Seam,.64f);
                Line(Face(u),Base(u),Seam,hidden?.76f:1.12f);
                if(j==count)break;
                if(hidden) Motif(new Vector2(u+w/2,y+21),Vector2.right*5,Vector2.up*5);
                else
                {
                    int key=slot+j;
                    int value=key>=V3TablePreview.FirstChoice?Model.Choices[key-V3TablePreview.FirstChoice]:
                        key==V3TablePreview.DrawSlot?Model.Drawn:Model.Hand[key];
                    Glyph(Face(u),Face(u+w),Base(u+w),Base(u),value);
                    if(Model.CanPick(key))slots[key]=new Rect(Map(new Vector2(u,y)),Map(Base(u+w))-Map(new Vector2(u,y)));
                    else if(!Model.Finished)Box(u,y,w,h,C(0x122948,.31f));
                }
            }
            if(lifted)Outline(Top(x),Top(end),Base(end),Base(x),Gold,2.4f);
        }
        private void Own()
        {
            const float x=122,y=506,w=54;
            int n=Model.Hand.Count,sel=Model.Selected;
            float drawX=x+n*w+12;
            void Placeholder(float u)
            {
                Box(u,y,w,86,C(0x091e35,.9f));
                for(int j=0;j<6;j++)Box(u+2+j*9,y+83,5,1.5f,Gold);
            }
            if(sel>=0&&sel<n)
            {
                Standing(x,y,sel,false);
                Standing(x+(sel+1)*w,y,n-sel-1,false,sel+1);
                Placeholder(x+sel*w);
                Standing(x+sel*w,y-25,1,false,sel,true);
            }
            else Standing(x,y,n,false);
            if(Model.Drawn>=0)
            {
                bool up=sel==V3TablePreview.DrawSlot;
                if(up)Placeholder(drawX);
                Standing(drawX,up?y-25:y,1,false,V3TablePreview.DrawSlot,up);
            }
            if(!Model.Choosing)return;
            Placeholder(drawX);
            group=-1;
            // Keep the public river readable while choosing a private draw.
            Box(142,362,266,135,C(0x0b1e34));
            for(int j=0;j<Model.Choices.Count;j++)
            {
                bool up=sel==V3TablePreview.FirstChoice+j;
                Standing(248+(j-(Model.Choices.Count-1)*.5f)*79,up?389:403,1,false,V3TablePreview.FirstChoice+j,up);
            }
        }
        // Long inset seams of mahjong-table-felt-inset.png, fitted over y=157..711.
        // Convert horizontal run per vertical pixel to 1080 x 600 table coordinates.
        private static float FeltSlope(int seat) =>
            (seat==1?-.204788f:.208504f)*(1080f/1672f)*(941f/600f);

        // Intersection of the two fitted felt seams in the 1080 x 600 frame.
        // A longitudinal edge passes through its local anchor and this point.
        private static float FeltX(float anchorX,float anchorY,float y) =>
            anchorX+(anchorX-536.727f)*(y-anchorY)/(anchorY+1183.814f);

        public static Vector2 SidePoint(int seat,float i,float inward,float down,bool usePerspective=false)
        {
            bool left=seat==1;
            float u=left?i:13-i;
            float run=(left?9.46f:9.1f)*u/(1-.009f*u);
            float y=((left?34:106)+run)*1.79f;
            const float sectionScale=1/(1-.009f*6.5f);
            var anchor=Homes[seat];
            float dx=(left?1:-1)*inward*sectionScale*1080/582;
            float dy=down*sectionScale*1.79f;
            float x=usePerspective?FeltX(anchor.x+dx,anchor.y+dy,y+dy):
                anchor.x+(y-anchor.y)*FeltSlope(seat)+dx;
            return new Vector2(x,y+dy);
        }
        private void Side(int s,float first,int count)
        {
            bool left=s==1;
            float far=left?first:first+count,near=left?first+count:first;
            Vector2 At(float i,float x,float y)=>SidePoint(s,i,x,y,Perspective);
            Vector2 A(float i)=>At(i,0,0);
            Vector2 B(float i)=>At(i,-10.5f,0);
            Vector2 D(float i)=>At(i,-6.2f,13.5f);
            Vector2 F(float i)=>At(i,4.3f,13.5f);
            Vector2 Lip(float i)=>At(i,-2.7f,0);
            Quad(A(far),A(near),B(near),B(far),Color.Lerp(Edge,Color.white,.68f),Color.Lerp(Edge,Color.white,.88f));
            Quad(A(far),A(near),Lip(near),Lip(far),Back);
            Quad(A(far),A(near),F(near),F(far),Back,Color.Lerp(Back,Color.black,.14f));
            Line(B(far),B(near),Seam,.7f); Line(F(far),F(near),Seam,.7f);
            Line(A(far),A(near),Edge,.6f);
            for(int j=0;j<=count;j++)
            {
                float i=left?far+j:far-j;
                Line(B(i),A(i),Seam,.62f); Line(A(i),F(i),Seam,.72f);
                if(j==count)break;
                Motif(At(i+(left?.5f:-.5f),2.15f,6.75f),
                    (A(i+(left?1:-1))-A(i))*.19f,(F(i)-A(i))*.165f);
                HitBox(B(i),F(i),B(i+(left?1:-1)),F(i+(left?1:-1)));
            }
            // Continue the back strip over the exposed end of the standing stack.
            var lipBase=At(near,4.3f-2.7f,13.5f);
            Quad(Lip(near),B(near),D(near),lipBase,Color.Lerp(Edge,Color.white,.65f),Edge);
            Quad(A(near),Lip(near),lipBase,F(near),Back,Color.Lerp(Back,Color.black,.23f));
            Outline(A(near),B(near),D(near),F(near),Seam);
        }
        private void Opponent(int s,V3PublicSeat seat)
        {
            int n=seat.Count-(seat.SplitDraw?1:0);
            if(s==2)
            {
                float x=755-26.6f*n;
                Standing(x,14,n,true);
                if(seat.SplitDraw)Standing(x-38.6f,14,1,true);
                return;
            }
            if(s==3&&seat.SplitDraw)Side(s,n+.55f,1);
            Side(s,0,n);
            if(s==1&&seat.SplitDraw)Side(s,n+.55f,1);
        }

        private static Vector2 Rotate(int s,float u,float v)
        {
            switch(s)
            {
                case 1:return new Vector2(-v,u);
                case 2:return new Vector2(-u,-v);
                case 3:return new Vector2(v,-u);
                default:return new Vector2(u,v);
            }
        }
        private const float SideRiverStart=77, SideRiverGap=11, HalfRow=54;
        private static Vector2 SideRiverPoint(int seat,float along,float outward,float z,bool usePerspective)
        {
            // Map the ends of a normal six-tile row to the corners of the compass.
            // Extra length from a turned tile extends only beyond the far end.
            float t=along/HalfRow;
            const float taper=.00055f*HalfRow;
            float y=CompassHalfHeight*(t-taper)/(1-taper*t);
            float gap=SideRiverGap+(outward-SideRiverStart)*1.68f;
            float depth=z*1.92f;
            float inset=(CompassHalfWidth+gap)*depth/950;
            float sign=seat==1?-1:1;
            float x=usePerspective
                ? FeltX(540+sign*(CompassHalfWidth+gap-inset),CompassY+depth,CompassY+y+depth)
                : 540+RimOffset(seat,y)+sign*(gap-inset);
            return new Vector2(x,CompassY+y+depth);
        }
        public static Vector2 Project(int s,float u,float v,float z,bool river,bool usePerspective=false)
        {
            Vector2 p=Rotate(s,u,v);
            if(river)
            {
                // Reserve four rows from the start. Perspective depends only on table position.
                if(s==1||s==3)return SideRiverPoint(s,p.y,v,z,usePerspective);
                float perspective=1/(1-.00055f*p.y);
                float depth=z*1.92f*perspective;
                return new Vector2(540+1.68f*p.x*perspective*(1-depth/950),265+1.115f*p.y*perspective+depth);
            }
            var pos=Anchors[s];
            float scale=.8f*(1+pos.y/1800),horizon=1170+pos.y;
            float dy=p.y*scale*.642f*horizon/1200,k=1/(1-dy/horizon),drop=z*k*scale;
            float px=540+(pos.x-540+p.x*scale)*k;
            return new Vector2(px+(540-px)*drop/1850,pos.y+dy*k+drop);
        }
        private readonly List<(Vector2 point,bool back)> contour=new List<(Vector2,bool)>(24);
        private readonly List<Vector2> baseline=new List<Vector2>(12);
        private readonly List<(float x,float y,float w,float h,int tile,bool rotated)> panels=
            new List<(float,float,float,float,int,bool)>(10);
        // One stepped contour for a complete row. Internal edges never get a side wall.
        private void Pile(int seat,IList<int> tiles,int first,int count,int turn,bool add,float right,int row=-1)
        {
            bool river=row>=0;
            float w=river?18:34,h=river?26:44;
            float thickness=river?2.6f*Skin.riverDepth/100:6.5f*Skin.meldDepth/100;
            bool sideRiver=river&&(seat==1||seat==3);
            float y=river?((sideRiver?SideRiverStart:seat==2?69:61)+(row+1)*h):0;
            float u=river?-HalfRow:right-count*w-(turn<0?0:h-w);
            Vector2 P(Vector2 p,float z=0)=>Project(seat,p.x,p.y,z,river,Perspective);
            contour.Clear();baseline.Clear();panels.Clear();
            for(int i=0;i<count;i++)
            {
                bool turned=i==turn,extra=turned&&add;
                float width=turned?h:w,depth=turned?w:h;
                // Side riichi tiles keep their inner edge on the same line as upright tiles.
                float end=sideRiver?y-h+depth:y;
                float far=end-depth*(extra?2:1);
                bool back=tiles[first+i]<0;
                // Each vertex stores the material of the segment ending there.
                if(i==0||contour[contour.Count-1].point.y!=far)
                    contour.Add((new Vector2(u,far),i==0||far<contour[contour.Count-1].point.y?back:tiles[first+i-1]<0));
                contour.Add((new Vector2(u+width,far),back));
                baseline.Add(new Vector2(u,end));
                panels.Add((u,end-depth,width,depth,tiles[first+i],turned));
                if(extra)panels.Add((u,far,width,depth,tiles[first+i],true));
                u+=width;
            }
            contour.Add((new Vector2(u,baseline[count-1].y),tiles[first+count-1]<0));
            for(int i=count-1;i>=0;i--)
            {
                var edge=baseline[i];
                contour.Add((edge,tiles[first+i]<0));
                if(i==0||edge.y==baseline[i-1].y)continue;
                var step=new Vector2(edge.x,baseline[i-1].y);
                contour.Add((step,tiles[first+(step.y>edge.y?i-1:i)]<0));
            }
            for(int i=0;i<contour.Count;i++)
            {
                var p=contour[i].point;
                var (q,inverted)=contour[(i+1)%contour.Count];
                var a=P(p);var b=P(q);var c=P(q,thickness);var d=P(p,thickness);
                if((b.x-a.x)*(d.y-a.y)-(b.y-a.y)*(d.x-a.x)>=0)continue;
                // Vertical flanks are shaded more than the edge facing the viewer.
                // Use the same projected endpoints for both layers to close every corner.
                bool flank=Mathf.Abs(b.y-a.y)>Mathf.Abs(b.x-a.x);
                var high=Color.Lerp(Edge,Color.white,flank?.35f:.74f);
                var low=flank?Color.Lerp(Edge,Seam,.32f):Color.Lerp(Edge,Color.white,.27f);
                var rim=Color.Lerp(Back,Color.black,flank?.29f:.09f);
                float join=inverted?.24f:.76f;
                var l=Vector2.Lerp(a,d,join);var r=Vector2.Lerp(b,c,join);
                var shade=(d-a).normalized*2;
                Quad(d,c,c+shade,d+shade,Shadow,Color.clear);
                Quad(a,b,r,l,inverted?Back:high,inverted?rim:low);
                Quad(l,r,c,d,inverted?high:rim,inverted?low:Color.Lerp(rim,Color.black,.27f));
                Line(c,d,Seam,.55f);
                Line(a,d,Seam,.48f);
                var next=P(contour[(i+2)%contour.Count].point);
                if((next.x-b.x)*(c.y-b.y)-(next.y-b.y)*(c.x-b.x)>=0)Line(b,c,Seam,.48f);
            }
            foreach(var t in panels)
            {
                var a=P(new Vector2(t.x,t.y));var b=P(new Vector2(t.x+t.w,t.y));
                var c=P(new Vector2(t.x+t.w,t.y+t.h));var d=P(new Vector2(t.x,t.y+t.h));
                Color fill=t.tile<0?Back:Paper;
                Quad(a,b,c,d,fill,Color.Lerp(fill,Color.black,.05f));
                Glyph(a,b,c,d,t.tile,t.rotated);
                Outline(a,b,c,d,Seam,.65f);
                HitBox(a,b,c,d);
            }
        }
        private void River(int s,V3PublicSeat seat)
        {
            int rows=(seat.River.Count+5)/6;
            for(int j=0;j<rows;j++)
            {
                // The nearer row covers the shared wall of the preceding one.
                int r=s==0?j:rows-1-j;
                Pile(s,seat.River,r*6,Math.Min(6,seat.River.Count-r*6),seat.Marker-r*6-1,false,0,r);
            }
        }
        private void Melds(int s,V3PublicSeat seat)
        {
            float right=0;
            foreach(var m in seat.Groups)
            {
                Pile(s,m.Values,0,m.Values.Length,m.Called,m.Added,right);
                right-=m.Width+(s%2==1?27:10);
            }
        }
        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();mesh=vh;screen=rectTransform.rect;
            hits.Clear();slots.Clear();group=-1;
            if(sheet==null)return;
            Center();
            for(int s=0;s<4;s++)
            {
                group=s+4;River(s,Model.Public[s]);
                group=s+8;Melds(s,Model.Public[s]);
                if(s!=0){group=s;Opponent(s,Model.Public[s]);}
            }
            group=0;Own();group=-1;
        }
    }
}
