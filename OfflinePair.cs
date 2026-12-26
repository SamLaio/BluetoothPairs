using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

internal sealed class OfflinePair
{
    const string Root=@"SYSTEM\CurrentControlSet\Services\";
    internal readonly string Association, Radio, Device, Local;
    internal readonly bool Le;

    internal OfflinePair(Entry e)
    {
        var parsed=Entry.Pair(e.Id,e.Le,"");
        if (parsed==null || e.Parent!=null || e.Source!=parsed.Source || e.Remote!=parsed.Remote ||
            e.Source==e.Remote || new[] {e.Source,e.Remote}.Any(x=>x=="00:00:00:00:00:00" || x=="FF:FF:FF:FF:FF:FF"))
            throw new InvalidDataException("配對識別碼或位址無效。");
        Association=Root+@"DeviceAssociationService\State\Store\"+e.Id;
        Local=e.Source.Replace(":","");
        Radio=Root+@"BTHPORT\Parameters\Keys\"+Local;
        Device=e.Remote.Replace(":","");
        Le=e.Le;
    }

    internal interface Store : IDisposable
    {
        bool AssociationExists(OfflinePair p, bool prepare);
        bool BondExists(OfflinePair p, bool prepare);
        void Revoke(OfflinePair p);
        void Commit();
    }

    internal enum Outcome { Unknown, Done, Denied, ReceiverPresent, Missing, RegistryError, NeedsReview, WrongJob }

    internal static string Encode(Entry e)
    {
        return (e.Le ? "LE" : "BT")+"|"+e.Id+"|"+e.Source+"|"+e.Remote;
    }

    internal static List<OfflinePair> Decode(string[] lines)
    {
        if (lines.Length<1 || lines.Length>128) throw new InvalidDataException("每次請選 1 到 128 筆。");
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result=new List<OfflinePair>();
        foreach (var line in lines)
        {
            string[] fields=line.Split('|');
            if (fields.Length!=4 || (fields[0]!="LE" && fields[0]!="BT") || !seen.Add(fields[1]))
                throw new InvalidDataException("配對項目格式無效或重複。");
            result.Add(new OfflinePair(new Entry { Id=fields[1], Source=fields[2], Remote=fields[3], Le=fields[0]=="LE" }));
        }
        return result;
    }

    internal static Outcome RevokeBatch(string[] lines, Func<Store> open, Func<List<OfflinePair>,bool> radiosSafe)
    {
        bool committed=false;
        try
        {
            var targets=Decode(lines);
            if (!radiosSafe(targets)) return Outcome.ReceiverPresent;
            using (var tx=open())
            {
                foreach (var p in targets)
                    if (!tx.BondExists(p,true) || !tx.AssociationExists(p,true)) return Outcome.Missing;
                if (!radiosSafe(targets)) return Outcome.ReceiverPresent;
                foreach (var p in targets) tx.Revoke(p);
                if (!radiosSafe(targets)) return Outcome.ReceiverPresent;
                tx.Commit();
                committed=true;
            }
            using (var check=open())
                foreach (var p in targets)
                    if (check.BondExists(p,false) || check.AssociationExists(p,false)) return Outcome.NeedsReview;
            return radiosSafe(targets) ? Outcome.Done : Outcome.NeedsReview;
        }
        catch (InvalidDataException) { return Outcome.WrongJob; }
        catch (UnauthorizedAccessException) { return committed ? Outcome.NeedsReview : Outcome.Denied; }
        catch (Exception) { return committed ? Outcome.NeedsReview : Outcome.RegistryError; }
    }

#if !MAINTENANCE
    internal static async Task<string> Run(List<Entry> list, bool confirmed, bool admin,
                                            Func<Task<Snapshot>> scan, Func<string[],Task<Outcome>> execute)
    {
        if (!confirmed) return "已取消。";
        if (!admin) return "需要系統管理員權限。";
        var lines=list.Select(Encode).ToArray();
        bool started=false;
        try
        {
            Decode(lines);
            var s=await scan();
            if (!(s.UniqueRadio || s.NoRadio)) return "無法確認目前接收器狀態。";
            foreach (var e in list)
            {
                var row=s.Recheck(e);
                if (row==null || row.Source==s.Current || row.Connected || !row.ConfirmedOffline)
                    return "配對已改變、連線中或無法確認離線狀態，整批未變更。";
            }
            started=true;
            switch (await execute(lines))
            {
                case Outcome.Done: break;
                case Outcome.Denied: return "Windows 拒絕存取配對登錄，整批未提交。";
                case Outcome.Missing: return "未找到完整的指定配對登錄，整批未提交。";
                case Outcome.ReceiverPresent: return "接收器狀態改變或不明，整批未提交。";
                case Outcome.RegistryError: return "Windows 登錄交易失敗，未能確認完成。";
                case Outcome.WrongJob: return "維護要求未通過驗證。";
                case Outcome.NeedsReview: return "已提交變更但未能驗證。請重新啟動 Windows 後核對。";
                default: return "尚無法確認服務結果，請重新整理後核對。";
            }
            var after=await scan();
            int left=list.Count(e=>after.AllIds.Contains(e.Id));
            if (left>0) return "已撤銷所選配對登錄，Windows 仍列出 "+left+" 筆。請重新啟動 Windows 後核對。";
            return null;
        }
        catch (Exception ex)
        {
            return (started ? "未能確認完成。" : "整批未變更。") + ex.Message;
        }
    }
#endif
}

