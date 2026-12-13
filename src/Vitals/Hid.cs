using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Vitals
{
    /// <summary>Uma coleção HID de um aparelho USB (um receptor sem fio tem várias).</summary>
    public sealed class HidColl
    {
        public string Path;          // \\?\hid#vid_046d&pid_c547&mi_02&col01#...
        public ushort Vid, Pid;
        public int Interface = -1;   // número do "mi_XX", -1 se não tiver
        public ushort UsagePage, Usage;
        public int InLen, OutLen, FeatLen;
        public string Product;

        /// <summary>O mesmo aparelho físico (as coleções diferem só no "&colNN").</summary>
        public string DeviceKey
        {
            get
            {
                var p = Path.ToLowerInvariant();
                p = Regex.Replace(p, "&col[0-9a-f]{2}", "");
                var parts = p.Split('#');
                if (parts.Length < 3) return p;
                var inst = parts[2];
                int amp = inst.LastIndexOf('&');
                if (amp > 0) inst = inst.Substring(0, amp);
                return parts[1] + "#" + inst;
            }
        }
    }

    /// <summary>Lista e conversa com aparelhos HID (receptores USB sem fio).</summary>
    public static class Hid
    {
        /// <summary>Todas as coleções HID USB presentes (as do Bluetooth ficam de fora: elas não têm "vid_").</summary>
        public static List<HidColl> Enumerate()
        {
            var res = new List<HidColl>();
            HidD_GetHidGuid(out Guid hid);
            IntPtr set = SetupDiGetClassDevsW(ref hid, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (set == new IntPtr(-1)) return res;
            try
            {
                var ifd = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hid, i, ref ifd); i++)
                {
                    SetupDiGetDeviceInterfaceDetailW(set, ref ifd, IntPtr.Zero, 0, out int need, IntPtr.Zero);
                    if (need <= 0) continue;
                    IntPtr detail = Marshal.AllocHGlobal(need);
                    string path;
                    try
                    {
                        Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                        if (!SetupDiGetDeviceInterfaceDetailW(set, ref ifd, detail, need, out _, IntPtr.Zero)) continue;
                        path = Marshal.PtrToStringUni(detail + 4);
                    }
                    finally { Marshal.FreeHGlobal(detail); }

                    var m = Regex.Match(path.ToLowerInvariant(), "vid_([0-9a-f]{4})&pid_([0-9a-f]{4})(?:&mi_([0-9a-f]{2}))?");
                    if (!m.Success) continue;
                    var c = new HidColl
                    {
                        Path = path,
                        Vid = Convert.ToUInt16(m.Groups[1].Value, 16),
                        Pid = Convert.ToUInt16(m.Groups[2].Value, 16),
                        Interface = m.Groups[3].Success ? Convert.ToInt32(m.Groups[3].Value, 16) : -1,
                    };
                    if (!ReadCaps(c)) continue;
                    res.Add(c);
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return res;
        }

        static bool ReadCaps(HidColl c)
        {
            using var h = CreateFileW(c.Path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h.IsInvalid) return false;
            if (!HidD_GetPreparsedData(h, out IntPtr pp)) return false;
            try
            {
                if (HidP_GetCaps(pp, out HIDP_CAPS caps) != HIDP_STATUS_SUCCESS) return false;
                c.UsagePage = caps.UsagePage; c.Usage = caps.Usage;
                c.InLen = caps.InputReportByteLength; c.OutLen = caps.OutputReportByteLength; c.FeatLen = caps.FeatureReportByteLength;
            }
            finally { HidD_FreePreparsedData(pp); }
            var sb = new StringBuilder(128);
            if (HidD_GetProductString(h, sb, 256)) c.Product = sb.ToString().Trim();
            return true;
        }

        // ---------- leitura de valores padrão (Generic Device Controls / Battery System) ----------

        /// <summary>
        /// Procura um valor de bateria padrão do HID (página 06 "Battery Strength" ou página 85
        /// "carga relativa/restante") nos relatórios de recurso ou de entrada. Devolve -1 se não tiver.
        /// </summary>
        public static int ReadStandardBattery(HidColl c)
        {
            using var h = CreateFileW(c.Path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h.IsInvalid) return -1;
            if (!HidD_GetPreparsedData(h, out IntPtr pp)) return -1;
            try
            {
                foreach (int type in new[] { 2, 0 }) // recurso, depois entrada
                {
                    int len = type == 2 ? c.FeatLen : c.InLen;
                    if (len <= 0) continue;
                    ushort n = 64;
                    IntPtr caps = Marshal.AllocHGlobal(72 * n);
                    try
                    {
                        if (HidP_GetValueCaps(type, caps, ref n, pp) != HIDP_STATUS_SUCCESS) continue;
                        for (int i = 0; i < n; i++)
                        {
                            IntPtr v = caps + i * 72;
                            ushort page = (ushort)Marshal.ReadInt16(v, 0);
                            byte reportId = Marshal.ReadByte(v, 2);
                            ushort link = (ushort)Marshal.ReadInt16(v, 6);
                            bool isRange = Marshal.ReadByte(v, 12) != 0;
                            int logMax = Marshal.ReadInt32(v, 44);
                            ushort usage = (ushort)Marshal.ReadInt16(v, 56);
                            if (isRange) continue;
                            bool battery = (page == 0x06 && usage == 0x20) || (page == 0x85 && (usage == 0x64 || usage == 0x65 || usage == 0x66));
                            if (!battery) continue;
                            var buf = new byte[len];
                            buf[0] = reportId;
                            bool ok = type == 2 ? HidD_GetFeature(h, buf, len) : HidD_GetInputReport(h, buf, len);
                            if (!ok) continue;
                            if (HidP_GetUsageValue(type, page, link, usage, out uint val, pp, buf, (uint)len) != HIDP_STATUS_SUCCESS) continue;
                            int max = logMax > 0 ? logMax : 100;
                            if (val > max) continue;
                            return (int)Math.Round(val * 100.0 / max);
                        }
                    }
                    finally { Marshal.FreeHGlobal(caps); }
                }
            }
            finally { HidD_FreePreparsedData(pp); }
            return -1;
        }

        public static bool GetFeature(HidColl c, byte[] buf)
        {
            using var h = CreateFileW(c.Path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            return !h.IsInvalid && HidD_GetFeature(h, buf, buf.Length);
        }

        public static bool SetFeature(HidColl c, byte[] buf)
        {
            using var h = CreateFileW(c.Path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            return !h.IsInvalid && HidD_SetFeature(h, buf, buf.Length);
        }

        // ---------- P/Invoke ----------

        internal const uint DIGCF_PRESENT = 0x2, DIGCF_DEVICEINTERFACE = 0x10;
        internal const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000, FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3;
        internal const uint FILE_FLAG_OVERLAPPED = 0x40000000;
        const int HIDP_STATUS_SUCCESS = 0x00110000;

        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public uint Flags; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        struct HIDP_CAPS
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices,
                NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices,
                NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
        }

        [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr pp);
        [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr pp);
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr pp, out HIDP_CAPS caps);
        [DllImport("hid.dll")] static extern int HidP_GetValueCaps(int type, IntPtr caps, ref ushort len, IntPtr pp);
        [DllImport("hid.dll")] static extern int HidP_GetUsageValue(int type, ushort page, ushort link, ushort usage, out uint value, IntPtr pp, byte[] report, uint len);
        [DllImport("hid.dll", CharSet = CharSet.Unicode)] static extern bool HidD_GetProductString(SafeFileHandle h, StringBuilder buf, int len);
        [DllImport("hid.dll")] static extern bool HidD_GetFeature(SafeFileHandle h, byte[] buf, int len);
        [DllImport("hid.dll")] static extern bool HidD_SetFeature(SafeFileHandle h, byte[] buf, int len);
        [DllImport("hid.dll")] static extern bool HidD_GetInputReport(SafeFileHandle h, byte[] buf, int len);
        [DllImport("hid.dll")] internal static extern bool HidD_FlushQueue(SafeFileHandle h);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, string enumerator, IntPtr hwnd, uint flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr di, ref Guid g, uint index, ref SP_DEVICE_INTERFACE_DATA ifd);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref SP_DEVICE_INTERFACE_DATA ifd, IntPtr detail, int size, out int required, IntPtr di);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    }

    /// <summary>
    /// Canal de conversa com uma coleção HID: escreve um relatório e espera respostas com prazo.
    /// Usa E/S assíncrona do Windows para nunca travar esperando um aparelho que não responde.
    /// </summary>
    public sealed class HidChannel : IDisposable
    {
        readonly SafeFileHandle _h;
        readonly int _inLen, _outLen;
        readonly IntPtr _buf, _ovl;
        readonly IntPtr _event;
        bool _disposed;

        HidChannel(SafeFileHandle h, int inLen, int outLen)
        {
            _h = h; _inLen = Math.Max(inLen, 1); _outLen = outLen;
            _buf = Marshal.AllocHGlobal(Math.Max(_inLen, _outLen) + 8);
            _ovl = Marshal.AllocHGlobal(Marshal.SizeOf<NativeOverlapped>());
            _event = CreateEventW(IntPtr.Zero, true, false, null);
        }

        public static HidChannel Open(HidColl c)
        {
            var h = Hid.CreateFileW(c.Path, Hid.GENERIC_READ | Hid.GENERIC_WRITE, Hid.FILE_SHARE_READ | Hid.FILE_SHARE_WRITE,
                IntPtr.Zero, Hid.OPEN_EXISTING, Hid.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
            if (h.IsInvalid) return null;
            return new HidChannel(h, c.InLen, c.OutLen);
        }

        public bool CanWrite => _outLen > 0;
        public void Flush() { try { Hid.HidD_FlushQueue(_h); } catch { } }

        void ResetOverlapped()
        {
            var o = new NativeOverlapped { EventHandle = _event };
            Marshal.StructureToPtr(o, _ovl, false);
            ResetEvent(_event);
        }

        /// <summary>Escreve um relatório de saída (o primeiro byte é o número do relatório).</summary>
        public bool Write(params byte[] data)
        {
            if (_outLen <= 0) return false;
            var full = new byte[_outLen];
            Array.Copy(data, full, Math.Min(data.Length, _outLen));
            Marshal.Copy(full, 0, _buf, _outLen);
            ResetOverlapped();
            if (!WriteFile(_h, _buf, _outLen, IntPtr.Zero, _ovl))
            {
                if (Marshal.GetLastWin32Error() != 997) return false; // ERROR_IO_PENDING
                if (WaitForSingleObject(_event, 1000) != 0) { CancelIoEx(_h, _ovl); GetOverlappedResult(_h, _ovl, out _, true); return false; }
            }
            return GetOverlappedResult(_h, _ovl, out int n, false) && n > 0;
        }

        /// <summary>Lê o próximo relatório de entrada, ou null se nada chegar no prazo.</summary>
        public byte[] Read(int timeoutMs)
        {
            ResetOverlapped();
            if (!ReadFile(_h, _buf, _inLen, IntPtr.Zero, _ovl))
            {
                if (Marshal.GetLastWin32Error() != 997) return null;
                if (WaitForSingleObject(_event, (uint)Math.Max(1, timeoutMs)) != 0)
                {
                    CancelIoEx(_h, _ovl);
                    GetOverlappedResult(_h, _ovl, out _, true);
                    return null;
                }
            }
            if (!GetOverlappedResult(_h, _ovl, out int n, false) || n <= 0) return null;
            var r = new byte[n];
            Marshal.Copy(_buf, r, 0, n);
            // como o hidapi: o byte 0 "sem número de relatório" sai da frente
            if (r[0] == 0) r = r.AsSpan(1).ToArray();
            return r;
        }

        /// <summary>Escreve e espera a primeira resposta aceita por <paramref name="match"/>.</summary>
        public byte[] Query(byte[] req, int timeoutMs, Func<byte[], bool> match)
        {
            if (!Write(req)) return null;
            return WaitFor(timeoutMs, match);
        }

        public byte[] WaitFor(int timeoutMs, Func<byte[], bool> match)
        {
            var end = Environment.TickCount64 + timeoutMs;
            while (true)
            {
                long left = end - Environment.TickCount64;
                if (left <= 0) return null;
                var r = Read((int)left);
                if (r == null) return null;
                if (match(r)) return r;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { CancelIoEx(_h, IntPtr.Zero); } catch { }
            _h.Dispose();
            Marshal.FreeHGlobal(_buf);
            Marshal.FreeHGlobal(_ovl);
            CloseHandle(_event);
        }

        [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadFile(SafeFileHandle h, IntPtr buf, int len, IntPtr read, IntPtr ovl);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool WriteFile(SafeFileHandle h, IntPtr buf, int len, IntPtr written, IntPtr ovl);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetOverlappedResult(SafeFileHandle h, IntPtr ovl, out int n, bool wait);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool CancelIoEx(SafeFileHandle h, IntPtr ovl);
        [DllImport("kernel32.dll", SetLastError = true)] static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateEventW(IntPtr sec, bool manual, bool initial, string name);
        [DllImport("kernel32.dll")] static extern bool ResetEvent(IntPtr h);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    }
}
