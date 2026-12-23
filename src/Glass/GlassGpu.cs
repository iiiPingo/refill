using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace Refill
{
    // Direct3D 11, DirectComposition and Windows.Graphics.Capture without a package: a COM object is a pointer to a table of
    // functions, and the slot numbers are the order the methods have in Windows' own headers.
    static unsafe class Ptr
    {
        public static void* At(IntPtr o, int slot) => (*(void***)o)[slot];
        public static void Ok(int hr, string what) { if (hr < 0) throw new InvalidOperationException(what + " failed (0x" + hr.ToString("X8") + ")"); }
        public static void Free(ref IntPtr o) { if (o != IntPtr.Zero) { Marshal.Release(o); o = IntPtr.Zero; } }
        public static bool As(IntPtr o, string iid, out IntPtr got) { var id = new Guid(iid); return Marshal.QueryInterface(o, ref id, out got) >= 0; }
        public static IntPtr Need(IntPtr o, string iid) { if (!As(o, iid, out var got)) throw new InvalidOperationException("no interface " + iid); return got; }

        [DllImport("d3d11.dll")] public static extern int D3D11CreateDevice(IntPtr adapter, int driver, IntPtr software, uint flags, int[] levels, int count, int sdk, out IntPtr device, out int level, out IntPtr context);
        [DllImport("d3d11.dll")] public static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgi, out IntPtr inspectable);
        [DllImport("dcomp.dll")] public static extern int DCompositionCreateDevice(IntPtr dxgi, ref Guid iid, out IntPtr device);
        [DllImport("d3dcompiler_47.dll")] public static extern int D3DCompile(byte[] text, IntPtr size, IntPtr name, IntPtr defines, IntPtr include, [MarshalAs(UnmanagedType.LPStr)] string entry, [MarshalAs(UnmanagedType.LPStr)] string target, uint flags, uint flags2, out IntPtr code, out IntPtr errors);
        [DllImport("combase.dll", CharSet = CharSet.Unicode)] static extern int WindowsCreateString(string s, int n, out IntPtr h);
        [DllImport("combase.dll")] static extern int WindowsDeleteString(IntPtr h);
        [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr name, ref Guid iid, out IntPtr factory);

        // the factory of a Windows runtime class (the caller's thread already has COM)
        public static IntPtr Factory(string name, string iid)
        {
            Ok(WindowsCreateString(name, name.Length, out var h), "string");
            try { var id = new Guid(iid); Ok(RoGetActivationFactory(h, ref id, out var f), name); return f; }
            finally { WindowsDeleteString(h); }
        }
    }

    // a texture on the graphics card
    sealed class GlassTex : IDisposable
    {
        public IntPtr Res, View, Target;
        public int W, H;
        public void Dispose() { Ptr.Free(ref View); Ptr.Free(ref Target); Ptr.Free(ref Res); }
    }

    // The graphics card, shared by every window of Refill. Everything small (words, icons, buttons, knobs) is drawn as one
    // batch of rectangles with a single call, so a page full of rows costs the processor next to nothing.
    sealed unsafe class GlassGpu : IDisposable
    {
        public const int Vecs = 4096, Head = 8;      // the numbers a shader can see: 4096 groups of four
        public const int SpriteStep = 5, DropStep = 4, PaneStep = 2;
        public readonly float[] C = new float[Vecs * 4];
        IntPtr dev, ctx, vsFull, vsSprite, vsDrop, sampler, over, consts;
        IntPtr psFill, psPicture, psBlur, psGlass, psSprite, psDrop, psPut;
        public IntPtr Dxgi;
        public bool Software { get; private set; }

        [StructLayout(LayoutKind.Sequential)] struct TexDesc { public uint W, H, Mips, Count, Format, Samples, Quality, Usage, Bind, Cpu, Misc; }
        [StructLayout(LayoutKind.Sequential)] struct BufDesc { public uint Size, Usage, Bind, Cpu, Misc, Stride; }
        [StructLayout(LayoutKind.Sequential)] struct SamplerDesc { public uint Filter, U, V, W; public float Bias; public uint Aniso, Compare; public float B0, B1, B2, B3, Min, Max; }
        [StructLayout(LayoutKind.Sequential)] struct View4 { public float X, Y, W, H, Near, Far; }
        [StructLayout(LayoutKind.Sequential)] struct Map4 { public IntPtr Data; public uint Row, Depth; }
        [StructLayout(LayoutKind.Sequential)] public struct Box { public uint L, T, Front, R, B, Back; }

        // c0: picture width, height, pixels per unit, how many. c1: the flat colour, 1 when there is no glass.
        // c2: melt distance, clarity, how solid. c3: blur step, half size. c4: clip. c5: fade at the top, fade at the foot. c6: strength
        const string Common = @"
cbuffer B:register(b0){float4 c[4096];}
Texture2D A:register(t0);Texture2D Bt:register(t1);SamplerState s0:register(s0);
float sd(float2 q,float2 h,float r){q=abs(q)-h+r;return length(max(q,0))+min(max(q.x,q.y),0)-r;}
float rim(float2 n,float d,float w){float e=exp(-pow(abs((d+w)/w),2));float2 L=normalize(float2(-.55,-.83));float k=dot(n,L);return e*(.09+.66*pow(max(k,0),2)+.42*pow(max(-k,0),3));}
struct V{float4 P:SV_Position;float2 q:TEXCOORD0;nointerpolation uint i:TEXCOORD1;};
float4 place(float2 px){return float4(px/c[0].xy*float2(2,-2)+float2(-1,1),0,1);}
float inside(float2 p,float4 k){return saturate(min(min(p.x-k.x,k.z-p.x),min(p.y-k.y,k.w-p.y))+.5);}
";
        const string FullVs = Common + "V main(uint v:SV_VertexID){V o;o.q=float2(v==1?2:0,v==2?2:0);o.P=float4(o.q.x*2-1,1-o.q.y*2,0,1);o.i=0;return o;}";
        // each piece is a strip of four corners, one pixel wider than it says so its edge can be soft
        const string SpriteVs = Common + "V main(uint v:SV_VertexID,uint n:SV_InstanceID){V o;o.i=8+n*5;float4 r=c[o.i];float2 k=float2(v&1,v>>1);float2 p=r.xy-1+k*(r.zw+2);o.q=p;o.P=place(p);return o;}";
        const string DropVs = Common + "V main(uint v:SV_VertexID,uint n:SV_InstanceID){V o;o.i=8+n*4;float4 r=c[o.i];float2 k=float2(v&1,v>>1)*2-1;float2 p=(r.xy+k*(r.zw+9))*c[0].z;o.q=p;o.P=place(p);return o;}";
        const string Fill = Common + "float4 main(V v):SV_Target{return c[4];}";
        // the window's own picture (a video playing): c4 = where the stage starts in it, its size
        const string Picture = Common + "float4 main(V v):SV_Target{float2 u=(v.P.xy+c[4].xy)/c[4].zw;return any(u<0)||any(u>c[6].xy)?c[5]:float4(A.SampleLevel(s0,u,0).rgb,1);}";
        const string Blur = Common + "float4 main(V v):SV_Target{float2 u=v.P.xy/c[3].zw;float3 k=0;float w=0;for(int i=-7;i<=7;i++){float g=exp(-float(i*i)/18.);k+=A.SampleLevel(s0,u+c[3].xy*i,0).rgb*g;w+=g;}return float4(k/w,1);}";
        const string Glass = Common + @"
float fld(float2 p,out float al){float d=1e4,g=0,w=1e-9;int N=(int)c[0].w;
 [loop]for(int i=0;i<N;i++){float4 a=c[8+i*2],b=c[9+i*2];float e=sd(p-a.xy,a.zw,b.x);
  float f=exp(-min(max(e,0),70)/4);g=max(g,b.y*f);w=max(w,f);
  float K=c[2].x;float h=max(K-abs(d-e),0)/max(K,.001);float u=max(min(-d,-e),0);
  d=min(d,e)-h*h*h*K/6-u*u/(u+6);}
 al=g/w;return d;}
float4 main(V v):SV_Target{
 float S=c[0].z;float2 p=v.P.xy/S;float al,z;float4 o=0;float d=fld(p,al);
 [branch]if(d<40){
  [branch]if(d>-1){float sh=exp(-max(fld(p-float2(0,6),z),0)/13)*.3*al;o.a=sh;}
  [branch]if(d<1){
   float2 n=0;float t=clamp(1+d/26,0,1);
   [branch]if(t>0){n=float2(fld(p+float2(1,0),z)-fld(p-float2(1,0),z),fld(p+float2(0,1),z)-fld(p-float2(0,1),z));n/=max(length(n),.8);}
   float D=(1-sqrt(max(1-t*t,0)))*lerp(24,58,c[2].y);
   float2 q=(p-n*D)*S/c[0].xy;float3 g=Bt.SampleLevel(s0,q,0).rgb;float l=dot(g,float3(.21,.72,.07));
   g*=lerp(.42,.74,c[2].y)*(1-.42*l);g=lerp(g,c[1].rgb,c[2].z);
   g+=rim(n,d,1.1)*(1-c[2].z*.6)*(1-.4*c[1].w)+t*t*t*.045*(1-c[1].w);
   float k=clamp(.5-d*S,0,1)*al;o=o*(1-k)+float4(saturate(g),1)*k;}}
 return o;}";
        // rect | picture part, or numbers for a shape | colour | clip | radius, kind, strength, softness
        // kinds: 0 filled shape, 1 picture, 2 ink (one colour through a mask), 3 ring, 4 shadow, 5 light sweeping over a shape
        const string Sprite = Common + @"
float4 main(V v):SV_Target{float4 r=c[v.i],u=c[v.i+1],k=c[v.i+2],cl=c[v.i+3],m=c[v.i+4];float2 p=v.q;
 float on=inside(p,cl)*m.z;float2 h=r.zw/2,q=p-r.xy-h;int kind=(int)(m.y+.5);
 if(kind==1||kind==2){float2 t=saturate((p-r.xy)/r.zw);float4 x=A.SampleLevel(s0,u.xy+t*u.zw,0);on*=saturate(.5-sd(q,h,min(m.x,min(h.x,h.y))));return(kind==1?x:k*x.a)*on;}
 if(kind==4){float d=sd(p-u.xy,u.zw,min(m.x,min(u.z,u.w)));return k*exp(-max(d,0)/m.w)*saturate(d+1.5)*on;}
 float d=sd(q,h,min(m.x,min(h.x,h.y)));
 if(kind==3)return k*saturate(.5-abs(d+m.w/2)+m.w/2)*on;
 float s=saturate(.5-d);
 if(kind==5){float b=(p.x-r.x)+(p.y-r.y)*.35-u.x;return k*s*on*saturate(1-abs(b)/u.y);}
 return k*s*on;}";
        // a lens, a knob or the soft light: box | radius, strength, fill, shade | zoom, bend, is light | clip
        const string Drop = Common + @"
float3 all(float2 u){return A.SampleLevel(s0,u,0).rgb;}
float4 main(V v):SV_Target{float S=c[0].z;float2 p=v.q/S;float4 a=c[v.i],b=c[v.i+1],zb=c[v.i+2];float on=inside(v.q,c[v.i+3]);
 float2 q=p-a.xy;float d=sd(q,a.zw,b.x);if(d>8||on<=0)discard;
 if(zb.z>.5){float2 m=p-b.zw;float k=exp(-dot(m,m)/5200)*.2*b.y*saturate(.5-d/8)*on;return float4(k,k,k,0);}
 float4 o=0;if(d>0)o.a=exp(-d/3)*.14*b.y*saturate(b.z+zb.y*.5);
 [branch]if(d<=1){float2 n=float2(sd(q+float2(.7,0),a.zw,b.x)-sd(q-float2(.7,0),a.zw,b.x),sd(q+float2(0,.7),a.zw,b.x)-sd(q-float2(0,.7),a.zw,b.x));n/=max(length(n),1e-4);
  float E=min(a.w*.55,12);float t=clamp(1+d/E,0,1);float D=(1-sqrt(max(1-t*t,0)))*E*1.25*zb.y;
  float2 u=(a.xy+q/zb.x-n*D)*S/c[0].xy;float3 g=lerp(all(u),b.www,b.z);
  g+=rim(n,d,.95)*lerp(1,.35,b.z)*lerp(.55,1,zb.y)*(1-.75*c[1].w);float k=clamp(.5-d*S,0,1)*b.y;o=o*(1-k)+float4(saturate(g),1)*k;}
 return o*on;}";
        // a window that floats over another one (a menu, a sheet): only its own shape shows, with a soft shadow round it
        // c4 = the shape in units, c5.x = its radius, c5.y = how solid the whole of it is
        const string Put = Common + @"
float4 main(V v):SV_Target{float S=c[0].z;float2 p=v.P.xy/S,h=c[4].zw/2;float2 q=p-c[4].xy-h;float d=sd(q,h,min(c[5].x,min(h.x,h.y)));
 float k=saturate(.5-d*S);float sh=exp(-max(sd(q-float2(0,6),h,c[5].x),0)/9)*.3*(1-k);
 return float4(A.Load(int3(v.P.xy,0)).rgb*k,k+sh)*c[5].y;}";

        public GlassGpu(bool software = false)
        {
            var levels = new[] { 0xb000, 0xa100, 0xa000 };
            // no adapter named: Windows gives the one the desktop is drawn with
            int hr = software ? -1 : Ptr.D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x20, levels, 3, 7, out dev, out _, out ctx);
            if (hr < 0) { Software = true; Ptr.Ok(Ptr.D3D11CreateDevice(IntPtr.Zero, 5, IntPtr.Zero, 0x20, levels, 3, 7, out dev, out _, out ctx), "graphics device"); }
            try
            {
                Dxgi = Ptr.Need(dev, "54ec77fa-1377-44e6-8c32-88fd5f44c84c");
                if (Ptr.As(ctx, "9B7E4E00-342C-4106-A19F-4F2704F689F0", out var mt)) { ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Ptr.At(mt, 5))(mt, 1); Marshal.Release(mt); }
                vsFull = Shader(FullVs, "vs_4_0"); vsSprite = Shader(SpriteVs, "vs_4_0"); vsDrop = Shader(DropVs, "vs_4_0");
                psFill = Shader(Fill, "ps_4_0"); psPicture = Shader(Picture, "ps_4_0"); psBlur = Shader(Blur, "ps_4_0"); psGlass = Shader(Glass, "ps_4_0");
                psSprite = Shader(Sprite, "ps_4_0"); psDrop = Shader(Drop, "ps_4_0"); psPut = Shader(Put, "ps_4_0");
                IntPtr p;
                var sd = new SamplerDesc { Filter = 0x14, U = 2, V = 2, W = 2, Aniso = 1, Compare = 1, Max = float.MaxValue };   // smooth, mirrored at the edge
                Ptr.Ok(((delegate* unmanaged[Stdcall]<IntPtr, SamplerDesc*, IntPtr*, int>)Ptr.At(dev, 23))(dev, &sd, &p), "sampler"); sampler = p;
                // colour already multiplied by how solid it is: new + old x (1 - new's strength)
                uint* bd = stackalloc uint[2 + 8 * 8];
                for (int i = 0; i < 2 + 8 * 8; i++) bd[i] = 0;
                bd[2] = 1; bd[3] = 2; bd[4] = 6; bd[5] = 1; bd[6] = 2; bd[7] = 6; bd[8] = 1; bd[9] = 15;
                Ptr.Ok(((delegate* unmanaged[Stdcall]<IntPtr, uint*, IntPtr*, int>)Ptr.At(dev, 20))(dev, bd, &p), "blend"); over = p;
                var b = new BufDesc { Size = Vecs * 16, Usage = 2, Bind = 4, Cpu = 0x10000 };   // rewritten whole for each batch
                Ptr.Ok(((delegate* unmanaged[Stdcall]<IntPtr, BufDesc*, IntPtr, IntPtr*, int>)Ptr.At(dev, 3))(dev, &b, IntPtr.Zero, &p), "numbers"); consts = p;
            }
            catch { Dispose(); throw; }
        }

        IntPtr Shader(string text, string target)
        {
            var bytes = Encoding.ASCII.GetBytes(text);
            int hr = Ptr.D3DCompile(bytes, (IntPtr)bytes.Length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, "main", target, 1 << 15, 0, out var code, out var err);
            string why = "";
            if (err != IntPtr.Zero) { why = Marshal.PtrToStringAnsi(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Ptr.At(err, 3))(err)); Ptr.Free(ref err); }
            if (hr < 0) throw new InvalidOperationException("shader: " + why);
            try
            {
                var data = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Ptr.At(code, 3))(code);
                var size = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)Ptr.At(code, 4))(code);
                IntPtr s;
                Ptr.Ok(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr*, int>)Ptr.At(dev, target[0] == 'v' ? 12 : 15))(dev, data, size, IntPtr.Zero, &s), "shader");
                return s;
            }
            finally { Ptr.Free(ref code); }
        }

        public bool Lost => ((delegate* unmanaged[Stdcall]<IntPtr, int>)Ptr.At(dev, 39))(dev) != 0;

        public GlassTex Make(int w, int h, bool target)
        {
            var t = new GlassTex { W = w, H = h };
            var d = new TexDesc { W = (uint)w, H = (uint)h, Mips = 1, Count = 1, Format = 87, Samples = 1, Bind = target ? 40u : 8u };
            IntPtr p;
            Ptr.Ok(((delegate* unmanaged[Stdcall]<IntPtr, TexDesc*, IntPtr, IntPtr*, int>)Ptr.At(dev, 5))(dev, &d, IntPtr.Zero, &p), "texture"); t.Res = p;
            Ptr.Ok(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr*, int>)Ptr.At(dev, 7))(dev, t.Res, IntPtr.Zero, &p), "texture view"); t.View = p;
            if (target) { Ptr.Ok(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr*, int>)Ptr.At(dev, 9))(dev, t.Res, IntPtr.Zero, &p), "texture target"); t.Target = p; }
            return t;
        }

        // a drawn picture into its place in a texture
        public void Upload(GlassTex t, Point at, Bitmap b)
        {
            var bits = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                var box = new Box { L = (uint)at.X, T = (uint)at.Y, R = (uint)(at.X + b.Width), B = (uint)(at.Y + b.Height), Back = 1 };
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, Box*, IntPtr, uint, uint, void>)Ptr.At(ctx, 48))(ctx, t.Res, 0, &box, bits.Scan0, (uint)bits.Stride, 0);
            }
            finally { b.UnlockBits(bits); }
        }

        public void Copy(IntPtr from, Rectangle r, IntPtr to, int x, int y)
        {
            if (r.Width < 1 || r.Height < 1) return;
            var box = new Box { L = (uint)r.X, T = (uint)r.Y, R = (uint)r.Right, B = (uint)r.Bottom, Back = 1 };
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, Box*, void>)Ptr.At(ctx, 46))(ctx, to, 0, (uint)x, (uint)y, 0, from, 0, &box);
        }

        public void Clear(GlassTex t) { float* z = stackalloc float[4]; z[0] = z[1] = z[2] = z[3] = 0; ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, float*, void>)Ptr.At(ctx, 50))(ctx, t.Target, z); }

        // ------------------------------------------------------------ drawing
        void Numbers(int vecs)
        {
            Map4 m;
            Ptr.Ok(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, uint, Map4*, int>)Ptr.At(ctx, 14))(ctx, consts, 0, 4, 0, &m), "map");
            Marshal.Copy(C, 0, m.Data, Math.Min(C.Length, vecs * 4));
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Ptr.At(ctx, 15))(ctx, consts, 0);
        }

        void Aim(GlassTex to, Rectangle view, IntPtr vs, IntPtr ps, bool blend, int strip, GlassTex a, GlassTex b)
        {
            IntPtr* v = stackalloc IntPtr[2]; v[0] = v[1] = IntPtr.Zero;
            var views = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Ptr.At(ctx, 8);
            views(ctx, 0, 2, v);   // a texture can't be read and drawn on at once: let go of the last ones first
            IntPtr rt = to.Target, cb = consts, sm = sampler;
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, IntPtr, void>)Ptr.At(ctx, 33))(ctx, 1, &rt, IntPtr.Zero);
            v[0] = a?.View ?? IntPtr.Zero; v[1] = b?.View ?? IntPtr.Zero;
            views(ctx, 0, 2, v);
            var vp = new View4 { X = view.X, Y = view.Y, W = view.Width, H = view.Height, Far = 1 };
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, View4*, void>)Ptr.At(ctx, 44))(ctx, 1, &vp);
            ((delegate* unmanaged[Stdcall]<IntPtr, int, void>)Ptr.At(ctx, 24))(ctx, strip);
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, void>)Ptr.At(ctx, 11))(ctx, vs, IntPtr.Zero, 0);
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, void>)Ptr.At(ctx, 9))(ctx, ps, IntPtr.Zero, 0);
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Ptr.At(ctx, 7))(ctx, 0, 1, &cb);
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Ptr.At(ctx, 16))(ctx, 0, 1, &cb);
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Ptr.At(ctx, 10))(ctx, 0, 1, &sm);
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, float*, uint, void>)Ptr.At(ctx, 35))(ctx, blend ? over : IntPtr.Zero, null, 0xffffffff);
        }

        public enum Full { Fill, Picture, Blur, Glass, Put }
        // one shader over a rectangle of the target
        public void Run(Full what, GlassTex to, Rectangle at, bool blend, int vecs, GlassTex a = null, GlassTex b = null)
        {
            if (at.Width < 1 || at.Height < 1) return;
            Numbers(vecs);
            var ps = what == Full.Fill ? psFill : what == Full.Picture ? psPicture : what == Full.Blur ? psBlur : what == Full.Glass ? psGlass : psPut;
            Aim(to, at, vsFull, ps, blend, 4, a, b);
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, void>)Ptr.At(ctx, 13))(ctx, 3, 0);
        }

        // many small pieces in one call
        public void Many(bool drops, GlassTex to, int count, GlassTex a, GlassTex b)
        {
            if (count < 1) return;
            Numbers(Head + count * (drops ? DropStep : SpriteStep));
            Aim(to, new Rectangle(0, 0, to.W, to.H), drops ? vsDrop : vsSprite, drops ? psDrop : psSprite, true, 5, a, b);
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, uint, void>)Ptr.At(ctx, 21))(ctx, 4, (uint)count, 0, 0);
        }

        // back to the processor: slow, only for checking what was drawn
        public Bitmap Read(GlassTex t, Rectangle r)
        {
            var d = new TexDesc { W = (uint)r.Width, H = (uint)r.Height, Mips = 1, Count = 1, Format = 87, Samples = 1, Usage = 3, Cpu = 0x20000 };
            IntPtr p;
            Ptr.Ok(((delegate* unmanaged[Stdcall]<IntPtr, TexDesc*, IntPtr, IntPtr*, int>)Ptr.At(dev, 5))(dev, &d, IntPtr.Zero, &p), "read back");
            try
            {
                Copy(t.Res, r, p, 0, 0);
                Map4 m;
                Ptr.Ok(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, uint, Map4*, int>)Ptr.At(ctx, 14))(ctx, p, 0, 1, 0, &m), "map");
                var b = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppPArgb);
                var bits = b.LockBits(new Rectangle(0, 0, r.Width, r.Height), ImageLockMode.WriteOnly, b.PixelFormat);
                for (int y = 0; y < r.Height; y++) Buffer.MemoryCopy((byte*)m.Data + y * m.Row, (byte*)bits.Scan0 + y * bits.Stride, bits.Stride, r.Width * 4);
                b.UnlockBits(bits);
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Ptr.At(ctx, 15))(ctx, p, 0);
                return b;
            }
            finally { Ptr.Free(ref p); }
        }

        public void Dispose()
        {
            Ptr.Free(ref consts); Ptr.Free(ref over); Ptr.Free(ref sampler);
            Ptr.Free(ref psFill); Ptr.Free(ref psPicture); Ptr.Free(ref psBlur); Ptr.Free(ref psGlass); Ptr.Free(ref psSprite); Ptr.Free(ref psDrop); Ptr.Free(ref psPut);
            Ptr.Free(ref vsFull); Ptr.Free(ref vsSprite); Ptr.Free(ref vsDrop); Ptr.Free(ref Dxgi); Ptr.Free(ref ctx); Ptr.Free(ref dev);
        }
    }

    // What a window really shows under the glass, live and without leaving the graphics card (Windows.Graphics.Capture). Refill
    // draws its own pages on the stage, so this is only on while something else plays in the window: a video.
    sealed unsafe class GlassCapture : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)] struct SizeI { public int W, H; }
        [StructLayout(LayoutKind.Sequential)] struct RectI { public int L, T, R, B; }
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out RectI r, int n);
        const string Borderless = "F2CDD966-22AE-5EA1-9596-3A289344C3BE", NoCursor = "2C39AE40-7D2E-5044-804E-8B6799D4CF9E";

        readonly GlassGpu gpu;
        readonly IntPtr window;
        IntPtr winrt, item, pool, session;
        SizeI size;
        public GlassTex Picture;
        public Point Origin;      // where the picture's corner is on the screen

        public GlassCapture(GlassGpu gpu, IntPtr window)
        {
            this.gpu = gpu; this.window = window;
            try
            {
                Ptr.Ok(Ptr.CreateDirect3D11DeviceFromDXGIDevice(gpu.Dxgi, out var insp), "capture device");
                try { winrt = Ptr.Need(insp, "A37624AB-8D5F-4650-9D3E-9EAE3D9BC670"); } finally { Marshal.Release(insp); }
                IntPtr p;
                var make = Ptr.Factory("Windows.Graphics.Capture.GraphicsCaptureItem", "3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
                try { var id = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760"); Ptr.Ok(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)Ptr.At(make, 3))(make, window, &id, &p), "capture item"); item = p; }
                finally { Marshal.Release(make); }
                SizeI z; Ptr.Ok(((delegate* unmanaged[Stdcall]<IntPtr, SizeI*, int>)Ptr.At(item, 7))(item, &z), "capture size");
                size = new SizeI { W = Math.Max(1, z.W), H = Math.Max(1, z.H) };
                var pools = Ptr.Factory("Windows.Graphics.Capture.Direct3D11CaptureFramePool", "589B103F-6BBC-5DF5-A991-02E28B3B66D5");
                try { Ptr.Ok(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, int, SizeI, IntPtr*, int>)Ptr.At(pools, 6))(pools, winrt, 87, 2, size, &p), "capture pool"); pool = p; }
                finally { Marshal.Release(pools); }
                Ptr.Ok(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)Ptr.At(pool, 10))(pool, item, &p), "capture session"); session = p;
                // Windows 10 can't leave out the yellow frame round a captured window: no capture there
                if (!Turn(Borderless, false)) throw new InvalidOperationException("capture would show a frame");
                Turn(NoCursor, false);
                Ptr.Ok(((delegate* unmanaged[Stdcall]<IntPtr, int>)Ptr.At(session, 6))(session), "capture start");
            }
            catch { Dispose(); throw; }
        }

        bool Turn(string iid, bool on)
        {
            if (!Ptr.As(session, iid, out var s)) return false;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, byte, int>)Ptr.At(s, 7))(s, on ? (byte)1 : (byte)0);
            Marshal.Release(s);
            return hr >= 0;
        }

        // takes the newest picture; false when nothing changed since the last one
        public bool Update()
        {
            IntPtr last = IntPtr.Zero;
            while (true)
            {
                IntPtr f;
                if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Ptr.At(pool, 7))(pool, &f) < 0 || f == IntPtr.Zero) break;
                Shut(ref last); last = f;
            }
            if (last == IntPtr.Zero) return false;
            SizeI now;
            try
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, SizeI*, int>)Ptr.At(last, 8))(last, &now);
                IntPtr surf; ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Ptr.At(last, 6))(last, &surf);
                if (surf != IntPtr.Zero)
                {
                    var access = Ptr.Need(surf, "A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"); Marshal.Release(surf);
                    var id = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c"); IntPtr t;
                    int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Ptr.At(access, 3))(access, &id, &t); Marshal.Release(access);
                    int w = Math.Min(size.W, now.W), h = Math.Min(size.H, now.H);
                    if (hr >= 0)
                    {
                        if (w > 0 && h > 0)
                        {
                            if (Picture == null || Picture.W != w || Picture.H != h) { Picture?.Dispose(); Picture = gpu.Make(w, h, false); }
                            gpu.Copy(t, new Rectangle(0, 0, w, h), Picture.Res, 0, 0);
                        }
                        Marshal.Release(t);
                    }
                }
            }
            finally { Shut(ref last); }
            if (now.W > 0 && now.H > 0 && (now.W != size.W || now.H != size.H))
            {
                size = now;
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, int, SizeI, int>)Ptr.At(pool, 6))(pool, winrt, 87, 2, size);
            }
            if (DwmGetWindowAttribute(window, 9, out var r, 16) >= 0) Origin = new Point(r.L, r.T);
            return true;
        }

        // the Windows runtime wants its things closed, not only let go
        static void Shut(ref IntPtr o)
        {
            if (o == IntPtr.Zero) return;
            if (Ptr.As(o, "30D5A829-7FA4-4026-83BB-D75BAE4EA99E", out var c)) { ((delegate* unmanaged[Stdcall]<IntPtr, int>)Ptr.At(c, 6))(c); Marshal.Release(c); }
            Ptr.Free(ref o);
        }

        public void Dispose() { Shut(ref session); Shut(ref pool); Ptr.Free(ref item); Ptr.Free(ref winrt); Picture?.Dispose(); Picture = null; }
    }
}
