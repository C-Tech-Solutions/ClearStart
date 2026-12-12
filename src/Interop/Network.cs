using Connectivity = Windows.Networking.Connectivity;
using Nics = System.Net.NetworkInformation;

namespace ClearStart;

/// <summary>How this PC is connected, as Windows tells it, and Windows' word of a change.</summary>
internal static class WindowsNetwork
{
    public static NetworkWatcher Watcher() => new(new News(), Read, NetworkPace.Windows);

    /// <summary>
    /// Two announcements, which cover each other. The connection status is what Windows' own network icon follows:
    /// which network leads to the internet, and whether it does, which changes when Windows' probe of the internet
    /// answers seconds after a link comes up, or when the internet goes while the link stays. The address list
    /// changes whenever a link comes or goes: a cable, an adapter, Wi-Fi, a VPN. Neither costs anything while
    /// nothing changes: Windows calls back on threads it already has.
    /// </summary>
    private sealed class News : INetworkNews
    {
        private volatile Action? _heard;
        private bool _status;
        private bool _addresses;

        public bool Listen(Action heard)
        {
            _heard = heard;
            try
            {
                Connectivity.NetworkInformation.NetworkStatusChanged += OnStatusChanged;
                _status = true;
            }
            catch (Exception ex)
            {
                Log.Warn("Windows will not announce changes of the network's status, so it is looked at every 30 s: " + ex.Message);
            }
            try
            {
                Nics.NetworkChange.NetworkAddressChanged += OnAddressChanged;
                _addresses = true;
            }
            catch (Exception ex)
            {
                Log.Warn("Windows will not announce changes of this PC's addresses, so the network is looked at every 30 s: " + ex.Message);
            }
            return _status && _addresses;
        }

        public void Stop()
        {
            _heard = null;
            if (_status)
            {
                try
                {
                    Connectivity.NetworkInformation.NetworkStatusChanged -= OnStatusChanged;
                }
                catch
                {
                    // Nothing more to undo.
                }
            }
            if (_addresses) Nics.NetworkChange.NetworkAddressChanged -= OnAddressChanged;
            _status = _addresses = false;
        }

        // Both are called on one of Windows' threads.
        private void OnStatusChanged(object? sender) => _heard?.Invoke();

        private void OnAddressChanged(object? sender, EventArgs e) => _heard?.Invoke();
    }

    private static NetworkState Read()
    {
        try
        {
            // The connection Windows itself uses to reach the internet, if there is one.
            var profile = Connectivity.NetworkInformation.GetInternetConnectionProfile();
            var level = profile?.GetNetworkConnectivityLevel() ?? Connectivity.NetworkConnectivityLevel.None;
            if (profile == null || level == Connectivity.NetworkConnectivityLevel.None) return WithoutInternet();

            bool internet = level is Connectivity.NetworkConnectivityLevel.InternetAccess
                or Connectivity.NetworkConnectivityLevel.ConstrainedInternetAccess;
            string name = profile.ProfileName ?? "";

            if (profile.IsWlanConnectionProfile)
            {
                return new NetworkState(NetworkKind.WiFi, internet, name, profile.GetSignalBars() ?? 4);
            }
            if (profile.IsWwanConnectionProfile) return new NetworkState(NetworkKind.Cellular, internet, name, 0);

            // 6 is the registered number for Ethernet.
            uint type = profile.NetworkAdapter?.IanaInterfaceType ?? 0;
            return new NetworkState(type == 6 ? NetworkKind.Wired : NetworkKind.Other, internet, name, 0);
        }
        catch (Exception ex)
        {
            Log.Warn("Windows would not say how this PC is connected: " + ex.Message);
            return WithoutInternet();
        }
    }

    /// <summary>
    /// No route to the internet. A cable or Wi-Fi link to a router still counts as connected (with a warning);
    /// virtual adapters, which are always "up" and lead nowhere, do not.
    /// </summary>
    private static NetworkState WithoutInternet()
    {
        try
        {
            foreach (var adapter in Nics.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != Nics.OperationalStatus.Up) continue;

                bool wifi = adapter.NetworkInterfaceType == Nics.NetworkInterfaceType.Wireless80211;
                bool wired = adapter.NetworkInterfaceType is Nics.NetworkInterfaceType.Ethernet
                    or Nics.NetworkInterfaceType.GigabitEthernet or Nics.NetworkInterfaceType.FastEthernetT;
                if (!wifi && !wired) continue;

                // A real network hands out a gateway; a virtual switch on this PC has none.
                if (adapter.GetIPProperties().GatewayAddresses.Count == 0) continue;
                return new NetworkState(wifi ? NetworkKind.WiFi : NetworkKind.Wired, false, adapter.Name, 0);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Could not list the network adapters: " + ex.Message);
        }
        return NetworkState.Disconnected;
    }
}
