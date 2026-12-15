using Mahjong.Unity.UI.Prototype;
using NUnit.Framework;
using UnityEngine;

namespace Mahjong.Unity.Tests.EditMode
{
    public class PrototypeV3TilePreviewTests
    {
        [Test]
        public void NativeMeshFitsCanvasAcrossAllScenesAndSeats()
        {
            var root=new GameObject("V3 mesh test",typeof(RectTransform));
            var dummy=new Texture2D(1,1);
            var flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
            var type=typeof(V3TableGraphic);
            try
            {
                var table=root.AddComponent<V3TableGraphic>();
                table.rectTransform.sizeDelta=new Vector2(1080,600);
                type.GetField("sheet",flags).SetValue(table,dummy);
                var populate=type.GetMethod("OnPopulateMesh",flags,null,new[]{typeof(UnityEngine.UI.VertexHelper)},null);
                using var mesh=new UnityEngine.UI.VertexHelper();
                var m=table.Model;
                for(int s=0;s<4;s++)
                foreach(V3Scene scene in System.Enum.GetValues(typeof(V3Scene)))
                {
                    m.Seat=s;m.RiverCount=24;m.MarkAt=24;
                    m.Reset(scene);
                    populate.Invoke(table,new object[]{mesh});
                    Assert.That(mesh.currentVertCount,Is.InRange(100,64000));
                    var vertex=new UIVertex();
                    for(int i=0;i<mesh.currentVertCount;i++)
                    {
                        mesh.PopulateUIVertex(ref vertex,i);
                        if(!table.rectTransform.rect.Contains(vertex.position))
                            Assert.Fail($"{scene} seat {s}: clipped vertex {vertex.position}");
                    }
                }
            }
            finally
            {
                type.GetField("sheet",flags).SetValue(root.GetComponent<V3TableGraphic>(),null);
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(dummy);
            }
        }

        [Test]
        public void AddingDiscardsKeepsExistingGlyphCornersFixedForEverySeat()
        {
            var root=new GameObject("V3 river mesh",typeof(RectTransform));
            var dummy=new Texture2D(1,1);
            var flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
            var type=typeof(V3TableGraphic);
            var table=root.AddComponent<V3TableGraphic>();
            try
            {
                table.rectTransform.sizeDelta=new Vector2(1080,600);
                type.GetField("sheet",flags).SetValue(table,dummy);
                var populate=type.GetMethod("OnPopulateMesh",flags,null,new[]{typeof(UnityEngine.UI.VertexHelper)},null);
                using var mesh=new UnityEngine.UI.VertexHelper();
                var m=table.Model;
                for(int s=0;s<4;s++)
                {
                    m.Seat=s;
                    m.MarkAt=1;
                    m.MarkMode=1;
                    var previous=new System.Collections.Generic.HashSet<Vector3>();
                    for(int n=1;n<=V3TablePreview.MaxRiver;n++)
                    {
                        m.SetRiverCount(n);
                        populate.Invoke(table,new object[]{mesh});
                        var corners=new System.Collections.Generic.HashSet<Vector3>();
                        var vertex=new UIVertex();
                        for(int i=0;i<mesh.currentVertCount;i++)
                        {
                            mesh.PopulateUIVertex(ref vertex,i);
                            // All unprinted mesh surfaces share one solid texel above the atlas rows.
                            if(vertex.uv0.y<.95f)corners.Add(vertex.position);
                        }
                        if((s==1||s==3)&&n==6)AssertSideFaceEdges(mesh,s);
                        Assert.AreEqual((13+3*5+n)*4,corners.Count);
                        Assert.IsTrue(previous.IsSubsetOf(corners),$"seat {s}, discard {n} moved earlier tiles");
                        previous=corners;
                    }
                }
            }
            finally
            {
                type.GetField("sheet",flags).SetValue(table,null);
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(dummy);
            }
        }

        // Each printed quad immediately follows its underlying face in the mesh.
        private static void AssertSideFaceEdges(UnityEngine.UI.VertexHelper mesh,int seat)
        {
            int sign=seat==1?-1:1,found=0;
            var v=new UIVertex();
            for(int i=4;i<mesh.currentVertCount;i+=4)
            {
                mesh.PopulateUIVertex(ref v,i);
                if(v.uv0.y>=.95f||sign*v.position.x<110||sign*v.position.x>190||v.position.y < -150)continue;
                for(int j=i-4;j<=i-3;j++)
                {
                    mesh.PopulateUIVertex(ref v,j);
                    var rim=V3TableGraphic.CompassPoint(sign*109,300-v.position.y-267);
                    float gap=sign*(540+v.position.x-rim.x);
                    Assert.That(gap,Is.EqualTo(11f).Within(.001f),$"seat {seat}, face {found}");
                }
                found++;
            }
            Assert.AreEqual(6,found);
        }

