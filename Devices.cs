using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

internal sealed class Entry
{
    internal string Id, Name, Remote, Source, Parent=null;
    internal bool Le;
#if !MAINTENANCE
    internal Guid Container;
    internal readonly List<string> Services = new List<string>();
    internal bool Connected, ConfirmedOffline;
    internal DeviceInformation Info;

    internal string Kind { get { return Le ? "低功耗" : "傳統"; } }
    internal string Detail { get { return Name + "   " + Kind + "   " + Remote + "   /   " + Source; } }

#endif
    internal static string Clean(string s)
    {
        string text = Regex.Replace(s ?? "", @"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]", " ").Trim();
        return text.Length == 0 ? "未命名裝置" : text;
    }

    internal static string Mac(string digits)
    {
        return String.Join(":", Enumerable.Range(0,6).Select(i => digits.Substring(2*i,2))).ToUpperInvariant();
    }

    internal static Entry Pair(string id, bool le, string name)
    {
        if (String.IsNullOrEmpty(id) || id.Length>80 || id.Any(c=>c>127)) return null;
        string mode = le ? "BluetoothLE" : "Bluetooth";
        const string address = @"((?:[0-9a-f]{2}:){5}[0-9a-f]{2})";
        var m = Regex.Match(id, @"\A" + mode + "#" + mode + address + "-" + address + @"\z",
                            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!m.Success) return null;
        return new Entry {Id=id, Name=Clean(name), Le=le, Source=m.Groups[1].Value.ToUpperInvariant(),
                          Remote=m.Groups[2].Value.ToUpperInvariant()};
    }

#if !MAINTENANCE
    internal static Entry Offline(string id, string name, bool? present, string parent, bool? parentPresent)
    {
        if (present != false || parentPresent != false || String.IsNullOrEmpty(parent)) return null;
        var m = Regex.Match(id.ToUpperInvariant(),
            @"\A(BTHENUM|BTHLE)\\DEV_([A-F0-9]{12})\\([A-F0-9]+&[A-F0-9]+&[A-F0-9]+&)(BLUETOOTHDEVICE_)?\2\z");
        if (!m.Success) return null;
        bool le = m.Groups[1].Value == "BTHLE";
        string bus = le ? @"BTH\MS_BTHLE\" : @"BTH\MS_BTHBRB\";
        if (!parent.StartsWith(bus, StringComparison.OrdinalIgnoreCase) || parent.Length <= bus.Length) return null;
        return new Entry { Id=id, Name=Clean(name), Le=le, Remote=Mac(m.Groups[2].Value),
                           Parent=parent, Source="列舉器 " + parent.Substring(bus.Length) };
    }

    internal bool MatchesService(string id, string parent, bool? present, Guid container)
    {
        if (Le || Parent==null || parent!=Parent || present!=false || Container==Guid.Empty || container!=Container ||
            container==new Guid("00000000-0000-0000-ffff-ffffffffffff")) return false;
        var m=Regex.Match(id.ToUpperInvariant(),
            @"\ABTHENUM\\(\{[0-9A-F-]{36}\})_LOCALMFG&[A-F0-9]{4}\\([A-F0-9]+&[A-F0-9]+&[A-F0-9]+&)([A-F0-9]{12})_[0-9A-F]{9}\z");
        Guid profile;
        return m.Success && Guid.TryParseExact(m.Groups[1].Value,"B",out profile) && profile!=Guid.Empty &&
            Id.ToUpperInvariant().Contains("\\"+m.Groups[2].Value) && m.Groups[3].Value==Remote.Replace(":","");
    }
#endif
}

#if !MAINTENANCE
internal sealed class Snapshot
{
    internal string Current, RadioLabel;
    internal bool UniqueRadio, NoRadio;
    internal readonly List<Entry> Rows = new List<Entry>();
    internal readonly HashSet<string> AllIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    internal int Unsupported;

