using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Vitals
{
    public enum PeripheralKind { Headphone, Mouse, Keyboard, Gamepad, Unknown }

    public sealed class PeripheralInfo
    {
        public string Address;   // 12 dígitos hexadecimais, maiúsculos
        public string Name;
        public PeripheralKind Kind;
        public int Percent;
        public bool Charging;
    }

    /// <summary>
    /// Bateria dos fones, mouses e teclados Bluetooth conectados.
    /// Bluetooth clássico (fones): o Windows guarda a bateria informada pelo fone numa
    /// propriedade do dispositivo (a mesma que aparece em Configurações > Bluetooth).
    /// Bluetooth LE (mouses e teclados atuais): lê o serviço de bateria (GATT 0x180F) do aparelho.
    /// Só entram aparelhos conectados agora e que informam bateria.
    /// </summary>
    public static class BluetoothBattery
    {
        static string _lastLog;
        static List<HidColl> _hid = new List<HidColl>();

        public static List<PeripheralInfo> Read()
        {
            var list = new List<PeripheralInfo>();
            List<Dev> devs;
            try { devs = AllDevices(); }
            catch (Exception ex) { Log.Write("bt: " + ex.Message); devs = new List<Dev>(); }

            try { _hid = Hid.Enumerate(); } catch (Exception ex) { Log.Write("bt hid: " + ex.Message); _hid = new List<HidColl>(); }
            try { ReadClassic(devs, list); } catch (Exception ex) { Log.Write("bt clássico: " + ex.Message); }
            try { ReadLowEnergy(devs, list); } catch (Exception ex) { Log.Write("bt le: " + ex.Message); }
            try { list.AddRange(WirelessReceivers.Read()); } catch (Exception ex) { Log.Write("receptor: " + ex.Message); }

            var sig = string.Join(", ", list.Select(p => $"{p.Name} ({p.Kind}) {p.Percent}%"));
            if (sig != _lastLog)
            {
                _lastLog = sig;
                int withProp = devs.Count(d => d.Battery >= 0);
                Log.Write($"bt: {devs.Count} nós Bluetooth, {withProp} com bateria; mostrando: {(sig.Length == 0 ? "nenhum" : sig)}");
            }
            return list.OrderBy(p => p.Kind).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        // ---------- clássico ----------

        static void ReadClassic(List<Dev> devs, List<PeripheralInfo> list)
        {
            var sp = new BLUETOOTH_DEVICE_SEARCH_PARAMS
            {
                dwSize = Marshal.SizeOf<BLUETOOTH_DEVICE_SEARCH_PARAMS>(),
                fReturnAuthenticated = true, fReturnRemembered = true, fReturnConnected = true,
            };
            var info = new BLUETOOTH_DEVICE_INFO { dwSize = Marshal.SizeOf<BLUETOOTH_DEVICE_INFO>() };
            IntPtr h = BluetoothFindFirstDevice(ref sp, ref info);
            if (h == IntPtr.Zero) return;
            try
            {
                do
                {
                    string addr = (info.Address & 0xFFFFFFFFFFFF).ToString("X12");
                    bool connected = info.fConnected || devs.Any(d => d.Connected && d.Id.StartsWith("BTHENUM\\DEV_" + addr));
                    if (connected)
                    {
                        var kind = Classify(addr, info.szName, info.ulClassofDevice, devs, out string why);
                        int pct = -1;
                        foreach (var d in devs)
                            if (d.Id.Contains(addr) && d.Battery >= 0) { pct = Math.Max(pct, d.Battery); }
                        if (kind != null && pct >= 0 && pct <= 100 && !list.Any(p => p.Address == addr))
                        {
                            list.Add(new PeripheralInfo { Address = addr, Name = info.szName, Kind = kind.Value, Percent = pct });
                            LogKind(info.szName, kind.Value, why);
                        }
                    }
                    info = new BLUETOOTH_DEVICE_INFO { dwSize = Marshal.SizeOf<BLUETOOTH_DEVICE_INFO>() };
                } while (BluetoothFindNextDevice(h, ref info));
            }
            finally { BluetoothFindDeviceClose(h); }
        }

        static PeripheralKind? KindFromClass(uint cod)
        {
            uint major = (cod >> 8) & 0x1F;
            if (major == 0x04) return PeripheralKind.Headphone;          // áudio/vídeo
            if (major == 0x05)                                           // periférico
            {
                uint kbm = (cod >> 6) & 0x3, sub = (cod >> 2) & 0xF;
                if (kbm == 2) return PeripheralKind.Mouse;
                if (kbm == 1 || kbm == 3) return PeripheralKind.Keyboard;
                if (sub == 1 || sub == 2) return PeripheralKind.Gamepad;
            }
            return null;
        }

        static PeripheralKind? KindFromName(string name)
        {
            var n = (name ?? "").ToLowerInvariant();
            bool Has(params string[] w) => w.Any(n.Contains);
            // "key" como palavra ou pedaço de modelo: BA-KEY308, Key-100, KeyMaster (mas não "monkey", "hockey")
            if (System.Text.RegularExpressions.Regex.IsMatch(n, @"(^|[^a-z])key")) return PeripheralKind.Keyboard;
            if (Has("keyboard", "teclado", "keys", "kbd", "k380", "k780", "k400", "k480", "k585", "keychron", "mx keys", "magic keyboard")) return PeripheralKind.Keyboard;
            if (Has("mouse", "mx master", "mx anywhere", "mx ergo", "trackball", "trackpad", "touchpad", "m720", "m590", "magic mouse")) return PeripheralKind.Mouse;
            if (Has("controller", "gamepad", "controle", "xbox", "dualsense", "dualshock")) return PeripheralKind.Gamepad;
            if (Has("bud", "fone", "head", "airpods", "earphone", "earbud", "wh-", "wf-", "jbl", "tune", "galaxy buds", "soundcore", "qc", "beats"))
                return PeripheralKind.Headphone;
            return null;
        }

        // ---------- Bluetooth LE ----------

        static readonly Guid BatteryService = new Guid("0000180F-0000-1000-8000-00805F9B34FB");

        static void ReadLowEnergy(List<Dev> devs, List<PeripheralInfo> list)
        {
            foreach (var (path, instanceId) in Interfaces(BatteryService))
            {
                string addr = LastAddress(instanceId);
                if (addr == null || list.Any(p => p.Address == addr)) continue;

                // nome: o nó BTHLE\DEV_<endereço>
                var node = devs.FirstOrDefault(d => d.Id.StartsWith("BTHLE\\DEV_" + addr, StringComparison.OrdinalIgnoreCase));
                string name = node?.Name ?? "Dispositivo Bluetooth";

                PeripheralKind? kind = Classify(addr, name, 0, devs, out string why);
                if (kind == null) continue;

                // lê do próprio aparelho: se não responder, não está conectado
                int pct = ReadGattBattery(path);
                if (pct < 0 || pct > 100) continue;
                list.Add(new PeripheralInfo { Address = addr, Name = name, Kind = kind.Value, Percent = pct });
                LogKind(name, kind.Value, why);
            }
        }

        // ---------- que tipo de aparelho é ----------
        // Ordem: 1) as coleções HID do próprio aparelho (o que ele diz que é para o Windows),
        // 2) a classe do Bluetooth (Class of Device), 3) o nome, só como último recurso.
        // Sem nenhuma pista mas com entradas HID: ícone neutro (nunca "mouse" por padrão).

        static readonly HashSet<string> _logged = new HashSet<string>();
        static void LogKind(string name, PeripheralKind kind, string why)
        {
            string line = $"{name} = {kind} ({why})";
            lock (_logged) if (!_logged.Add(line)) return;
            Log.Write("bt tipo: " + line);
        }

        static PeripheralKind? Classify(string addr, string name, uint cod, List<Dev> devs, out string why)
        {
            string a = addr.ToLowerInvariant();
            var colls = _hid.Where(c => c.Path != null && c.Path.ToLowerInvariant().Contains(a)).ToList();
            bool kb = colls.Any(c => c.UsagePage == 0x01 && c.Usage == 0x06) || devs.Any(d => d.Class == "Keyboard" && d.Id.Contains(addr));
            bool mouse = colls.Any(c => c.UsagePage == 0x01 && c.Usage == 0x02) || devs.Any(d => d.Class == "Mouse" && d.Id.Contains(addr));
            bool pad = colls.Any(c => c.UsagePage == 0x01 && (c.Usage == 0x04 || c.Usage == 0x05));
            bool media = colls.Any(c => (c.UsagePage == 0x0C && c.Usage == 0x01) || (c.UsagePage == 0x01 && c.Usage == 0x80))
                      || devs.Any(d => d.Id.Contains(addr) && d.Name != null &&
                                       System.Text.RegularExpressions.Regex.IsMatch(d.Name, "consumer|consumidor|system control|controlador do sistema|sistema compat", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
            var byName = KindFromName(name);

            if (pad) { why = "HID: controle"; return PeripheralKind.Gamepad; }
            if (kb && !mouse) { why = "HID: teclado"; return PeripheralKind.Keyboard; }
            if (mouse && !kb) { why = "HID: mouse"; return PeripheralKind.Mouse; }
            if (kb && mouse)
            {
                // Muitos teclados também têm uma parte "mouse" (touchpad, teclas de mídia) e muitos mouses
                // têm uma parte "teclado" (botões de macro). Desempate: classe Bluetooth, nome, e teclas de mídia,
                // que quase sempre só os teclados têm.
                var cls = KindFromClass(cod);
                if (cls == PeripheralKind.Keyboard || cls == PeripheralKind.Mouse) { why = "HID teclado+mouse, classe Bluetooth"; return cls; }
                if (byName == PeripheralKind.Keyboard || byName == PeripheralKind.Mouse) { why = "HID teclado+mouse, nome"; return byName; }
                why = media ? "HID teclado+mouse com teclas de mídia" : "HID teclado+mouse sem teclas de mídia";
                return media ? PeripheralKind.Keyboard : PeripheralKind.Mouse;
            }
            var c2 = KindFromClass(cod);
            if (c2 != null) { why = $"classe Bluetooth 0x{cod:X6}"; return c2; }
            if (byName != null) { why = "nome"; return byName; }
            if (colls.Count > 0) { why = "HID sem tipo conhecido"; return PeripheralKind.Unknown; }
            why = "sem pistas";
            return null;
        }

        static int ReadGattBattery(string path)
        {
            using var h = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h.IsInvalid) return -1;

            // serviço (o handle já é do serviço de bateria)
            BluetoothGATTGetServices(h, 0, IntPtr.Zero, out ushort nSvc, 0);
            if (nSvc == 0) return -1;
            IntPtr svc = Marshal.AllocHGlobal(SvcSize * nSvc);
            IntPtr chars = IntPtr.Zero, val = IntPtr.Zero;
            try
            {
                if (BluetoothGATTGetServices(h, nSvc, svc, out nSvc, 0) != 0) return -1;
                BluetoothGATTGetCharacteristics(h, svc, 0, IntPtr.Zero, out ushort nCh, 0);
                if (nCh == 0) return -1;
                chars = Marshal.AllocHGlobal(ChrSize * nCh);
                if (BluetoothGATTGetCharacteristics(h, svc, nCh, chars, out nCh, 0) != 0) return -1;
                for (int i = 0; i < nCh; i++)
                {
                    IntPtr c = chars + i * ChrSize;
                    bool isShort = Marshal.ReadByte(c, 4) != 0;
                    int uuid = isShort ? (ushort)Marshal.ReadInt16(c, 8) : Marshal.ReadInt32(c, 8);
                    if (uuid != 0x2A19) continue;
                    val = Marshal.AllocHGlobal(64);
                    for (int k = 0; k < 64; k++) Marshal.WriteByte(val, k, 0);
                    int hr = BluetoothGATTGetCharacteristicValue(h, c, 64, val, out _, GATT_FORCE_READ_FROM_DEVICE);
                    if (hr != 0) return -1;
                    if (Marshal.ReadInt32(val) < 1) return -1;
                    return Marshal.ReadByte(val, 4);
                }
                return -1;
            }
            finally
            {
                Marshal.FreeHGlobal(svc);
                if (chars != IntPtr.Zero) Marshal.FreeHGlobal(chars);
                if (val != IntPtr.Zero) Marshal.FreeHGlobal(val);
            }
        }

        // ---------- dispositivos do Windows (SetupAPI) ----------

        sealed class Dev { public string Id, Name, Class; public int Battery = -1; public bool Connected; }

        static readonly DEVPROPKEY PK_Battery = new DEVPROPKEY(new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), 2);
        // "está conectado" que o Windows guarda no nó BTHENUM\DEV_<endereço>
        static readonly DEVPROPKEY PK_Connected = new DEVPROPKEY(new Guid("83DA6326-97A6-4088-9453-A1923F573B29"), 15);
        static readonly DEVPROPKEY PK_FriendlyName = new DEVPROPKEY(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
        static readonly DEVPROPKEY PK_Class = new DEVPROPKEY(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 9);
        static readonly DEVPROPKEY PK_Name = new DEVPROPKEY(new Guid("b725f130-47ef-101a-a5f1-02608c9eebac"), 10);

        static List<Dev> AllDevices()
        {
            var result = new List<Dev>();
            IntPtr set = SetupDiGetClassDevsW(IntPtr.Zero, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
            if (set == new IntPtr(-1)) return result;
            try
            {
                var di = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
                var sb = new StringBuilder(512);
                for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref di); i++)
                {
                    sb.Clear();
                    if (!SetupDiGetDeviceInstanceIdW(set, ref di, sb, sb.Capacity, out _)) continue;
                    string id = sb.ToString().ToUpperInvariant();
                    // só interessa o que é Bluetooth (BTHENUM, BTHLE, BTHLEDEVICE e HID por Bluetooth)
                    if (!id.Contains("BTH") && !id.Contains("00805F9B34FB")) continue;
                    var d = new Dev
                    {
                        Id = id,
                        Name = PropString(set, ref di, PK_FriendlyName) ?? PropString(set, ref di, PK_Name),
                        Class = PropString(set, ref di, PK_Class),
                    };
                    var b = PropBytes(set, ref di, PK_Battery);
                    if (b != null && b.Length >= 1) d.Battery = b[0];
                    var c = PropBytes(set, ref di, PK_Connected);
                    d.Connected = c != null && c.Length >= 1 && c[0] != 0;
                    result.Add(d);
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return result;
        }

        static byte[] PropBytes(IntPtr set, ref SP_DEVINFO_DATA di, DEVPROPKEY key)
        {
            var k = key;
            var buf = new byte[1024];
            if (!SetupDiGetDevicePropertyW(set, ref di, ref k, out _, buf, buf.Length, out int req, 0)) return null;
            Array.Resize(ref buf, req);
            return buf;
        }

        static string PropString(IntPtr set, ref SP_DEVINFO_DATA di, DEVPROPKEY key)
        {
            var b = PropBytes(set, ref di, key);
            if (b == null || b.Length < 2) return null;
            var s = Encoding.Unicode.GetString(b).TrimEnd('\0');
            return s.Length == 0 ? null : s;
        }

        static IEnumerable<(string path, string instanceId)> Interfaces(Guid g)
        {
            var res = new List<(string, string)>();
            IntPtr set = SetupDiGetClassDevsW(ref g, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (set == new IntPtr(-1)) return res;
            try
            {
                var ifd = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref ifd); i++)
                {
                    var di = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
                    SetupDiGetDeviceInterfaceDetailW(set, ref ifd, IntPtr.Zero, 0, out int need, IntPtr.Zero);
                    if (need <= 0) continue;
                    IntPtr detail = Marshal.AllocHGlobal(need);
                    try
                    {
                        Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                        if (!SetupDiGetDeviceInterfaceDetailW(set, ref ifd, detail, need, out _, ref di)) continue;
                        string path = Marshal.PtrToStringUni(detail + 4);
                        var sb = new StringBuilder(512);
                        if (!SetupDiGetDeviceInstanceIdW(set, ref di, sb, sb.Capacity, out _)) continue;
                        res.Add((path, sb.ToString().ToUpperInvariant()));
                    }
                    finally { Marshal.FreeHGlobal(detail); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return res;
        }

        /// <summary>O último grupo de 12 dígitos hexadecimais do id (é o endereço Bluetooth).</summary>
        static string LastAddress(string id)
        {
            var ms = System.Text.RegularExpressions.Regex.Matches(id, "(?<![0-9A-F])[0-9A-F]{12}(?![0-9A-F])");
            for (int i = ms.Count - 1; i >= 0; i--)
                if (ms[i].Value != "00805F9B34FB") return ms[i].Value;
            return null;
        }

        // ---------- P/Invoke ----------

        const int SvcSize = 24, ChrSize = 36;
        const uint GATT_FORCE_READ_FROM_DEVICE = 0x4;
        const uint DIGCF_PRESENT = 0x2, DIGCF_ALLCLASSES = 0x4, DIGCF_DEVICEINTERFACE = 0x10;
        const uint GENERIC_READ = 0x80000000, FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3;

        [StructLayout(LayoutKind.Sequential)]
        struct DEVPROPKEY { public Guid fmtid; public uint pid; public DEVPROPKEY(Guid g, uint p) { fmtid = g; pid = p; } }

        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public uint Flags; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        struct BLUETOOTH_DEVICE_SEARCH_PARAMS
        {
            public int dwSize;
            [MarshalAs(UnmanagedType.Bool)] public bool fReturnAuthenticated;
            [MarshalAs(UnmanagedType.Bool)] public bool fReturnRemembered;
            [MarshalAs(UnmanagedType.Bool)] public bool fReturnUnknown;
            [MarshalAs(UnmanagedType.Bool)] public bool fReturnConnected;
            [MarshalAs(UnmanagedType.Bool)] public bool fIssueInquiry;
            public byte cTimeoutMultiplier;
            public IntPtr hRadio;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct BLUETOOTH_DEVICE_INFO
        {
            public int dwSize;
            public ulong Address;
            public uint ulClassofDevice;
            [MarshalAs(UnmanagedType.Bool)] public bool fConnected;
            [MarshalAs(UnmanagedType.Bool)] public bool fRemembered;
            [MarshalAs(UnmanagedType.Bool)] public bool fAuthenticated;
            public SYSTEMTIME stLastSeen;
            public SYSTEMTIME stLastUsed;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string szName;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SYSTEMTIME { public ushort y, m, dow, d, h, min, s, ms; }

        [DllImport("BluetoothApis.dll", SetLastError = true)]
        static extern IntPtr BluetoothFindFirstDevice(ref BLUETOOTH_DEVICE_SEARCH_PARAMS p, ref BLUETOOTH_DEVICE_INFO info);
        [DllImport("BluetoothApis.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool BluetoothFindNextDevice(IntPtr h, ref BLUETOOTH_DEVICE_INFO info);
        [DllImport("BluetoothApis.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool BluetoothFindDeviceClose(IntPtr h);

        [DllImport("BluetoothApis.dll")]
        static extern int BluetoothGATTGetServices(Microsoft.Win32.SafeHandles.SafeFileHandle h, ushort count, IntPtr buf, out ushort actual, uint flags);
        [DllImport("BluetoothApis.dll")]
        static extern int BluetoothGATTGetCharacteristics(Microsoft.Win32.SafeHandles.SafeFileHandle h, IntPtr svc, ushort count, IntPtr buf, out ushort actual, uint flags);
        [DllImport("BluetoothApis.dll")]
        static extern int BluetoothGATTGetCharacteristicValue(Microsoft.Win32.SafeHandles.SafeFileHandle h, IntPtr chr, uint size, IntPtr val, out ushort required, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr SetupDiGetClassDevsW(IntPtr classGuid, string enumerator, IntPtr hwnd, uint flags);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, string enumerator, IntPtr hwnd, uint flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref SP_DEVINFO_DATA di);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr di, ref Guid g, uint index, ref SP_DEVICE_INTERFACE_DATA ifd);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref SP_DEVICE_INTERFACE_DATA ifd, IntPtr detail, int size, out int required, IntPtr di);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref SP_DEVICE_INTERFACE_DATA ifd, IntPtr detail, int size, out int required, ref SP_DEVINFO_DATA di);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref SP_DEVINFO_DATA di, StringBuilder id, int size, out int required);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref SP_DEVINFO_DATA di, ref DEVPROPKEY key, out uint type, byte[] buf, int size, out int required, uint flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    }
}
