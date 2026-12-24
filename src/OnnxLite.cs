using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Filmorez
{
    /// <summary>Крошечный исполнитель ONNX на C# (Conv, Relu, MaxPool, Resize, Add, Transpose, Reshape, Sigmoid) - ровно под YuNet. Без внешних библиотек.</summary>
    public class Tensor { public int[] S; public float[] D; public Tensor(int[] s) { S = s; int n = 1; foreach (int v in s) n *= v; D = new float[n]; } }

    public class OnnxLite
    {
        class Attr { public long I; public float F; public long[] Ints; public string Name; }
        class Node { public string Op; public List<string> In = new List<string>(), Out = new List<string>(); public Dictionary<string, Attr> A = new Dictionary<string, Attr>(); }
        readonly List<Node> _nodes = new List<Node>();
        readonly Dictionary<string, Tensor> _init = new Dictionary<string, Tensor>();
        readonly Dictionary<string, long[]> _initInt = new Dictionary<string, long[]>();
        public string InputName; public List<string> Outputs = new List<string>();

        // ---------- protobuf ----------
        static long Var(byte[] b, ref int i) { long r = 0; int s = 0; while (true) { byte c = b[i++]; r |= (long)(c & 127) << s; s += 7; if (c < 128) return r; } }
        struct Fld { public int F, W; public long V; public int Off, Len; }
        static List<Fld> Parse(byte[] b, int off, int len)
        {
            var r = new List<Fld>(); int i = off, end = off + len;
            while (i < end)
            {
                long k = Var(b, ref i); var f = new Fld { F = (int)(k >> 3), W = (int)(k & 7) };
                if (f.W == 0) f.V = Var(b, ref i);
                else if (f.W == 2) { f.Len = (int)Var(b, ref i); f.Off = i; i += f.Len; }
                else if (f.W == 5) { f.Off = i; f.Len = 4; i += 4; }
                else if (f.W == 1) { f.Off = i; f.Len = 8; i += 8; }
                r.Add(f);
            }
            return r;
        }
        static string Str(byte[] b, Fld f) { return Encoding.UTF8.GetString(b, f.Off, f.Len); }

        public static OnnxLite Load(string path)
        {
            byte[] b = File.ReadAllBytes(path); var m = new OnnxLite();
            foreach (Fld g in Parse(b, 0, b.Length)) if (g.F == 7 && g.W == 2)
                foreach (Fld f in Parse(b, g.Off, g.Len))
                {
                    if (f.F == 1) m._nodes.Add(ReadNode(b, f));
                    else if (f.F == 5) m.ReadTensor(b, f);
                    else if (f.F == 11) foreach (Fld x in Parse(b, f.Off, f.Len)) { if (x.F == 1 && m.InputName == null) m.InputName = Str(b, x); }
                    else if (f.F == 12) foreach (Fld x in Parse(b, f.Off, f.Len)) { if (x.F == 1) { m.Outputs.Add(Str(b, x)); break; } }
                }
            return m;
        }

        static Node ReadNode(byte[] b, Fld nf)
        {
            var n = new Node();
            foreach (Fld f in Parse(b, nf.Off, nf.Len))
            {
                if (f.F == 1) n.In.Add(Str(b, f)); else if (f.F == 2) n.Out.Add(Str(b, f)); else if (f.F == 4) n.Op = Str(b, f);
                else if (f.F == 5)
                {
                    var a = new Attr();
                    foreach (Fld x in Parse(b, f.Off, f.Len))
                    {
                        if (x.F == 1) a.Name = Str(b, x); else if (x.F == 3) a.I = x.V;
                        else if (x.F == 2) a.F = BitConverter.ToSingle(b, x.Off);
                        else if (x.F == 8)
                        {
                            var l = a.Ints == null ? new List<long>() : new List<long>(a.Ints);
                            if (x.W == 2) { int i = x.Off; while (i < x.Off + x.Len) l.Add(Var(b, ref i)); } else l.Add(x.V);
                            a.Ints = l.ToArray();
                        }
                    }
                    if (a.Name != null) n.A[a.Name] = a;
                }
            }
            return n;
        }

        void ReadTensor(byte[] b, Fld tf)
        {
            var dims = new List<int>(); int type = 1; string name = null; Fld? raw = null; var fl = new List<float>(); var il = new List<long>();
            foreach (Fld f in Parse(b, tf.Off, tf.Len))
            {
                if (f.F == 1) { if (f.W == 2) { int i = f.Off; while (i < f.Off + f.Len) dims.Add((int)Var(b, ref i)); } else dims.Add((int)f.V); }
                else if (f.F == 2) type = (int)f.V; else if (f.F == 8) name = Str(b, f); else if (f.F == 9) raw = f;
                else if (f.F == 4) { if (f.W == 2) for (int i = 0; i < f.Len; i += 4) fl.Add(BitConverter.ToSingle(b, f.Off + i)); else fl.Add(BitConverter.ToSingle(b, f.Off)); }
                else if (f.F == 7) { if (f.W == 2) { int i = f.Off; while (i < f.Off + f.Len) il.Add(Var(b, ref i)); } else il.Add(f.V); }
            }
            if (type == 7)
            {
                if (raw.HasValue) for (int i = 0; i < raw.Value.Len; i += 8) il.Add(BitConverter.ToInt64(b, raw.Value.Off + i));
                _initInt[name] = il.ToArray(); return;
            }
            var t = new Tensor(dims.Count == 0 ? new[] { 1 } : dims.ToArray());
            if (raw.HasValue) for (int i = 0; i < t.D.Length; i++) t.D[i] = BitConverter.ToSingle(b, raw.Value.Off + i * 4);
            else for (int i = 0; i < t.D.Length && i < fl.Count; i++) t.D[i] = fl[i];
            _init[name] = t;
        }

        // ---------- выполнение ----------
        public Dictionary<string, Tensor> Run(Tensor input)
        {
            var v = new Dictionary<string, Tensor>(_init); v[InputName] = input;
            foreach (Node n in _nodes)
            {
                Tensor o;
                switch (n.Op)
                {
                    case "Conv": o = Conv(v[n.In[0]], v[n.In[1]], n.In.Count > 2 ? v[n.In[2]] : null, n); break;
                    case "Relu": o = Map(v[n.In[0]], delegate(float x) { return x > 0 ? x : 0; }); break;
                    case "Sigmoid": o = Map(v[n.In[0]], delegate(float x) { return 1f / (1f + (float)Math.Exp(-x)); }); break;
                    case "Add": { Tensor a = v[n.In[0]], c = v[n.In[1]]; o = new Tensor(a.S); for (int i = 0; i < o.D.Length; i++) o.D[i] = a.D[i] + c.D[i % c.D.Length]; break; }
                    case "MaxPool": o = MaxPool(v[n.In[0]], n); break;
                    case "Resize": o = Resize(v, n); break;
                    case "Transpose": o = Transpose(v[n.In[0]], Array.ConvertAll(n.A["perm"].Ints, delegate(long x) { return (int)x; })); break;
                    case "Reshape": o = Reshape(v[n.In[0]], _initInt[n.In[1]]); break;
                    default: throw new Exception("ONNX: операция не поддерживается: " + n.Op);
                }
                v[n.Out[0]] = o;
            }
            return v;
        }

        static Tensor Map(Tensor x, Func<float, float> f) { var o = new Tensor(x.S); for (int i = 0; i < o.D.Length; i++) o.D[i] = f(x.D[i]); return o; }

        static int[] Ints(Node n, string k, int[] def) { Attr a; if (n.A.TryGetValue(k, out a) && a.Ints != null) return Array.ConvertAll(a.Ints, delegate(long x) { return (int)x; }); return def; }

        static Tensor Conv(Tensor x, Tensor w, Tensor bias, Node n)
        {
            int C = x.S[1], H = x.S[2], W = x.S[3], M = w.S[0], cg = w.S[1], kh = w.S[2], kw = w.S[3];
            int group = n.A.ContainsKey("group") ? (int)n.A["group"].I : 1;
            int[] st = Ints(n, "strides", new[] { 1, 1 }), pd = Ints(n, "pads", new[] { 0, 0, 0, 0 }), dl = Ints(n, "dilations", new[] { 1, 1 });
            int oh = (H + pd[0] + pd[2] - dl[0] * (kh - 1) - 1) / st[0] + 1, ow = (W + pd[1] + pd[3] - dl[1] * (kw - 1) - 1) / st[1] + 1;
            var o = new Tensor(new[] { 1, M, oh, ow });
            int mg = M / group;
            for (int m = 0; m < M; m++)
            {
                int g = m / mg; float bv = bias != null ? bias.D[m] : 0;
                int ob = m * oh * ow;
                for (int i = 0; i < oh * ow; i++) o.D[ob + i] = bv;
                for (int c = 0; c < cg; c++)
                {
                    int xb = (g * cg + c) * H * W;
                    for (int ky = 0; ky < kh; ky++)
                        for (int kx = 0; kx < kw; kx++)
                        {
                            float wv = w.D[((m * cg + c) * kh + ky) * kw + kx];
                            if (wv == 0) continue;
                            for (int oy = 0; oy < oh; oy++)
                            {
                                int iy = oy * st[0] - pd[0] + ky * dl[0]; if (iy < 0 || iy >= H) continue;
                                int xr = xb + iy * W, orow = ob + oy * ow;
                                for (int ox = 0; ox < ow; ox++)
                                {
                                    int ix = ox * st[1] - pd[1] + kx * dl[1]; if (ix < 0 || ix >= W) continue;
                                    o.D[orow + ox] += wv * x.D[xr + ix];
                                }
                            }
                        }
                }
            }
            return o;
        }

        static Tensor MaxPool(Tensor x, Node n)
        {
            int C = x.S[1], H = x.S[2], W = x.S[3];
            int[] k = Ints(n, "kernel_shape", new[] { 2, 2 }), st = Ints(n, "strides", k), pd = Ints(n, "pads", new[] { 0, 0, 0, 0 });
            int oh = (H + pd[0] + pd[2] - k[0]) / st[0] + 1, ow = (W + pd[1] + pd[3] - k[1]) / st[1] + 1;
            var o = new Tensor(new[] { 1, C, oh, ow });
            for (int c = 0; c < C; c++)
                for (int oy = 0; oy < oh; oy++)
                    for (int ox = 0; ox < ow; ox++)
                    {
                        float best = float.NegativeInfinity;
                        for (int ky = 0; ky < k[0]; ky++) for (int kx = 0; kx < k[1]; kx++)
                            { int iy = oy * st[0] - pd[0] + ky, ix = ox * st[1] - pd[1] + kx; if (iy >= 0 && iy < H && ix >= 0 && ix < W) best = Math.Max(best, x.D[(c * H + iy) * W + ix]); }
                        o.D[(c * oh + oy) * ow + ox] = best;
                    }
            return o;
        }

        static Tensor Resize(Dictionary<string, Tensor> v, Node n)
        {
            Tensor x = v[n.In[0]]; int C = x.S[1], H = x.S[2], W = x.S[3]; int oh, ow;
            if (n.In.Count > 3 && n.In[3].Length > 0 && v.ContainsKey(n.In[3])) { oh = (int)v[n.In[3]].D[2]; ow = (int)v[n.In[3]].D[3]; }
            else { Tensor sc = v[n.In[2]]; oh = (int)Math.Floor(H * sc.D[2]); ow = (int)Math.Floor(W * sc.D[3]); }
            var o = new Tensor(new[] { 1, C, oh, ow });
            for (int c = 0; c < C; c++)
                for (int y = 0; y < oh; y++)
                    for (int xx = 0; xx < ow; xx++)
                        o.D[(c * oh + y) * ow + xx] = x.D[(c * H + y * H / oh) * W + xx * W / ow];
            return o;
        }

        static Tensor Transpose(Tensor x, int[] perm)
        {
            int r = x.S.Length; var os = new int[r]; for (int i = 0; i < r; i++) os[i] = x.S[perm[i]];
            var o = new Tensor(os); var stride = new int[r]; int s = 1; for (int i = r - 1; i >= 0; i--) { stride[i] = s; s *= x.S[i]; }
            var idx = new int[r];
            for (int p = 0; p < o.D.Length; p++)
            {
                int src = 0; for (int i = 0; i < r; i++) src += idx[i] * stride[perm[i]];
                o.D[p] = x.D[src];
                for (int i = r - 1; i >= 0; i--) { if (++idx[i] < os[i]) break; idx[i] = 0; }
            }
            return o;
        }

        static Tensor Reshape(Tensor x, long[] shape)
        {
            var s = new int[shape.Length]; int known = 1, neg = -1;
            for (int i = 0; i < s.Length; i++) { s[i] = shape[i] == 0 ? x.S[i] : (int)shape[i]; if (s[i] == -1) neg = i; else known *= s[i]; }
            if (neg >= 0) s[neg] = x.D.Length / known;
            return new Tensor(s) { D = x.D };
        }
    }
}
