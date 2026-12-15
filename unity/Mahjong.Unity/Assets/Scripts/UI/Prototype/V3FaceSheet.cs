#nullable enable
using System;
using UnityEngine;

namespace Mahjong.Unity.UI.Prototype
{
    // Pack the project's 37 printed designs once. A padded white cell shares the
    // same material for every unprinted surface, seam and shadow in the mesh.
    internal static class V3FaceSheet
    {
        const int Size=2048, CellW=128, CellH=192, W=112, H=144;
        public static readonly Vector2 White = new Vector2(.97f,.97f);
        public static Rect UV(int tile,int style)
        {
            int cell=tile+37*style;
            return new Rect((cell%16*CellW+8.5f)/Size,(cell/16*CellH+12.5f)/Size,(W-1f)/Size,(H-1f)/Size);
        }

        public static Texture2D Pack(Sprite[] sprites)
        {
            if (sprites.Length < 37) throw new ArgumentException("V3 requires all 37 face sprites.");
            var target = RenderTexture.GetTemporary(W,H,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.sRGB);
            var old=RenderTexture.active;
            var scratch=new Texture2D(W,H,TextureFormat.RGBA32,false);
            var atlas=new Texture2D(Size,Size,TextureFormat.RGBA32,true) { name="V3 tile ink",filterMode=FilterMode.Trilinear };
            try
            {
                var colors=new Color32[Size*Size];
                for(int i=0;i<colors.Length;i++) colors[i]=new Color32(255,255,255,0);
                for(int i=0;i<37;i++)
                {
                    var sprite=sprites[i];
                    var r=sprite.rect;
                    var tex=sprite.texture;
                    var scale=new Vector2(.668f*r.width/tex.width,.704f*r.height/tex.height);
                    var offset=new Vector2((r.x+.085f*r.width)/tex.width,(r.y+.069f*r.height)/tex.height);
                    Graphics.Blit(tex,target,scale,offset);
                    RenderTexture.active=target;
                    scratch.ReadPixels(new Rect(0,0,W,H),0,0,false);
                    var pixels=scratch.GetPixels32();
                    for(int k=0;k<pixels.Length;k++)
                    {
                        Color32 p=pixels[k];
                        int min=Math.Min(p.r,Math.Min(p.g,p.b));
                        // Strip the mint chassis baked into the source art.
                        if(min>=204) continue;
                        byte opacity=(byte)Math.Min(p.a,Math.Min(255,(204-min)*3));
                        bool red=p.r>p.g && p.r>p.b,green=p.g>p.b && !red;
                        for(int style=0;style<3;style++)
                        {
                            int cell=i+37*style;
                            int dst=(cell/16*CellH+12+k/W)*Size+cell%16*CellW+8+k%W;
                            Color32 ink=p;
                            if(style==2) ink=red?new Color32(255,137,117,255):green?new Color32(120,224,183,255):new Color32(255,225,160,255);
                            ink.a=opacity;
                            colors[dst]=ink;
                        }
                    }
                }
                for(int y=1900;y<Size;y++) for(int x=1900;x<Size;x++) colors[y*Size+x]=new Color32(255,255,255,255);
                atlas.SetPixels32(colors);
                atlas.Apply(true,true);
                return atlas;
            }
            finally
            {
                RenderTexture.active=old;
                RenderTexture.ReleaseTemporary(target);
                UnityEngine.Object.Destroy(scratch);
            }
        }
    }
}
