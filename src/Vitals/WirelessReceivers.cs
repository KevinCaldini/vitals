using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Vitals
{
    /// <summary>
    /// Bateria de mouses com receptor USB 2.4 GHz (não Bluetooth).
    ///
    /// Receptores "Xenta" (fabricante USB 1D57, usados pela Delux M900 Pro, Attack Shark, Inphic e
    /// outros): a cada ~2 s o receptor manda sozinho um quadro de 5 bytes
    /// [03][modelo][40 ou 41][estado][nível] — estado 1 = na bateria, 2 = cheia, 3 = carregando.
    /// O primeiro quadro depois que o mouse liga costuma dizer 100% por engano, então só vale
    /// quando dois quadros seguidos concordam. Nada é enviado ao mouse: só escutamos.
    /// (Protocolo documentado pela comunidade: AeonArcHQ/omarchy-delux-m900, qu1ncky/BatteryTray.)
    /// </summary>
    public static class WirelessReceivers
    {
        const ushort XentaVid = 0x1D57;
        static readonly ushort[] XentaPids = { 0xFA60, 0xFA61, 0xFA65 };

        sealed class Listener
        {
            public string Path;
            public ushort Pid;
            public SafeFileHandle Handle;
            public byte[] Last, Prev;
            public DateTime LastAt;
            public volatile bool Dead;
        }

        static readonly Dictionary<string, Listener> _listeners = new Dictionary<string, Listener>(StringComparer.OrdinalIgnoreCase);
        static readonly object _lock = new object();

        public static List<PeripheralInfo> Read()
        {
            var result = new List<PeripheralInfo>();
            var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var started = new List<Listener>();
            foreach (var (path, pid) in XentaStatusCollections())
            {
                present.Add(path);
                lock (_lock)
                {
                    if (!_listeners.TryGetValue(path, out var l) || l.Dead)
                    {
                        l = Start(path, pid);
                        if (l != null) { _listeners[path] = l; started.Add(l); }
                    }
                }
            }
            // receptor recém-aberto: espera até dois quadros (chegam a cada ~2 s)
            var until = DateTime.Now.AddSeconds(5);
            while (started.Exists(x => x.Prev == null && !x.Dead) && DateTime.Now < until) Thread.Sleep(100);

            lock (_lock)
            {
                foreach (var key in new List<string>(_listeners.Keys))
                    if (!present.Contains(key) || _listeners[key].Dead) { try { _listeners[key].Handle.Dispose(); } catch { } _listeners.Remove(key); }

                foreach (var l in _listeners.Values)
                {
                    byte[] last = l.Last, prev = l.Prev;
                    if (last == null || (DateTime.Now - l.LastAt).TotalSeconds > 15) continue; // mouse desligado/dormindo
                    byte model = last[1], state = last[3], level = last[4];
                    bool agreed = prev != null && prev[1] == last[1] && prev[3] == last[3] && prev[4] == last[4];
                    int pct = -1; bool charging = false;
                    if (state == 2) pct = 100;
                    else if (state == 3) { charging = true; if (level <= 100) pct = level; }
                    else if (state == 1 && agreed)
                    {
                        bool tens = model == 0x10 || model == 0xB3; // modelos que mandam de 0 a 10
                        if (tens && level >= 1 && level <= 10) pct = level * 10;
                        else if (!tens && level >= 1 && level <= 100) pct = level;
                    }
                    if (pct < 0) continue;
                    result.Add(new PeripheralInfo
                    {
                        Address = "xenta:" + l.Path,
                        Name = XentaName(model),
                        Kind = PeripheralKind.Mouse,
                        Percent = pct,
                        Charging = charging,
                    });
                }
            }
            return result;
        }

        static string XentaName(byte model) => model switch
        {
            0x30 or 0x50 or 0x3D => "Delux M900 Pro",
            0x55 => "Attack Shark X11",
            0x07 => "Attack Shark X11 SE",
            0xBE => "Attack Shark X11 Pro",
            0x02 => "Attack Shark X8 SE",
            0x06 => "Attack Shark X8 Plus",
            0x08 => "Attack Shark X8 Pro",
            0x4E => "Attack Shark X3 Max",
            0xE5 => "Attack Shark V3 Pro",
            0x24 => "Attack Shark V6",
            0x10 => "Attack Shark X6",
            0x73 or 0x74 => "Inphic IN10 MAX",
            _ => "Mouse sem fio",
        };

        static Listener Start(string path, ushort pid)
        {
            // só leitura, dividindo com o programa do fabricante se ele estiver aberto
            var h = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h.IsInvalid) { Log.Write($"receptor: não abriu {path} ({Marshal.GetLastWin32Error()})"); return null; }
            var l = new Listener { Path = path, Pid = pid, Handle = h };
            var t = new Thread(() => Listen(l)) { IsBackground = true, Name = "Vitals receptor" };
            t.Start();
            Log.Write($"receptor: escutando {XentaVid:X4}:{pid:X4}");
            return l;
        }

        static void Listen(Listener l)
        {
            var buf = new byte[64];
            try
            {
                while (true)
                {
                    if (!ReadFile(l.Handle, buf, buf.Length, out int n, IntPtr.Zero) || n == 0) break;
                    if (n < 5 || buf[0] != 0x03 || (buf[2] != 0x40 && buf[2] != 0x41)) continue;
                    var frame = new byte[5];
                    Array.Copy(buf, frame, 5);
                    l.Prev = l.Last;
                    l.Last = frame;
                    l.LastAt = DateTime.Now;
                }
            }
            catch { }
            l.Dead = true;
        }

        // ---------- encontrar a coleção HID que manda os quadros ----------

        static List<(string path, ushort pid)> XentaStatusCollections()
        {
            var res = new List<(string, ushort)>();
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

                    string low = path.ToLowerInvariant();
                    if (!low.Contains("vid_1d57&pid_")) continue;
                    ushort pid = 0;
                    foreach (var p in XentaPids) if (low.Contains($"pid_{p:x4}")) pid = p;
                    if (pid == 0) continue;
                    if (IsStatusCollection(path, pid)) res.Add((path, pid));
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return res;
        }

        static bool IsStatusCollection(string path, ushort pid)
        {
            // abrir sem pedir leitura nem escrita basta para ler a descrição da coleção
            using var h = CreateFileW(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h.IsInvalid) return false;
            if (!HidD_GetPreparsedData(h, out IntPtr pp)) return false;
            try
            {
                if (HidP_GetCaps(pp, out HIDP_CAPS caps) != HIDP_STATUS_SUCCESS) return false;
                if (caps.UsagePage == 0x000A) return caps.InputReportByteLength >= 5;
                return pid == 0xFA65 && caps.UsagePage == 0xFF00 && caps.Usage == 0x0001
                    && caps.InputReportByteLength == 5 && caps.OutputReportByteLength == 0;
            }
            finally { HidD_FreePreparsedData(pp); }
        }

        // ---------- P/Invoke ----------

        const uint DIGCF_PRESENT = 0x2, DIGCF_DEVICEINTERFACE = 0x10;
        const uint GENERIC_READ = 0x80000000, FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3;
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

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool ReadFile(SafeFileHandle h, byte[] buf, int size, out int read, IntPtr overlapped);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, string enumerator, IntPtr hwnd, uint flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr di, ref Guid g, uint index, ref SP_DEVICE_INTERFACE_DATA ifd);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref SP_DEVICE_INTERFACE_DATA ifd, IntPtr detail, int size, out int required, IntPtr di);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    }
}