        [Test]
        public void SideDiscardStartsAtOwnCompassCornerAndEndsAtOppositeCorner()
        {
            foreach(int seat in new[]{1,3})
            foreach(int end in new[]{-1,1})
            {
                int sign=seat==1?-1:1;
                var face=V3TableGraphic.Project(seat,end*54,77,0,true);
                var corner=V3TableGraphic.CompassPoint(sign*109,-sign*end*62);
                Assert.That(face.y,Is.EqualTo(corner.y).Within(.001f));
                Assert.That(sign*(face.x-corner.x),Is.EqualTo(11f).Within(.001f));
                var foot=V3TableGraphic.Project(seat,end*54,77,5.72f,true);
                var rim=V3TableGraphic.CompassPoint(sign*109,foot.y-267);
                Assert.Greater(sign*(foot.x-rim.x),7f);
            }
        }

        [Test]
        public void RiverWallsConvergeAndFourthRowClearsHandsAtMaximumDepth()
        {
            const float depth=2.6f*2.2f;
            foreach(int s in new[]{1,3})
            {
                var top=V3TableGraphic.Project(s,0,181,0,true);
                var bottom=V3TableGraphic.Project(s,0,181,depth,true);
                Assert.Less(Mathf.Abs(bottom.x-540),Mathf.Abs(top.x-540));
                Assert.Greater(bottom.y,top.y);
            }
            Assert.Less(V3TableGraphic.Project(0,0,165,depth,true).y,481);
            Assert.Greater(V3TableGraphic.Project(2,0,173,0,true).y,86);
            Assert.Less(V3TableGraphic.Project(2,0,69,depth,true).y,205);
            Assert.Greater(V3TableGraphic.Project(0,0,61,0,true).y,330);
        }

        [Test]
        public void FourSeatCounterAdvancesOneDiscardAndStopsAtFourRows()
        {
            var m=new V3TablePreview();
            m.Reset(V3Scene.FullRiver);
            m.SetRiverCount(m.Public[0].River.Count+1);
            foreach(var seat in m.Public)Assert.AreEqual(19,seat.River.Count);
            m.SetRiverCount(25);
            foreach(var seat in m.Public)Assert.AreEqual(24,seat.River.Count);
            m.MarkMode=0;
            m.RiverCount=24;
            m.Reset(V3Scene.River);
            m.Pick(0);
            m.Discard();
            Assert.AreEqual(24,m.Public[0].River.Count);
            Assert.AreEqual(13,m.Hand.Count);
        }

        [Test]
        public void CompassWindsFollowDealerAndRoundWithoutMovingPlayers()
        {
            var m=new V3TablePreview();
            Assert.AreEqual("东一局",m.RoundName);
            Assert.AreEqual(0,m.Wind(0));
            Assert.AreEqual(3,m.Wind(1));
            Assert.AreEqual(2,m.Wind(2));
            Assert.AreEqual(1,m.Wind(3));
            for(int first=0;first<4;first++)
            for(int round=0;round<16;round++)
            {
                m.OpeningDealer=first;
                m.RoundIndex=round;
                Assert.AreEqual("东南西北"[round/4],m.RoundName[0]);
                Assert.AreEqual("一二三四"[round%4],m.RoundName[1]);
                int east=(first+3*round)%4;
                for(int s=0;s<4;s++) Assert.AreEqual(s,m.Wind((east+3*s)%4));
            }
        }

        [Test]
        public void CompassCountsEachDeclarationOnceIncludingClaimedTiles()
        {
            var m=new V3TablePreview {Seat=1,CarriedSticks=2,MarkAt=5};
            foreach(int mode in new[]{1,2,3,3,0})
            {
                m.MarkMode=mode;
                m.Reset(V3Scene.River);
                Assert.AreEqual(mode==0?2:3,m.RiichiSticks);
                Assert.AreEqual(mode==0?25000:24000,m.Score(1));
                Assert.AreEqual(25000,m.Score(3));
            }
            m.Reset(V3Scene.FullRiver);
            Assert.AreEqual(6,m.RiichiSticks);
            m.SetRiverCount(0);
            Assert.AreEqual(2,m.RiichiSticks);
        }

        [Test]
        public void CompassSampleAndInitialTotalsMatchDeposits()
        {
            var m=new V3TablePreview();
            foreach(bool example in new[]{true,false})
            {
                m.CompassExample(example);
                Assert.AreEqual(example?"南二局":"东一局",m.RoundName);
                Assert.AreEqual(example?3:0,m.Dealer);
                Assert.AreEqual(example?2:0,m.RiichiSticks);
                Assert.AreEqual(example?25300:25000,m.Score(3));
                int total=m.RiichiSticks*1000;
                for(int s=0;s<4;s++)total+=m.Score(s);
                Assert.AreEqual(100000,total);
            }
        }

