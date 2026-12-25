using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using NAudio.CoreAudioApi;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;

namespace GlassBar;

/// <summary>WLAN und Bluetooth ein- und ausschalten, gekoppelte Geräte, Name der aktuellen Verbindung.</summary>
internal static class Radios
{
    public static async Task<Radio?> GetAsync(RadioKind kind)
    {
        try { return (await Radio.GetRadiosAsync()).FirstOrDefault(r => r.Kind == kind); }
        catch (Exception ex) { Log.Error("Funkgeräte lesen", ex); return null; }
    }

    public static async Task<bool> SetAsync(RadioKind kind, bool on)
    {
        try
        {
            if (await Radio.RequestAccessAsync() != RadioAccessStatus.Allowed || await GetAsync(kind) is not { } r) return false;
            return await r.SetStateAsync(on ? RadioState.On : RadioState.Off) == RadioAccessStatus.Allowed;
        }
        catch (Exception ex) { Log.Error("Funkgerät schalten", ex); return false; }
    }

    /// <summary>Name der WLAN- bzw. Kabelverbindung; null = keine.</summary>
    public static string? Connection(bool wlan)
    {
        try
        {
            return Windows.Networking.Connectivity.NetworkInformation.GetConnectionProfiles()
                .FirstOrDefault(p => p.IsWlanConnectionProfile == wlan && !p.IsWwanConnectionProfile
                    && p.GetNetworkConnectivityLevel() != Windows.Networking.Connectivity.NetworkConnectivityLevel.None)?.ProfileName;
        }
        catch { return null; }
    }

    // ---------- Mobiler Hotspot ----------
    private static Windows.Networking.NetworkOperators.NetworkOperatorTetheringManager? Hotspot()
    {
        try
        {
            return Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile() is { } p
                ? Windows.Networking.NetworkOperators.NetworkOperatorTetheringManager.CreateFromConnectionProfile(p) : null;
        }
        catch { return null; } // kein WLAN-Adapter oder vom Netz verboten
    }

    public static bool HotspotOn
    {
        get { try { return Hotspot()?.TetheringOperationalState == Windows.Networking.NetworkOperators.TetheringOperationalState.On; } catch { return false; } }
    }

    public static async Task<bool> ToggleHotspotAsync()
    {
        try
        {
            if (await Task.Run(Hotspot) is not { } h) return false;
            var r = HotspotOn ? await h.StopTetheringAsync() : await h.StartTetheringAsync();
            return r.Status == Windows.Networking.NetworkOperators.TetheringOperationStatus.Success;
        }
        catch (Exception ex) { Log.Error("Mobiler Hotspot", ex); return false; }
    }

    public sealed record BtDevice(string Name, bool Connected, Guid Container);

    /// <summary>Gekoppelte Geräte (klassisch und LE), verbundene zuerst. Ein Gerät mit beidem steht nur einmal da.</summary>
    public static async Task<List<BtDevice>> PairedAsync()
    {
        const string connected = "System.Devices.Aep.IsConnected", container = "System.Devices.Aep.ContainerId";
        try
        {
            // Nur die Abfragen von Windows selbst nehmen: eine eigene Bedingung löst eine Funksuche von über einer Minute aus
            var found = new List<DeviceInformation>();
            foreach (var aqs in new[] { Windows.Devices.Bluetooth.BluetoothDevice.GetDeviceSelectorFromPairingState(true), Windows.Devices.Bluetooth.BluetoothLEDevice.GetDeviceSelectorFromPairingState(true) })
                found.AddRange(await DeviceInformation.FindAllAsync(aqs, new[] { connected, container }));
            return found.Select(d => new BtDevice(d.Name, d.Properties.GetValueOrDefault(connected) is true,
                    d.Properties.GetValueOrDefault(container) is Guid g ? g : Guid.Empty))
                .Where(d => d.Name.Length > 0)
                .GroupBy(d => d.Name).Select(g => g.OrderByDescending(d => d.Connected).First())
                .OrderByDescending(d => d.Connected).ThenBy(d => d.Name).ToList();
        }
        catch (Exception ex) { Log.Error("Bluetooth-Geräte lesen", ex); return new(); }
    }

