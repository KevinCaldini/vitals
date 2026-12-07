using System;
using System.Diagnostics;
using System.Linq;
using System.Net.NetworkInformation;

namespace Vitals
{
    /// <summary>Mede a velocidade da internet (download e upload) somando as placas de rede ativas.</summary>
    public sealed class NetSpeed
    {
        long _rx = -1, _tx = -1;
        readonly Stopwatch _sw = new Stopwatch();
        public double DownBps { get; private set; }
        public double UpBps { get; private set; }
        public string AdapterName { get; private set; }

        public void Sample()
        {
            long rx = 0, tx = 0;
            string name = null;
            long best = -1;
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    var d = ni.Description ?? "";
                    if (d.IndexOf("Virtual", StringComparison.OrdinalIgnoreCase) >= 0 || d.IndexOf("Hyper-V", StringComparison.OrdinalIgnoreCase) >= 0
                        || d.IndexOf("VPN", StringComparison.OrdinalIgnoreCase) >= 0 || d.IndexOf("Bluetooth", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    var st = ni.GetIPStatistics();
                    rx += st.BytesReceived;
                    tx += st.BytesSent;
                    if (st.BytesReceived > best) { best = st.BytesReceived; name = ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : "Cabo (Ethernet)"; }
                }
            }
            catch { }
            double secs = _sw.Elapsed.TotalSeconds;
            if (_rx >= 0 && secs > 0.2)
            {
                DownBps = Math.Max(0, (rx - _rx) / secs);
                UpBps = Math.Max(0, (tx - _tx) / secs);
            }
            _rx = rx; _tx = tx;
            _sw.Restart();
            AdapterName = name;
        }

        public static string Format(double bps)
        {
            var br = new System.Globalization.CultureInfo("pt-BR");
            double kb = bps / 1024;
            if (kb < 1) return "0 KB/s";
            if (kb < 1000) return kb.ToString(kb < 10 ? "0.0" : "0", br) + " KB/s";
            double mb = kb / 1024;
            return mb.ToString(mb < 100 ? "0.0" : "0", br) + " MB/s";
        }
    }
}