        [Test]
        public void SkinRoundTripsAndRejectsInvalidDepthOrGroups()
        {
            var value=new V3Appearance();
            Assert.AreEqual(230,value.meldDepth);
            Assert.AreEqual(200,value.riverDepth);
            value.offsets[4]=new Vector2(3,-14);
            var clone=JsonUtility.FromJson<V3Appearance>(JsonUtility.ToJson(value));
            Assert.IsTrue(clone.Valid());
            Assert.AreEqual(value.offsets[4],clone.offsets[4]);
            clone.meldDepth=235;
            Assert.IsFalse(clone.Valid());
            clone.meldDepth=230;
            clone.scales[3]=float.NaN;
            Assert.IsFalse(clone.Valid());
        }

        [Test]
        public void PublicHandsHaveCountsOnlyAndConcealedKanHasNoPrintedFaces()
        {
            var m=new V3TablePreview();
            Assert.AreEqual(11,m.Public[2].Count);
            Assert.IsTrue(m.Public[2].SplitDraw);
            for(int seat=1;seat<4;seat++)
            {
                m.Seat=seat;
                m.Reset(V3Scene.ClosedKan);
                CollectionAssert.AreEqual(new[]{-1,-1,-1,-1},m.Public[seat].Groups[0].Values);
                m.Reset(V3Scene.Chi);
                Assert.AreEqual(11,m.Public[seat].Count);
                Assert.IsFalse(m.Public[seat].SplitDraw);
                m.Reset(V3Scene.Draw);
                Assert.AreEqual(14,m.Public[seat].Count);
                Assert.AreEqual(-1,m.Drawn);
                Assert.IsEmpty(m.Choices);
            }
        }

        [Test]
        public void AddedKanKeepsOriginalWidthAndSource()
        {
            for(int s=0;s<4;s++)
            for(int j=0;j<3;j++)
            {
                var pon=V3Group.From(V3Call.Pon,s,j);
                var added=V3Group.From(V3Call.AddedKan,s,j);
                Assert.AreEqual(pon.Width,added.Width);
                Assert.AreEqual(j,added.Called);
                Assert.IsTrue(added.Added);
                Assert.AreEqual(j==2?3:j,V3Group.From(V3Call.OpenKan,s,j).Called);
                var p=V3TableGraphic.Project(s,-34,0,0,false);
                Assert.Greater(V3TableGraphic.Project(s,-34,0,14.95f,false).y,p.y);
            }
        }

        [Test]
        public void ChoiceReturnsOnceAndHandDiscardMergesDraw()
        {
            foreach(var scene in new[]{V3Scene.Choice2,V3Scene.Choice3})
            {
                var m=new V3TablePreview {Seat=3};
                m.Reset(scene);
                Assert.AreEqual(0,m.Seat);
                Assert.IsFalse(m.CanPick(3));
                int n=m.Public[0].River.Count;
                m.Discard();
                Assert.AreEqual(n,m.Public[0].River.Count);
                m.Take();m.Take();
                Assert.AreEqual(25,m.Drawn);
                Assert.AreEqual(14,m.Public[0].Count);
                Assert.IsEmpty(m.Choices);
                m.Pick(3);m.Take();
                Assert.AreEqual(12,m.Hand[3]);
                m.Pick(2);m.Discard();m.Discard();
                Assert.AreEqual(13,m.Hand.Count);
                Assert.AreEqual(n+1,m.Public[0].River.Count);
                Assert.AreEqual(-1,m.Drawn);
                Assert.AreEqual(3,m.Hand.FindAll(x=>x==25).Count);
            }
        }

        [Test]
        public void ClaimedRiichiTransfersAndLockOnlyAllowsDraw()
        {
            var m=new V3TablePreview {MarkAt=6,MarkMode=2,RiverCount=7};
            m.Reset(V3Scene.River);
            Assert.IsTrue(m.Public[0].Riichi);
            Assert.AreEqual(5,m.Public[0].River.Count);
            Assert.AreEqual(0,m.Public[0].Marker);
            m.MarkMode=3;m.Reset(V3Scene.River);
            Assert.AreEqual(6,m.Public[0].Marker);
            Assert.AreEqual(7,m.Public[0].River.Count);
            m.Reset(V3Scene.Riichi);
            Assert.IsFalse(m.CanPick(2));
            Assert.IsTrue(m.CanPick(V3TablePreview.DrawSlot));
        }

        private static void AssertFeltParallel(int seat,Vector2 a,Vector2 b)
        {
            // Compare in original texture pixels against the two independently measured seams.
            float dx=(b.x-a.x)*1672/1080;
            float dy=(b.y-a.y)*941/600;
            float expected=seat==1?(301.63f-421.03f)/583:(1369.84f-1248.28f)/583;
            Assert.Greater(Mathf.Abs(dy),5);
            Assert.That(dx,Is.EqualTo(dy*expected).Within(.05f),$"seat {seat}: {a} -> {b}");
        }