    // ---------- Bluetooth-Kopfhörer verbinden ----------
    // Windows hat dafür keine offene Schnittstelle; der Bluetooth-Audiotreiber versteht aber „verbinden“ und „trennen“.

    /// <summary>Gehört zu diesem Gerät ein Audioausgang? Nur dann lässt es sich von hier verbinden. (Nicht im UI-Thread.)</summary>
    public static HashSet<Guid> AudioContainers() => Endpoints().Select(e => e.Container).ToHashSet();

    private static List<(string Id, Guid Container)> Endpoints()
    {
        var list = new List<(string, Guid)>();
        try
        {
            using var en = new MMDeviceEnumerator();
            foreach (var d in en.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active | DeviceState.Unplugged))
                using (d)
                    try
                    {
                        var key = new PropertyKey(new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), 2);
                        if (d.Properties.Contains(key) && d.Properties[key].Value is Guid g) list.Add((d.ID, g));
                    }
                    catch { }
        }
        catch (Exception ex) { Log.Error("Audiogeräte lesen", ex); }
        return list;
    }

    public static bool ConnectAudio(Guid container, bool connect)
    {
        bool any = false;
        var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        foreach (var (id, c) in Endpoints())
        {
            if (c != container) continue;
            try
            {
                Check(en.GetDevice(id, out var endpoint));
                var iid = typeof(IDeviceTopology).GUID;
                Check(endpoint.Activate(ref iid, 23, IntPtr.Zero, out var topo));
                Check(((IDeviceTopology)topo).GetConnector(0, out var connector));
                Check(connector.GetDeviceIdConnectedTo(out var filter));
                Check(en.GetDevice(filter, out var device));
                iid = typeof(IKsControl).GUID;
                Check(device.Activate(ref iid, 23, IntPtr.Zero, out var ks));
                var p = new KsProperty { Set = new Guid("7fa06c40-b8f6-4c7e-8556-e8c33a12e54d"), Id = connect ? 0u : 1u, Flags = 1 };
                if (((IKsControl)ks).KsProperty(ref p, Marshal.SizeOf<KsProperty>(), IntPtr.Zero, 0, out _) >= 0) any = true;
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException) { } // dieser Anschluss gehört nicht zu Bluetooth
        }
        return any;
        static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);
    }

    [StructLayout(LayoutKind.Sequential)] private struct KsProperty { public Guid Set; public uint Id, Flags; }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class MMDeviceEnumeratorCom { }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int context, IntPtr param, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
    }
    [ComImport, Guid("2A07407E-6497-4A18-9787-32F79BD0D98F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceTopology
    {
        [PreserveSig] int GetConnectorCount(out uint count);
        [PreserveSig] int GetConnector(uint index, out IConnector connector);
    }
    [ComImport, Guid("9C2C4058-23F5-41DE-877A-DF3AF236A09E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IConnector
    {
        [PreserveSig] int GetType(out int type);
        [PreserveSig] int GetDataFlow(out int flow);
        [PreserveSig] int ConnectTo(IntPtr other);
        [PreserveSig] int Disconnect();
        [PreserveSig] int IsConnected(out int connected);
        [PreserveSig] int GetConnectedTo(out IntPtr other);
        [PreserveSig] int GetConnectorIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetDeviceIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }
    [ComImport, Guid("28F54685-06FD-11D2-B27A-00A0C9223196"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IKsControl
    {
        [PreserveSig] int KsProperty(ref KsProperty property, int length, IntPtr data, int dataLength, out int returned);
    }
}

/// <summary>WLAN-Netze suchen und verbinden (Windows-WLAN-Schnittstelle).</summary>
internal static class Wlan
{
    public sealed record Network(string Ssid, string Profile, int Signal, bool Secured, int Auth, int Cipher, bool Connected, bool Known)
    {
        /// <summary>Firmen-Anmeldung (802.1X) oder altes WEP: das übernimmt Windows.</summary>
        public bool NeedsWindows => !Known && Secured && Auth is not (4 or 7 or 9 or 10);
        public bool NeedsPassword => !Known && Secured && Auth is 4 or 7 or 9 && !Known;
    }

    public enum Problem { None, NoAdapter, LocationOff, Other }

    /// <summary>Netze in der Nähe, stärkstes zuerst. (Nicht im UI-Thread.)</summary>
    public static (List<Network> Networks, Problem Problem) List()
    {
        var result = new List<Network>();
        int error = WithInterface((h, id) =>
        {
            int hr = WlanGetAvailableNetworkList(h, ref id, 0, IntPtr.Zero, out var list);
            if (hr != 0) return hr;
            try
            {
                int n = Marshal.ReadInt32(list);
                for (int i = 0; i < n; i++)
                {
                    var p = list + 8 + i * 628; // WLAN_AVAILABLE_NETWORK
                    int len = Math.Clamp(Marshal.ReadInt32(p, 512), 0, 32);
                    if (len == 0) continue; // versteckt
                    var ssid = new byte[len];
                    Marshal.Copy(p + 516, ssid, 0, len);
                    int flags = Marshal.ReadInt32(p, 620);
                    result.Add(new Network(Encoding.UTF8.GetString(ssid), Marshal.PtrToStringUni(p) ?? "", Marshal.ReadInt32(p, 604),
                        Marshal.ReadInt32(p, 608) != 0, Marshal.ReadInt32(p, 612), Marshal.ReadInt32(p, 616), (flags & 1) != 0, (flags & 2) != 0));
                }
            }
            finally { WlanFreeMemory(list); }
            return 0;
        });
        // Dasselbe Netz kommt mit und ohne gespeichertes Profil: einmal genügt
        var nets = result.GroupBy(x => x.Ssid).Select(g => g.OrderByDescending(x => x.Connected).ThenByDescending(x => x.Known).ThenByDescending(x => x.Signal).First())
            .OrderByDescending(x => x.Connected).ThenByDescending(x => x.Signal).ToList();
        return (nets, error switch { 0 => Problem.None, 5 => Problem.LocationOff, NoInterface => Problem.NoAdapter, _ => Problem.Other });
    }

    public static void Scan() => WithInterface((h, id) => WlanScan(h, ref id, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero));

    public static void Disconnect() => WithInterface((h, id) => WlanDisconnect(h, ref id, IntPtr.Zero));

    /// <summary>Verbinden und warten, bis es steht (höchstens 15 s). Ein falsches Kennwort hinterlässt kein Profil. (Nicht im UI-Thread.)</summary>
    public static bool Connect(Network net, string? password)
    {
        string profile = net.Known ? net.Profile : net.Ssid;
        if (!net.Known)
        {
            string xml = ProfileXml(net.Ssid, net.Auth, net.Cipher, password);
            if (WithInterface((h, id) => WlanSetProfile(h, ref id, 0, xml, null, true, IntPtr.Zero, out _)) != 0) return false;
        }
        bool ok = false;
        if (WithInterface((h, id) =>
            {
                var p = new ConnectionParameters { Profile = profile, BssType = 3 /* any */ };
                return WlanConnect(h, ref id, ref p, IntPtr.Zero);
            }) == 0)
            for (int i = 0; i < 30 && !ok; i++)
            {
                Thread.Sleep(500);
                ok = List().Networks.Any(n => n.Connected && n.Ssid == net.Ssid);
            }
        if (!ok && !net.Known) WithInterface((h, id) => WlanDeleteProfile(h, ref id, profile, IntPtr.Zero));
        return ok;
    }

    internal static string ProfileXml(string ssid, int auth, int cipher, string? password)
    {
        string name = SecurityElement.Escape(ssid), hex = Convert.ToHexString(Encoding.UTF8.GetBytes(ssid));
        var (a, e) = auth switch
        {
            4 => ("WPAPSK", cipher == 4 ? "AES" : "TKIP"),
            7 => ("WPA2PSK", "AES"),
            9 => ("WPA3SAE", "AES"),
            10 => ("OWE", "AES"),
            _ => ("open", "none"),
        };
        string key = password == null ? "" :
            $"<sharedKey><keyType>passPhrase</keyType><protected>false</protected><keyMaterial>{SecurityElement.Escape(password)}</keyMaterial></sharedKey>";
        return $"<?xml version=\"1.0\"?><WLANProfile xmlns=\"http://www.microsoft.com/networking/WLAN/profile/v1\"><name>{name}</name>"
            + $"<SSIDConfig><SSID><hex>{hex}</hex><name>{name}</name></SSID></SSIDConfig><connectionType>ESS</connectionType><connectionMode>auto</connectionMode>"
            + $"<MSM><security><authEncryption><authentication>{a}</authentication><encryption>{e}</encryption><useOneX>false</useOneX></authEncryption>{key}</security></MSM></WLANProfile>";
    }

    private const int NoInterface = -1;

    private static int WithInterface(Func<IntPtr, Guid, int> act)
    {
        try
        {
            int hr = WlanOpenHandle(2, IntPtr.Zero, out _, out var h);
            if (hr != 0) return hr == 1062 /* Dienst aus */ ? NoInterface : hr;
            try
            {
                if ((hr = WlanEnumInterfaces(h, IntPtr.Zero, out var list)) != 0) return hr;
                try
                {
                    int n = Marshal.ReadInt32(list);
                    if (n == 0) return NoInterface;
                    // verbundenen Adapter bevorzugen
                    int pick = Math.Max(0, Enumerable.Range(0, n).ToList().FindIndex(i => Marshal.ReadInt32(list, 8 + i * 532 + 528) == 1));
                    return act(h, Marshal.PtrToStructure<Guid>(list + 8 + pick * 532));
                }
                finally { WlanFreeMemory(list); }
            }
            finally { WlanCloseHandle(h, IntPtr.Zero); }
        }
        catch (DllNotFoundException) { return NoInterface; } // Windows ohne WLAN-Dienst (Server)
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ConnectionParameters
    {
        public int Mode; // 0 = gespeichertes Profil
        [MarshalAs(UnmanagedType.LPWStr)] public string Profile;
        public IntPtr Ssid, BssidList;
        public int BssType, Flags;
    }

    [DllImport("wlanapi.dll")] private static extern int WlanOpenHandle(int version, IntPtr reserved, out int negotiated, out IntPtr handle);
    [DllImport("wlanapi.dll")] private static extern int WlanCloseHandle(IntPtr handle, IntPtr reserved);
    [DllImport("wlanapi.dll")] private static extern int WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
    [DllImport("wlanapi.dll")] private static extern int WlanGetAvailableNetworkList(IntPtr handle, ref Guid id, int flags, IntPtr reserved, out IntPtr list);
    [DllImport("wlanapi.dll")] private static extern int WlanScan(IntPtr handle, ref Guid id, IntPtr ssid, IntPtr ie, IntPtr reserved);
    [DllImport("wlanapi.dll")] private static extern int WlanDisconnect(IntPtr handle, ref Guid id, IntPtr reserved);
    [DllImport("wlanapi.dll")] private static extern int WlanConnect(IntPtr handle, ref Guid id, ref ConnectionParameters p, IntPtr reserved);
    [DllImport("wlanapi.dll", CharSet = CharSet.Unicode)] private static extern int WlanSetProfile(IntPtr handle, ref Guid id, int flags, string xml, string? security, bool overwrite, IntPtr reserved, out int reason);
    [DllImport("wlanapi.dll", CharSet = CharSet.Unicode)] private static extern int WlanDeleteProfile(IntPtr handle, ref Guid id, string name, IntPtr reserved);
    [DllImport("wlanapi.dll")] private static extern void WlanFreeMemory(IntPtr memory);
}

/// <summary>Lautstärke, Ausgabegerät und die Lautstärke jedes Programms.</summary>
internal static class Sound
{
    public sealed record Output(string Id, string Name, bool Default);
    public sealed record AppLevel(string Name, float Volume, bool Muted, uint[] Pids);

    private static T With<T>(T none, Func<MMDevice, T> act)
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            using var d = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            return act(d);
        }
        catch { return none; } // kein Ausgabegerät
    }

    /// <summary>Gesamtlautstärke; null = kein Ausgabegerät.</summary>
    public static (float Volume, bool Muted)? Master => With<(float, bool)?>(null, d => (d.AudioEndpointVolume.MasterVolumeLevelScalar, d.AudioEndpointVolume.Mute));

    public static void SetMaster(float volume) => With(0, d =>
    {
        d.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(volume, 0, 1);
        if (volume > 0 && d.AudioEndpointVolume.Mute) d.AudioEndpointVolume.Mute = false;
        return 0;
    });

    public static void ToggleMute() => With(0, d => { d.AudioEndpointVolume.Mute = !d.AudioEndpointVolume.Mute; return 0; });

    public static string? OutputName => With<string?>(null, d => d.FriendlyName);

    public static List<Output> Outputs()
    {
        var list = new List<Output>();
        string id = With("", d => d.ID);
        try
        {
            using var en = new MMDeviceEnumerator();
            foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)) using (d) list.Add(new(d.ID, d.FriendlyName, d.ID == id));
        }
        catch (Exception ex) { Log.Error("Ausgabegeräte lesen", ex); }
        return list;
    }

    /// <summary>Programme, die gerade ein Audiofenster offen haben, je Programm eine Zeile.</summary>
    public static List<AppLevel> Apps() => With(new List<AppLevel>(), d =>
    {
        var found = new List<(string Name, float Volume, bool Muted, uint Pid)>();
        ForSessions(d, (s, pid) =>
        {
            string name;
            try
            {
                using var p = System.Diagnostics.Process.GetProcessById((int)pid);
                string? exe = null;
                try { exe = p.MainModule?.FileName; } catch { } // Programm mit Administratorrechten
                name = exe != null ? AppButton.ExeTitle(exe) : p.ProcessName;
            }
            catch { return; }
            found.Add((name, s.SimpleAudioVolume.Volume, s.SimpleAudioVolume.Mute, pid));
        });
        return found.GroupBy(f => f.Name).Select(g => new AppLevel(g.Key, g.Max(f => f.Volume), g.All(f => f.Muted), g.Select(f => f.Pid).ToArray())).OrderBy(a => a.Name).ToList();
    });

    public static void SetApp(AppLevel app, float volume) => With(0, d =>
    {
        ForSessions(d, (s, pid) => { if (app.Pids.Contains(pid)) { s.SimpleAudioVolume.Volume = Math.Clamp(volume, 0, 1); s.SimpleAudioVolume.Mute = false; } });
        return 0;
    });

    public static void MuteApp(AppLevel app, bool mute) => With(0, d =>
    {
        ForSessions(d, (s, pid) => { if (app.Pids.Contains(pid)) s.SimpleAudioVolume.Mute = mute; });
        return 0;
    });

    private static void ForSessions(MMDevice d, Action<AudioSessionControl, uint> act)
    {
        var m = d.AudioSessionManager;
        m.RefreshSessions();
        for (int i = 0; i < m.Sessions.Count; i++)
        {
            var s = m.Sessions[i];
            if (!s.IsSystemSoundsSession && s.State != NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateExpired && s.GetProcessID is var pid and not 0) act(s, pid);
        }
    }

    /// <summary>Standardgerät wechseln – für alle Zwecke, wie in den Windows-Schnelleinstellungen.</summary>
    public static void SetOutput(string id)
    {
        var p = (IPolicyConfig)new PolicyConfigClient();
        for (int role = 0; role < 3; role++) p.SetDefaultEndpoint(id, role);
    }

    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")] private class PolicyConfigClient { }
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        void GetMixFormat(); void GetDeviceFormat(); void ResetDeviceFormat(); void SetDeviceFormat(); void GetProcessingPeriod();
        void SetProcessingPeriod(); void GetShareMode(); void SetShareMode(); void GetPropertyValue(); void SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
    }
}

/// <summary>Helligkeit des Bildschirms: eingebaute über Windows, externe über das Monitorkabel (DDC/CI).</summary>
internal static class Brightness
{
    /// <summary>Helligkeit 0–1; null = der Bildschirm lässt sich nicht steuern. Dauert je nach Monitor – nicht im UI-Thread.</summary>
    /// <param name="external">Auch externe Monitore über das Kabel steuern (Windows selbst bietet das nicht an).</param>
    public static double? Get(IntPtr monitor, bool external)
    {
        double? v = null;
        if (external) ForMonitor(monitor, h =>
        {
            if (GetMonitorBrightness(h, out int min, out int now, out int max) && max > min) { v = (double)(now - min) / (max - min); return true; }
            return false;
        });
        if (v != null) return v;
        try
        {
            if (!IsInternal(monitor)) return null;
            foreach (dynamic b in Wmi("WmiMonitorBrightness")) return (int)b.CurrentBrightness / 100.0;
        }
        catch { }
        return null;
    }

    public static void Set(IntPtr monitor, double value, bool external)
    {
        value = Math.Clamp(value, 0, 1);
        bool done = false;
        if (external) ForMonitor(monitor, h =>
            GetMonitorBrightness(h, out int min, out _, out int max) && max > min && (done = SetMonitorBrightness(h, min + (int)Math.Round(value * (max - min)))));
        if (done || !IsInternal(monitor)) return;
        try { foreach (dynamic b in Wmi("WmiMonitorBrightnessMethods")) b.WmiSetBrightness(1, (int)Math.Round(value * 100)); }
        catch (Exception ex) { Log.Error("Helligkeit", ex); }
    }

    // Eingebaute Bildschirme meldet Windows nur über WMI; steht der gewünschte Bildschirm nicht fest, gilt der Hauptbildschirm
    private static bool IsInternal(IntPtr monitor) => monitor == MonitorFromPoint(default, 1);

    private static dynamic Wmi(string cls) => ((dynamic)Marshal.BindToMoniker(@"winmgmts:\\.\root\wmi")).ExecQuery("SELECT * FROM " + cls);

    private static void ForMonitor(IntPtr monitor, Func<IntPtr, bool> act)
    {
        if (!GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out int n) || n == 0) return;
        var list = new PhysicalMonitor[n];
        if (!GetPhysicalMonitorsFromHMONITOR(monitor, n, list)) return;
        try { foreach (var m in list) if (act(m.Handle)) break; }
        finally { DestroyPhysicalMonitors(n, list); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
    private struct PhysicalMonitor { public IntPtr Handle; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description; }

    [DllImport("dxva2.dll")] private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out int count);
    [DllImport("dxva2.dll", CharSet = CharSet.Unicode)] private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor, int count, [Out] PhysicalMonitor[] list);
    [DllImport("dxva2.dll", CharSet = CharSet.Unicode)] private static extern bool DestroyPhysicalMonitors(int count, PhysicalMonitor[] list);
    [DllImport("dxva2.dll")] private static extern bool GetMonitorBrightness(IntPtr h, out int min, out int now, out int max);
    [DllImport("dxva2.dll")] private static extern bool SetMonitorBrightness(IntPtr h, int value);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(System.Drawing.Point p, int flags);
}