#if MAINTENANCE
// 以單一 Windows 登錄交易處理整批，任何一筆失敗都不提交。
internal sealed class PairTransaction : OfflinePair.Store
{
    const int Query=1, Set=2, Enumerate=8, Delete=0x10000;
    static readonly IntPtr Machine=new IntPtr(unchecked((int)0x80000002));
    readonly SafeFileHandle tx;

    [DllImport("KtmW32.dll",SetLastError=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern SafeFileHandle CreateTransaction(IntPtr attrs, IntPtr id, int options, int level,
                                                  int flags, int timeout, IntPtr description);
    [DllImport("KtmW32.dll",SetLastError=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool CommitTransaction(SafeFileHandle t);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]
    static extern int RegOpenKeyTransacted(IntPtr root,string path,int options,int access,
                                         out SafeRegistryHandle key,SafeFileHandle t,IntPtr reserved);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]
    static extern int RegQueryValueEx(SafeRegistryHandle key,string name,IntPtr reserved,IntPtr type,
                                     IntPtr data,IntPtr size);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]
    static extern int RegDeleteValue(SafeRegistryHandle key,string name);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]
    static extern int RegDeleteTree(SafeRegistryHandle key,IntPtr subkey);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]
    static extern int RegDeleteKeyTransacted(IntPtr root,string path,int view,int reserved,SafeFileHandle t,IntPtr unused);

    public PairTransaction()
    {
        tx=CreateTransaction(IntPtr.Zero,IntPtr.Zero,0,0,0,60000,IntPtr.Zero);
        if (tx.IsInvalid) Check(Marshal.GetLastWin32Error());
    }

    static void Check(int status)
    {
        if (status==5) throw new UnauthorizedAccessException("Windows 拒絕存取受保護的配對登錄。程式不會修改權限。");
        if (status!=0) throw new Win32Exception(status,"Windows 登錄交易錯誤 "+status+"。");
    }

    SafeRegistryHandle Open(string path, int access)
    {
        SafeRegistryHandle key;
        int rc=RegOpenKeyTransacted(Machine,path,0,access,out key,tx,IntPtr.Zero);
        if (rc==2) return null;
        Check(rc);
        return key;
    }

    public bool AssociationExists(OfflinePair p,bool prepare)
    {
        using (var key=Open(p.Association,prepare ? Query|Enumerate|Set|Delete : Query)) return key!=null;
    }

    public bool BondExists(OfflinePair p,bool prepare)
    {
        if (p.Le)
        {
            using (var key=Open(p.Radio+"\\"+p.Device,prepare ? Query|Delete : Query)) return key!=null;
        }
        using (var key=Open(p.Radio,prepare ? Query|Set : Query))
        {
            if (key==null) return false;
            // 只核對確切值名，不要求內容、類型或長度。
            int rc=RegQueryValueEx(key,p.Device,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
            if (rc==2) return false;
            Check(rc);
            return true;
        }
    }

    public void Revoke(OfflinePair p)
    {
        if (p.Le)
            Check(RegDeleteKeyTransacted(Machine,p.Radio+"\\"+p.Device,0,0,tx,IntPtr.Zero));
        else
        {
            using (var key=Open(p.Radio,Set))
            {
                if (key==null) throw new IOException("指定的配對記錄已變更。");
                Check(RegDeleteValue(key,p.Device));
            }
        }
        using (var key=Open(p.Association,Query|Enumerate|Set|Delete))
        {
            if (key==null) throw new IOException("指定的裝置關聯已變更。");
            Check(RegDeleteTree(key,IntPtr.Zero));
        }
        Check(RegDeleteKeyTransacted(Machine,p.Association,0,0,tx,IntPtr.Zero));
    }

    public void Commit()
    {
        if (!CommitTransaction(tx)) Check(Marshal.GetLastWin32Error());
    }
    public void Dispose() { tx.Dispose(); }
}
#endif

