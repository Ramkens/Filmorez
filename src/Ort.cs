using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Filmorez
{
    /// <summary>Запуск нейросетей через ONNX Runtime (одна библиотека data\onnxruntime.dll, без .NET-обёрток и пакетов).</summary>
    public class Ort : IDisposable
    {
        // Номера функций в таблице OrtApi. Таблица только дополняется, поэтому номера не меняются от версии к версии.
        const int IErrMsg = 2, IEnv = 3, ISession = 8, IRun = 9, IOptions = 10, IArena = 19, IGraph = 23, IThreads = 24, ITensor = 49, IData = 51, IDimN = 61, IDims = 62, IShape = 65, IMem = 69, RStatus = 93, RSession = 95, RValue = 96, RShape = 99, ROptions = 100;
        const uint Api = 17;

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryExW(string p, IntPtr f, uint flags);
        [DllImport("kernel32", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr h, string n);
        [DllImport("libc.so.6")] static extern IntPtr dlopen(string p, int f);
        [DllImport("libc.so.6")] static extern IntPtr dlsym(IntPtr h, string n);

        delegate IntPtr FBase(); delegate IntPtr FGetApi(uint v); delegate IntPtr FMsg(IntPtr st); delegate void FRel(IntPtr p);
        delegate IntPtr FEnv(int level, byte[] id, out IntPtr env); delegate IntPtr FOut(out IntPtr p); delegate IntPtr FP(IntPtr p); delegate IntPtr FInt(IntPtr p, int v);
        delegate IntPtr FSession(IntPtr env, IntPtr data, UIntPtr n, IntPtr opt, out IntPtr s);
        delegate IntPtr FMem(int alloc, int type, out IntPtr m);
        delegate IntPtr FTensor(IntPtr mem, IntPtr data, UIntPtr bytes, long[] shape, UIntPtr dims, int type, out IntPtr v);
        delegate IntPtr FRun(IntPtr s, IntPtr opt, IntPtr[] inN, IntPtr[] inV, UIntPtr nIn, IntPtr[] outN, UIntPtr nOut, IntPtr[] outV);
        delegate IntPtr FGet(IntPtr v, out IntPtr r); delegate IntPtr FCount(IntPtr v, out UIntPtr n); delegate IntPtr FDims(IntPtr v, long[] d, UIntPtr n);

        static IntPtr _api, _env, _mem; static bool _tried; static readonly object Lock = new object();
        static T F<T>(int i) where T : class { return Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(_api, i * IntPtr.Size), typeof(T)) as T; }
        static void Ok(IntPtr st)
        {
            if (st == IntPtr.Zero) return;
            string m = Marshal.PtrToStringAnsi(F<FMsg>(IErrMsg)(st)); F<FRel>(RStatus)(st); throw new Exception("нейросеть: " + m);
        }

        /// <summary>false - библиотека не загрузилась; программа работает без новых проверок и пишет об этом в журнал.</summary>
        public static bool Ready
        {
            get
            {
                lock (Lock)
                {
                    if (_tried) return _api != IntPtr.Zero;
                    _tried = true;
                    try
                    {
                        string p = Path.Combine(Path.Combine(Tools.AppDir, "data"), Tools.Windows ? "onnxruntime.dll" : "libonnxruntime.so");
                        if (!File.Exists(p)) throw new Exception("нет файла " + p);
                        // полный путь важен: в Windows 11 есть своя старая onnxruntime.dll
                        IntPtr h = Tools.Windows ? LoadLibraryExW(p, IntPtr.Zero, 8) : dlopen(p, 2);
                        if (h == IntPtr.Zero) throw new Exception(Tools.Windows ? "ошибка " + Marshal.GetLastWin32Error() + ". Обычно помогает Visual C++ Redistributable x64: https://aka.ms/vs/17/release/vc_redist.x64.exe" : "dlopen");
                        IntPtr f = Tools.Windows ? GetProcAddress(h, "OrtGetApiBase") : dlsym(h, "OrtGetApiBase");
                        IntPtr b = ((FBase)Marshal.GetDelegateForFunctionPointer(f, typeof(FBase)))();
                        _api = ((FGetApi)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(b), typeof(FGetApi)))(Api);
                        if (_api == IntPtr.Zero) throw new Exception("библиотека слишком старая");
                        Ok(F<FEnv>(IEnv)(3, Z("filmorez"), out _env)); Ok(F<FMem>(IMem)(1, 0, out _mem));
                    }
                    catch (Exception e) { _api = IntPtr.Zero; Log.W("Поиск музыки, рекламы и запрещённого выключен: ONNX Runtime не загрузился (" + e.Message + ")"); }
                    return _api != IntPtr.Zero;
                }
            }
        }

        static byte[] Z(string s) { return Encoding.UTF8.GetBytes(s + "\0"); }

        public class In { public string Name; public Array Data; public long[] Shape; public In(string n, Array d, params long[] s) { Name = n; Data = d; Shape = s; } }

        IntPtr _s; GCHandle _model; readonly IntPtr[] _outN; readonly Dictionary<string, IntPtr> _names = new Dictionary<string, IntPtr>(); readonly FRun _run;

        public Ort(string file, int threads, params string[] outputs)
        {
            if (!Ready) throw new Exception("ONNX Runtime не загружен");
            byte[] b = File.ReadAllBytes(file); _model = GCHandle.Alloc(b, GCHandleType.Pinned); IntPtr o; Ok(F<FOut>(IOptions)(out o));
            try
            {
                Ok(F<FInt>(IThreads)(o, Math.Max(1, threads))); Ok(F<FInt>(IGraph)(o, 99)); Ok(F<FP>(IArena)(o));
                Ok(F<FSession>(ISession)(_env, _model.AddrOfPinnedObject(), (UIntPtr)(ulong)b.Length, o, out _s));
            }
            finally { F<FRel>(ROptions)(o); _model.Free(); }        // модель уже скопирована внутрь
            _outN = Array.ConvertAll(outputs, delegate(string n) { return Name(n); }); _run = F<FRun>(IRun);
        }

        IntPtr Name(string n) { IntPtr p; if (!_names.TryGetValue(n, out p)) { byte[] b = Z(n); p = Marshal.AllocHGlobal(b.Length); Marshal.Copy(b, 0, p, b.Length); _names[n] = p; } return p; }

        public Tensor[] Run(params In[] inputs)
        {
            int n = inputs.Length; var h = new GCHandle[n]; var v = new IntPtr[n]; var names = new IntPtr[n]; var r = new IntPtr[_outN.Length];
            try
            {
                for (int i = 0; i < n; i++)
                {
                    In q = inputs[i]; bool fl = q.Data is float[]; names[i] = Name(q.Name); h[i] = GCHandle.Alloc(q.Data, GCHandleType.Pinned);
                    Ok(F<FTensor>(ITensor)(_mem, h[i].AddrOfPinnedObject(), (UIntPtr)(ulong)((long)q.Data.Length * (fl ? 4 : 8)), q.Shape, (UIntPtr)(uint)q.Shape.Length, fl ? 1 : 7, out v[i]));
                }
                Ok(_run(_s, IntPtr.Zero, names, v, (UIntPtr)(uint)n, _outN, (UIntPtr)(uint)r.Length, r));
                var res = new Tensor[r.Length];
                for (int i = 0; i < r.Length; i++)
                {
                    IntPtr inf, data; UIntPtr dn; Ok(F<FGet>(IShape)(r[i], out inf)); long[] d;
                    try { Ok(F<FCount>(IDimN)(inf, out dn)); d = new long[(int)dn]; Ok(F<FDims>(IDims)(inf, d, dn)); } finally { F<FRel>(RShape)(inf); }
                    res[i] = new Tensor(Array.ConvertAll(d, delegate(long x) { return (int)x; })); Ok(F<FGet>(IData)(r[i], out data)); if (res[i].D.Length > 0) Marshal.Copy(data, res[i].D, 0, res[i].D.Length);
                }
                return res;
            }
            finally { for (int i = 0; i < n; i++) { if (v[i] != IntPtr.Zero) F<FRel>(RValue)(v[i]); if (h[i].IsAllocated) h[i].Free(); } foreach (IntPtr p in r) if (p != IntPtr.Zero) F<FRel>(RValue)(p); }
        }

        public void Dispose() { if (_s != IntPtr.Zero) { F<FRel>(RSession)(_s); _s = IntPtr.Zero; } foreach (IntPtr p in _names.Values) Marshal.FreeHGlobal(p); _names.Clear(); }
    }
}