    internal static bool Admin
    {
        get { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
    }

    internal static async Task<T> Limit<T>(Task<T> task)
    {
        if (await Task.WhenAny(task, Task.Delay(15000)) != task)
            throw new TimeoutException("Windows 回應逾時。操作可能仍在進行，請稍後重新整理。");
        return await task;
    }

    static object Prop(DeviceInformation d, string key)
    {
        object value;
        return d.Properties.TryGetValue("System.Devices." + key, out value) ? value : null;
    }

    internal static async Task<Snapshot> Read(bool offline)
    {
        var s = new Snapshot();
        await s.GetRadio();
        if (offline) await s.GetNodes();
        else await s.GetPairs();
        return s;
    }

    internal async Task GetRadio()
    {
        RadioLabel = "未偵測到啟用中的藍牙接收器";
        try
        {
            var a = await Limit(BluetoothAdapter.GetDefaultAsync().AsTask());
            var radios = await Limit(DeviceInformation.FindAllAsync(BluetoothAdapter.GetDeviceSelector()).AsTask());
            NoRadio = a == null && radios.Count==0;
            if (NoRadio) return;
            if (a == null || a.BluetoothAddress == 0 || a.BluetoothAddress>=0xffffffffffffUL)
            {
                RadioLabel = "無法確認接收器";
                return;
            }
            Current = Entry.Mac(a.BluetoothAddress.ToString("X12"));
            RadioLabel = Current;
            var r = radios.FirstOrDefault(d => String.Equals(d.Id,a.DeviceId,StringComparison.OrdinalIgnoreCase));
            if (r != null)
            {
                RadioLabel = Entry.Clean(r.Name) + "    " + Current;
                UniqueRadio = radios.Count == 1;
            }
        }
        catch (Exception) { RadioLabel = "無法確認接收器   " + Current; }
    }

    async Task GetPairs()
    {
        foreach (bool le in new[] { false, true })
        {
            string filter = le ? BluetoothLEDevice.GetDeviceSelectorFromPairingState(true)
                               : BluetoothDevice.GetDeviceSelectorFromPairingState(true);
            var list = await Limit(DeviceInformation.FindAllAsync(filter,
                new[] { "System.Devices.Aep.IsConnected", "System.Devices.Aep.IsPaired", "System.Devices.Aep.IsPresent" },
                DeviceInformationKind.AssociationEndpoint).AsTask());
            foreach (var d in list)
            {
                if (!AllIds.Add(d.Id)) throw new InvalidDataException("配對識別碼重複，請重新整理。");
                var e = Entry.Pair(d.Id,le,d.Name);
                if (e == null) { Unsupported++; continue; }
                var connected = Prop(d,"Aep.IsConnected") as bool?;
                e.ConfirmedOffline=connected==false && false.Equals(Prop(d,"Aep.IsPresent")) &&
                                   true.Equals(Prop(d,"Aep.IsPaired"));
                e.Connected=connected==true;
                e.Info = d;
                Rows.Add(e);
            }
        }
    }

    async Task GetNodes()
    {
        const string cls = "{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}";
        var nodes = await Limit(DeviceInformation.FindAllAsync("System.Devices.ClassGuid:=" + cls + " OR System.Devices.DeviceInstanceId:~<\"BTHENUM\"",
            new[] { "System.Devices.Present", "System.Devices.Parent", "System.Devices.ClassGuid", "System.Devices.ContainerId" },
            DeviceInformationKind.Device).AsTask());
        var byId = nodes.ToDictionary(n => n.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var d in nodes)
        {
            AllIds.Add(d.Id);
            if (!new Guid(cls).Equals(Prop(d, "ClassGuid"))) continue;
            string bus = Prop(d,"Parent") as string;
            DeviceInformation parent, radio;
            if (bus == null || !byId.TryGetValue(bus,out parent)) continue;
            var e = Entry.Offline(d.Id,d.Name,Prop(d,"Present") as bool?,bus,Prop(parent,"Present") as bool?);
            if (e == null) continue;
            e.Container=Prop(d,"ContainerId") as Guid? ?? Guid.Empty;
            foreach (var n in nodes)
                if (e.MatchesService(n.Id,Prop(n,"Parent") as string,Prop(n,"Present") as bool?,
                                     Prop(n,"ContainerId") as Guid? ?? Guid.Empty))
                    e.Services.Add(n.Id);
            string radioId = Prop(parent,"Parent") as string;
            if (radioId != null && byId.TryGetValue(radioId, out radio))
            {
                if (!false.Equals(Prop(radio,"Present"))) continue;
                e.Source = Entry.Clean(radio.Name) + " · " + bus.Substring(bus.LastIndexOf('\\')+1);
            }
            Rows.Add(e);
        }
    }

    internal Entry Recheck(Entry selected)
    {
        return Rows.SingleOrDefault(e => e.Id == selected.Id && e.Parent == selected.Parent && e.Container==selected.Container &&
                        e.Name == selected.Name && e.Remote == selected.Remote && e.Source == selected.Source);
    }

    internal bool CanUseAddress(Entry e)
    {
        return !e.Le && e.Parent == null && e.Source == Current && UniqueRadio && Unsupported == 0 &&
               Recheck(e) != null && Rows.Count(x => x.Remote == e.Remote) == 1 &&
               e.Remote != "00:00:00:00:00:00" && e.Remote != "FF:FF:FF:FF:FF:FF";
    }

    internal bool Verified(Entry e, string error)
    {
        return error == null && !AllIds.Contains(e.Id) && !e.Services.Any(AllIds.Contains);
    }

#if READONLY
    internal static Task<string> Remove(Entry selected, bool offline)
    {
        return Task.FromResult("唯讀測試，未執行移除");
    }
#else
    [DllImport("bthprops.cpl", ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern uint BluetoothRemoveDevice(ref ulong address);

    static async Task<string> Forget(Entry e)
    {
        var answer = await Limit(e.Info.Pairing.UnpairAsync().AsTask());
        if (answer.Status == DeviceUnpairingResultStatus.Unpaired) return null;
        if (!e.Le && answer.Status == DeviceUnpairingResultStatus.Failed)
        {
            var latest = await Read(false);
            if (latest.CanUseAddress(e))
            {
                ulong address = UInt64.Parse(e.Remote.Replace(":",""), NumberStyles.HexNumber);
                uint code = await Limit(Task.Run(() => BluetoothRemoveDevice(ref address)));
                return code == 0 ? null : "Windows 錯誤 " + code;
            }
        }
        return "Windows 回報 " + answer.Status;
    }

    static async Task<string> RemoveOldNode(string id)
    {
        if (!Admin) return "需要系統管理員權限";
        var cmd = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"pnputil.exe"),
                                      "/remove-device \"" + id + "\"");
        cmd.UseShellExecute = false;
        cmd.CreateNoWindow = true;
        cmd.WorkingDirectory = Environment.SystemDirectory;
        using (var p = Process.Start(cmd))
        {
            if (!await Task.Run(() => p.WaitForExit(25000))) throw new TimeoutException("清除逾時，請稍後重新整理。");
            if (p.ExitCode == 3010) return "Windows 要求重新啟動後再檢查";
            return p.ExitCode == 0 ? null : "PnPUtil 錯誤 " + p.ExitCode;
        }
    }

    internal static async Task<string> Remove(Entry selected, bool offline)
    {
        if (offline)
        {
            foreach(string service in selected.Services)
            {
                var state = await Read(true);
                var row = state.Recheck(selected);
                if (row==null || !row.Services.Contains(service)) return "裝置或服務已改變，停止清除";
                string problem=await RemoveOldNode(service);
                if (problem!=null) return "服務清除未完成，"+problem;
            }
        }
        var before = await Read(offline);
        var e = before.Recheck(selected);
        if (e == null) return "裝置資料或在場狀態已改變，略過";
        if (!offline && before.Current!=e.Source) return "接收器已改變，請重新整理確認操作模式";
        if (offline && e.Services.Count>0) return "仍有服務，請重新檢查後再試";
        string error = offline ? await RemoveOldNode(e.Id) : await Forget(e);
        if (error != null) return error;
        for (int n=0; n<3; n++)
        {
            await Task.Delay(400);
            var after = await Read(offline);
            if (after.Verified(selected,error)) return null;
        }
        return "清單仍有紀錄，請稍後重新整理";
    }
#endif
}
#endif