/// <summary>Energiemodus bzw. Energiesparplan.</summary>
internal static class PowerModes
{
    public sealed record Mode(string Name, Guid Id, bool Overlay, bool Active);

    private static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");

    /// <summary>
    /// Mit dem Plan „Ausbalanciert“ die drei Energiemodi von Windows (sie gelten nur dort), dazu die übrigen Pläne.
    /// </summary>
    public static List<Mode> All()
    {
        var active = Active();
        var list = new List<Mode>();
        if (active == Balanced && PowerGetActualOverlayScheme(out var overlay) == 0)
            foreach (var (name, id) in new[]
            {
                (L.T("Beste Energieeffizienz"), "961cc777-2547-4f9d-8174-7d86181b8a7a"),
                (L.T("Ausbalanciert"), "00000000-0000-0000-0000-000000000000"),
                (L.T("Beste Leistung"), "ded574b5-45a0-4f42-8737-46345c09c238"),
            })
                list.Add(new(name, new Guid(id), true, overlay == new Guid(id)));
        for (uint i = 0; ; i++)
        {
            var id = Guid.Empty;
            int size = 16;
            if (PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 16, i, ref id, ref size) != 0) break;
            if (id == Balanced && active == Balanced && list.Count > 0) continue;
            list.Add(new(Name(id), id, false, id == active));
        }
        return list;
    }

    public static void Set(Mode m)
    {
        var id = m.Id;
        int hr = m.Overlay ? PowerSetActiveOverlayScheme(id) : PowerSetActiveScheme(IntPtr.Zero, ref id);
        if (hr != 0) Log.Error("Energiemodus", new System.ComponentModel.Win32Exception(hr));
    }

    private static Guid Active()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out var p) != 0) return Guid.Empty;
        try { return Marshal.PtrToStructure<Guid>(p); } finally { LocalFree(p); }
    }

    private static string Name(Guid id)
    {
        int size = 1024;
        var b = new byte[size];
        return PowerReadFriendlyName(IntPtr.Zero, ref id, IntPtr.Zero, IntPtr.Zero, b, ref size) == 0 && size > 2 ? Encoding.Unicode.GetString(b, 0, size - 2) : id.ToString();
    }

    [DllImport("powrprof.dll")] private static extern int PowerEnumerate(IntPtr root, IntPtr scheme, IntPtr sub, int access, uint index, ref Guid buffer, ref int size);
    [DllImport("powrprof.dll")] private static extern int PowerReadFriendlyName(IntPtr root, ref Guid scheme, IntPtr sub, IntPtr setting, byte[] buffer, ref int size);
    [DllImport("powrprof.dll")] private static extern int PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    [DllImport("powrprof.dll")] private static extern int PowerSetActiveScheme(IntPtr root, ref Guid scheme);
    [DllImport("powrprof.dll")] private static extern int PowerGetActualOverlayScheme(out Guid scheme);
    [DllImport("powrprof.dll")] private static extern int PowerSetActiveOverlayScheme(Guid scheme);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr p);
}

/// <summary>Helles bzw. dunkles Design von Windows.</summary>
internal static class WindowsTheme
{
    private const string Key = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public static bool Dark
    {
        get => Microsoft.Win32.Registry.GetValue(Key, "AppsUseLightTheme", 1) is 0;
        set
        {
            foreach (var n in new[] { "AppsUseLightTheme", "SystemUsesLightTheme" }) Microsoft.Win32.Registry.SetValue(Key, n, value ? 0 : 1, Microsoft.Win32.RegistryValueKind.DWord);
            // offene Programme benachrichtigen; hängende nicht abwarten
            Task.Run(() => SendMessageTimeout(new IntPtr(0xFFFF), 0x001A /* WM_SETTINGCHANGE */, IntPtr.Zero, "ImmersiveColorSet", 2, 200, out _));
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr h, int msg, IntPtr w, string l, int flags, int timeout, out IntPtr result);
}
