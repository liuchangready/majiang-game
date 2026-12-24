#nullable enable
using System;
using UnityEngine;

namespace Mahjong.Unity.UI.Prototype
{
    // Only attached to a local terminal board. Indices here are screen seats (own, left, top, right).
    public sealed class V3Showdown
    {
        public readonly int[][] Hands = new int[4][];
        public readonly float[] Starts = new float[4];
        public int Winner = -1, Source = -1, WinFace = -1, SourceSlot = -1;
        public int Count { get; private set; }
        public float Duration => Count == 0 ? 0 : 3.33f + Mathf.Max(0,Count-2)*.138f;
        public void Add(int seat, int[] faces)
        {
            if (Hands[seat] != null) return;
            Hands[seat] = faces;
            Starts[seat] = .49f + Count++ * (Winner < 0 ? .138f : .225f);
        }

        public static float Angle(float elapsed)
        {
            if (elapsed <= 0) return 0;
            if (elapsed < .54f)
            {
                float f = elapsed / .54f;
                return f*f*(1.52f-.52f*f)*Mathf.PI*.5f;
            }
            float p = Mathf.Clamp01((elapsed-.54f)/.12f);
            return (1-.092f*p*(1-p))*Mathf.PI*.5f;
        }
    }

    public sealed partial class V3TableGraphic
    {
        public V3Showdown? Showdown;
        private float _showTime;
        public void ShowAt(float seconds)
        {
            if (Showdown == null || _showTime == seconds) return;
            _showTime = seconds;
            SetVerticesDirty();
        }

        private bool TakingDiscard(int s, int slot) => Showdown != null && Showdown.Winner >= 0 &&
            Showdown.Source == s && Showdown.SourceSlot == slot && _showTime >= Showdown.Starts[Showdown.Winner]+.19f;

        // A hinge runs along the bottom rear edge, nearest the centre of the table.
        // Recover that edge from the very same standing cap/face coordinates used by Own and Opponent.
        private void Hinge(int s, int count, int slot, out Vector2 a, out Vector2 b,
            out Vector2 down, out Vector2 depth, out Vector2 flat, out Vector2 raised)
        {
            bool split = slot == count;
            if (s == 0 || s == 2)
            {
                bool own = s == 0;
                float w = own ? OwnTileWidth : 26.6f;
                float x = own ? OwnHandStartX + w*slot + (split ? OwnDrawnGap : 0)
                    : 755-w*count+(split ? -38.6f : slot*w);
                float y = own ? OwnHandBaseY : 14;
                float h = own ? OwnTileHeight : 36, cap = own ? OwnTileCap : 6.5f;
                float offset = (540-x-w*.5f)*cap/1450;
                down = new Vector2(0,h-cap);
                depth = new Vector2(-offset,cap)*(own?1:-1);
                flat = new Vector2(0,own?55:-28);
                raised = new Vector2(0,own?-15:-8);
                a = new Vector2(x,y+h) - (own ? depth : Vector2.zero);
                b = a + Vector2.right*w;
                if (!own) (a,b)=(b,a);
                return;
            }
            float i = split ? count+.55f : slot;
            Vector2 P(float pos,float inward,float v) => SidePoint(s,pos,inward,v,Perspective);
            a=P(i,4.3f,13.5f);
            b=P(i+1,4.3f,13.5f);
            down=a-P(i,0,0);
            depth=P(i,-10.5f,0)-P(i,0,0);
            flat=depth.normalized*29;
            raised=-down*.32f;
        }

        private static float Area(Vector2 a,Vector2 b) => a.x*b.y-a.y*b.x;

