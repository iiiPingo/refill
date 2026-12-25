using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Refill
{
    // one way out of this PC that a phone at home could be on
    sealed class NetCard
    {
        public IPAddress Ip;
        public string Name = "", Network = "";   // "Wi-Fi", "HomeNet"
        public bool Public, Virtual, Gateway;
        public string Label => Network.Length > 0 && !string.Equals(Network, Name, StringComparison.OrdinalIgnoreCase) ? Network + " (" + Name + ")" : Name;
    }

    enum PhoneDoor { Open, Asking, Blocked, PublicOnly }

    // Which network the phone is on, and whether Windows lets it in. It only looks: nothing here changes a setting or needs an administrator.
    static class PhoneNet
    {
        public static Func<List<NetCard>> CardsHook;                 // tests: made-up cards
        public static Func<NetCard, PhoneDoor> DoorHook;

        // 10.x, 172.16-31.x and 192.168.x: addresses that only work inside the house
        public static bool IsHome(IPAddress ip)
        {
            if (ip == null || ip.AddressFamily != AddressFamily.InterNetwork) return false;
            var b = ip.GetAddressBytes();
            return b[0] == 10 || b[0] == 172 && b[1] >= 16 && b[1] < 32 || b[0] == 192 && b[1] == 168;
        }

        static readonly string[] madeUp = { "virtual", "hyper-v", "vethernet", "vmware", "virtualbox", "wsl", "docker", "tap-", "tunnel", "vpn", "tailscale", "wireguard", "zerotier", "hamachi", "loopback" };

        // the likeliest first: a real card with a way out, Wi-Fi before cable
        public static List<NetCard> Cards()
        {
            if (CardsHook != null) return CardsHook();
            var list = new List<NetCard>();
            try
            {
                var named = Networks();
                foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback || n.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    var p = n.GetIPProperties();
                    var ip = p.UnicastAddresses.Select(a => a.Address).FirstOrDefault(IsHome);
                    if (ip == null) continue;
                    string words = (n.Name + " " + n.Description).ToLowerInvariant();
                    var c = new NetCard { Ip = ip, Name = n.Name, Virtual = madeUp.Any(words.Contains), Gateway = p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)) };
                    if (Guid.TryParse(n.Id, out var id) && named.TryGetValue(id, out var net)) { c.Network = net.name; c.Public = net.open; }
                    list.Add(c);
                }
            }
            catch (Exception ex) { Log.Write("networks: " + ex.Message); }
            return Sorted(list);
        }
        internal static List<NetCard> Sorted(IEnumerable<NetCard> list) =>
            list.OrderBy(c => c.Virtual).ThenByDescending(c => c.Gateway).ThenByDescending(c => c.Name.IndexOf("wi-fi", StringComparison.OrdinalIgnoreCase) >= 0 || c.Name.IndexOf("wireless", StringComparison.OrdinalIgnoreCase) >= 0).ToList();

        // Windows' own names for the networks it is on, by network card, and which are set to Public
        static Dictionary<Guid, (string name, bool open)> Networks()
        {
            var found = new Dictionary<Guid, (string, bool)>();
            try
            {
                dynamic m = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B")));
                foreach (dynamic c in m.GetNetworkConnections()) { dynamic n = c.GetNetwork(); found[Guid.Parse(c.GetAdapterId().ToString())] = ((string)n.GetName(), (int)n.GetCategory() == 0); }
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return found;
        }

        // would Windows Firewall let the phone reach this program on that network?
        public static PhoneDoor Door(NetCard card)
        {
            if (DoorHook != null) return DoorHook(card);
            try
            {
                int here = card.Public ? 4 : 2;
                dynamic fw = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2"));
                if (((int)fw.CurrentProfileTypes & here) == 0 && ((int)fw.CurrentProfileTypes & 1) != 0) here = 1;   // a work network
                if (!(bool)fw.FirewallEnabled[here]) return PhoneDoor.Open;
                if ((bool)fw.BlockAllInboundTraffic[here]) return PhoneDoor.Blocked;
                string me = System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
                var mine = new List<(bool allow, int where)>();
                foreach (dynamic r in fw.Rules)
                {
                    string app = r.ApplicationName as string;
                    if (string.IsNullOrEmpty(app) || (int)r.Direction != 1 || !(bool)r.Enabled) continue;
                    if (!Paths.Same(Environment.ExpandEnvironmentVariables(app), me)) continue;
                    int protocol = (int)r.Protocol;
                    if (protocol == 6 || protocol == 256) mine.Add(((int)r.Action == 1, (int)r.Profiles));
                }
                return Judge(mine, here, (bool)fw.NotificationsDisabled[here]);
            }
            catch (Exception ex) { Log.Write("firewall: " + ex.Message); return PhoneDoor.Open; }   // another firewall looks after this PC: the phone will tell
        }
        // a "no" wins over a "yes"; allowed at home but not here means this network is set to Public; no word yet: Windows asks
        internal static PhoneDoor Judge(List<(bool allow, int where)> mine, int here, bool quiet)
        {
            if (mine.Any(r => !r.allow && (r.where & here) != 0)) return here == 4 && mine.Any(r => r.allow && (r.where & 2) != 0) ? PhoneDoor.PublicOnly : PhoneDoor.Blocked;
            if (mine.Any(r => r.allow && (r.where & here) != 0)) return PhoneDoor.Open;
            if (mine.Any(r => r.allow)) return here == 4 ? PhoneDoor.PublicOnly : PhoneDoor.Blocked;
            return quiet ? PhoneDoor.Blocked : PhoneDoor.Asking;
        }
    }
}