        [Test]
        public void SideHandCapsBacksAndDrawFollowFelt()
        {
            foreach(int seat in new[]{1,3})
            foreach(var cross in new[]{new Vector2(-10.5f,0),Vector2.zero,new Vector2(-2.7f,0),
                new Vector2(-6.2f,13.5f),new Vector2(4.3f,13.5f)})
            {
                Vector2 At(float i)=>V3TableGraphic.SidePoint(seat,i,cross.x,cross.y);
                AssertFeltParallel(seat,At(0),At(13));
                AssertFeltParallel(seat,At(13.55f),At(14.55f));
                AssertFeltParallel(seat,At(0),At(10));
            }
        }

        [Test]
        public void SideRiverRowsAndRimsFollowFeltAndClearCompass()
        {
            foreach(int seat in new[]{1,3})
            foreach(float z in new[]{0,2.6f,5.2f,5.72f})
            for(int row=0;row<4;row++)
            foreach(int step in new[]{0,8,26})
            {
                float offset=77+26*row+step;
                var a=V3TableGraphic.Project(seat,-54,offset,z,true);
                var b=V3TableGraphic.Project(seat,62,offset,z,true);
                AssertFeltParallel(seat,a,b);
                Assert.Greater(Mathf.Min(Mathf.Abs(a.x-540),Mathf.Abs(b.x-540)),113f);
            }
        }

        private static float AssertConvergesToFelt(Vector2 a,Vector2 b)
        {
            // Recover the common intersection directly from the two seams of the source PNG.
            var left=new Vector2(421.03f,145);
            var right=new Vector2(1248.28f,145);
            float leftDx=301.63f-left.x,rightDx=1369.84f-right.x;
            float t=(right.x-left.x)/(leftDx-rightDx);
            float x=(left.x+leftDx*t)*1080/1672;
            float y=(left.y+583*t)*600/941;
            float slope=(b.x-a.x)/(b.y-a.y);
            Assert.That(a.x+(y-a.y)*slope,Is.EqualTo(x).Within(.08f));
            return Mathf.Abs(slope);
        }

        [Test]
        public void PerspectiveWidensFromCompassThroughFourRowsToHand()
        {
            foreach(int s in new[]{1,3})
            {
                int sign=s==1?-1:1;
                float slope=AssertConvergesToFelt(V3TableGraphic.CompassPoint(sign*109,-62,true),
                    V3TableGraphic.CompassPoint(sign*109,62,true));
                Assert.Less(slope,.09f);
                for(int row=0;row<=4;row++)
                {
                    float next=AssertConvergesToFelt(V3TableGraphic.Project(s,-54,77+26*row,0,true,true),
                        V3TableGraphic.Project(s,62,77+26*row,0,true,true));
                    Assert.Greater(next,slope);
                    slope=next;
                }
                foreach(var edge in new[]{Vector2.zero,new Vector2(-10.5f,0),new Vector2(4.3f,13.5f)})
                {
                    var far=V3TableGraphic.SidePoint(s,0,edge.x,edge.y,true);
                    var near=V3TableGraphic.SidePoint(s,14.55f,edge.x,edge.y,true);
                    Assert.Greater(AssertConvergesToFelt(far,near),slope);
                }
            }
        }

        [Test]
        public void PerspectivePreservesCornerAlignmentAndRiichiClearance()
        {
            foreach(int s in new[]{1,3})
            foreach(int i in new[]{-54,-36,-18,0,18,36,54,62})
            {
                int sign=s==1?-1:1;
                var p=V3TableGraphic.Project(s,i,77,0,true,true);
                var rim=V3TableGraphic.CompassPoint(sign*109,p.y-267,true);
                if(Mathf.Abs(i)==54)Assert.That(p.y,Is.EqualTo(267-sign*i*62f/54).Within(.001f));
                Assert.That(sign*(p.x-rim.x),Is.InRange(10.4f,11.6f));
                var foot=V3TableGraphic.Project(s,i,77,5.72f,true,true);
                rim=V3TableGraphic.CompassPoint(sign*109,foot.y-267,true);
                Assert.Greater(sign*(foot.x-rim.x),7);
            }
        }

        [Test]
        public void SideFacesLeanTowardsCenter()
        {
            foreach(int s in new[]{1,3})
            {
                float sign=s==1?1:-1;
                var a=V3TableGraphic.SidePoint(s,6,0,0);
                var b=V3TableGraphic.SidePoint(s,6,4.3f,13.5f);
                Assert.Greater(sign*(b.x-a.x),0);
                Assert.Greater(b.y,a.y);
            }
        }
    }
}