        private void FallingTile(Vector2 a,Vector2 b,Vector2 v,Vector2 n,int face,bool win)
        {
            Vector2 u=b-a;
            // The solid is bounded by [a,b], [a-v,b-v] and their translations by n.
            bool front = Area(u,v)>0;
            bool cap = Area(n,u)<0;
            Vector2 x=Area(v,n)>0 ? b : a;
            var ivory=Color.Lerp(Edge,Color.white,.8f);
            if (Mathf.Abs(Area(v,n))>.2f)
            {
                Quad(x-v,x-v+n,x+n,x,ivory,Edge);
                Outline(x-v,x-v+n,x+n,x,Seam,.45f);
            }
            Vector2 p=cap?a-v:a, q=cap?b-v:b;
            Quad(p,q,q+n,p+n,ivory,Edge);
            Quad(p,q,q+n*.22f,p+n*.22f,Back);
            Outline(p,q,q+n,p+n,Seam,.48f);
            var off=front?n:Vector2.zero;
            Vector2 tl=a-v+off,tr=b-v+off,bl=a+off,br=b+off;
            var surface=front?Paper:Back;
            float facing=Mathf.Abs(Area(u,v))/Mathf.Max(1,u.magnitude);
            Quad(tl,tr,br,bl,surface,Color.Lerp(surface,Color.black,front ? .04f:.09f));
            if (facing>1.5f) Glyph(tl,tr,br,bl,front?face:-1);
            Outline(tl,tr,br,bl,win && front ? Gold : Seam,win && front ? 1.7f:.65f);
        }

        private bool DrawShowdown(int s)
        {
            var state=Showdown;
            if (state == null || state.Hands[s] == null) return false;
            float time=_showTime-state.Starts[s];
            if (time<=0) return false;
            int[] hand=state.Hands[s];
            bool won=s==state.Winner;
            int count=hand.Length+(won?1:0);
            Vector2 min=new Vector2(2000,2000),max=new Vector2(-1,-1);
            for (int i=0;i<count;i++)
            {
                int slot=s==3 ? count-i-1 : i;
                bool extra=slot==hand.Length;
                Hinge(s,hand.Length,slot,out var a,out var b,out var down,out var depth,out var flat,out var raised);
                float angle=V3Showdown.Angle(time-Mathf.Abs(slot-(count-1)*.5f)*.003f);
                float sin=Mathf.Sin(angle),cos=Mathf.Cos(angle);
                Vector2 v=down*cos+flat*sin,n=depth*cos+raised*sin;
                if (extra && state.Source>=0)
                {
                    if (time<.19f) continue;
                    v=flat; n=raised;
                    float f=Mathf.SmoothStep(0,1,Mathf.Clamp01((time-.19f)/.432f));
                    if (f<1 && TryRiverFace(state.Source,state.SourceSlot,out var pose))
                    {
                        Vector2 start=new Vector2(pose.A.X+pose.C.X,pose.A.Y+pose.C.Y)*.5f;
                        Vector2 delta=(start-(a+b-v)*.5f-n)*(1-f)-Vector2.up*(50*Mathf.Sin(f*Mathf.PI));
                        a+=delta;b+=delta;
                    }
                }
                Vector2 shadow=Vector2.up*(2+cos*4);
                Quad(a-v+shadow,b-v+shadow,b+shadow,a+shadow,C(0x010815,.35f));
                FallingTile(a,b,v,n,extra?state.WinFace:hand[slot],extra);
                if (s==0 || s==2)
                {
                    min=Vector2.Min(min,Vector2.Min(a,b)+Vector2.Min(Vector2.zero,-flat)+raised);
                    max=Vector2.Max(max,Vector2.Max(a,b)+Vector2.Max(Vector2.zero,-flat));
                }
            }
            if (time>.56f)
            {
                Color tint=won?Gold:C(0x69f5d7);
                tint.a=Mathf.SmoothStep(0,1,Mathf.Clamp01((time-.56f)/.2f));
                min-=Vector2.one*4; max+=Vector2.one*4;
                Vector2 q0=min,q1=new Vector2(max.x,min.y),q2=max,q3=new Vector2(min.x,max.y);
                if (s==1 || s==3)
                {
                    Hinge(s,hand.Length,0,out var first,out _,out _,out _,out var flat,out _);
                    Hinge(s,hand.Length,count-1,out _,out var last,out _,out _,out _,out _);
                    Vector2 along=(last-first).normalized, across=flat.normalized;
                    Vector2 top=first-along*(s==1?10:4), bottom=last+along*(s==1?4:10);
                    q0=top+across*7; q1=top-flat-across*4;
                    q2=bottom-flat-across*4; q3=bottom+across*7;
                }
                for (int i=0;i<2;i++)
                {
                    Outline(q0,q1,q2,q3,tint,i==0?1.25f:5);
                    tint.a*=.18f;
                }
            }
            return true;
        }
    }
}
