using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal static class Job
{
    internal const string Prefix="BluetoothPairs-", Helper="PairMaintenance.exe", Ticket="pairs.txt", Result="result.txt";
    internal static readonly string Root=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

    internal static bool ValidDirectory(string dir)
    {
        var name=Path.GetFileName(dir);
        Guid id;
        return !String.IsNullOrEmpty(Root) && String.Equals(Path.GetDirectoryName(dir),Root,StringComparison.OrdinalIgnoreCase)
            && name.StartsWith(Prefix,StringComparison.Ordinal) &&
            Guid.TryParseExact(name.Substring(Prefix.Length),"N",out id) && name==Prefix+id.ToString("N");
    }

    internal static void CheckPath(string path)
    {
        for (string p=path;p!=null;p=Path.GetDirectoryName(p))
            if ((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0) throw new IOException("偵測到不安全的目錄連結。");
    }

    internal static bool ValidHost(bool system,string executable,string service)
    {
        string dir=Path.GetDirectoryName(executable);
        return system && ValidDirectory(dir) && Path.GetFileName(executable)==Helper && service==Path.GetFileName(dir);
    }

    internal static bool Matches(byte[] image,string expected)
    {
        using (var h=SHA256.Create()) return BitConverter.ToString(h.ComputeHash(image)).Replace("-","")==expected;
    }

#if !READONLY
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    internal static extern IntPtr OpenSCManager(string server,string db,int access);
    [DllImport("advapi32.dll",SetLastError=true)]
    internal static extern bool DeleteService(IntPtr service);
    [DllImport("advapi32.dll")]
    internal static extern bool CloseServiceHandle(IntPtr handle);
    [StructLayout(LayoutKind.Sequential)]
    internal struct Status { public int type,state,accepted,exit,specific,checkpoint,hint; }
    [DllImport("advapi32.dll",SetLastError=true)]
    internal static extern bool QueryServiceStatus(IntPtr service,out Status status);
    internal static bool Mark(IntPtr service)
    {
        return DeleteService(service) || Marshal.GetLastWin32Error()==1072;
    }
#endif
}

#if MAINTENANCE
internal sealed class PairMaintenance : ServiceBase
{
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr OpenService(IntPtr manager,string name,int access);

    [DllImport("bthprops.cpl",SetLastError=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern IntPtr BluetoothFindFirstRadio(ref int size,out Microsoft.Win32.SafeHandles.SafeFileHandle handle);
    [DllImport("bthprops.cpl",SetLastError=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool BluetoothFindNextRadio(IntPtr find,out Microsoft.Win32.SafeHandles.SafeFileHandle handle);
    [DllImport("bthprops.cpl")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool BluetoothFindRadioClose(IntPtr find);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Info
    {
        public uint size;
        public ulong address;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=248)] public string name;
        public uint deviceClass;
        public ushort version, manufacturer;
    }
    [DllImport("bthprops.cpl")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int BluetoothGetRadioInfo(Microsoft.Win32.SafeHandles.SafeFileHandle handle,ref Info info);

    static bool Absent(List<OfflinePair> targets)
    {
        int size=4;
        Microsoft.Win32.SafeHandles.SafeFileHandle handle;
        var find=BluetoothFindFirstRadio(ref size,out handle);
        if (find==IntPtr.Zero) return Marshal.GetLastWin32Error()==259;
        try
        {
            do
            {
                using (handle)
                {
                    var info=new Info{size=(uint)Marshal.SizeOf(typeof(Info))};
                    if (BluetoothGetRadioInfo(handle,ref info)!=0 || info.address==0 || info.address>=0xffffffffffffUL ||
                        targets.Any(p=>p.Local==info.address.ToString("X12"))) return false;
                }
            } while (BluetoothFindNextRadio(find,out handle));
            return Marshal.GetLastWin32Error()==259;
        }
        finally { BluetoothFindRadioClose(find); }
    }

    static readonly string Image=Assembly.GetExecutingAssembly().Location;
    static readonly string Dir=Path.GetDirectoryName(Image);

    static void Main(string[] args)
    {
        if (args.Length!=0 || Environment.UserInteractive ||
            !Job.ValidHost(WindowsIdentity.GetCurrent().IsSystem,Image,Path.GetFileName(Dir))) return;
        Job.CheckPath(Image);
        Run(new PairMaintenance { ServiceName=Path.GetFileName(Dir), AutoLog=false, CanStop=false });
    }

    protected override void OnStart(string[] args)
    {
        if (args.Length!=0) throw new InvalidOperationException();
        var manager=Job.OpenSCManager(null,null,1);
        if (manager==IntPtr.Zero) throw new Win32Exception();
        IntPtr handle=IntPtr.Zero;
        try
        {
            handle=OpenService(manager,ServiceName,0x10004);
            if (handle==IntPtr.Zero) throw new Win32Exception();
            if (!Job.Mark(handle))
            {
                Job.CloseServiceHandle(handle);
                throw new Win32Exception();
            }
        }
        finally { Job.CloseServiceHandle(manager); }
        if (!ThreadPool.QueueUserWorkItem(delegate
        {
            var result=OfflinePair.Outcome.WrongJob;
            try
            {
                // ServiceBase 會在 OnStart 返回後才切換成 Running。
                Job.Status status;
                for (int i=0; ;i++)
                {
                    if (!Job.QueryServiceStatus(handle,out status) || i>=200)
                        throw new InvalidOperationException();
                    if (status.state==4) break;
                    if (status.state!=2) throw new InvalidOperationException();
                    Thread.Sleep(50);
                }
                var file=Path.Combine(Dir,Job.Ticket);
                Job.CheckPath(file);
                if (new FileInfo(file).Length<=24576)
                    result=OfflinePair.RevokeBatch(File.ReadAllLines(file),()=>new PairTransaction(),Absent);
            }
            catch (Exception) { result=OfflinePair.Outcome.Unknown; }
            finally { Job.CloseServiceHandle(handle); }
            try
            {
                using (var f=new FileStream(Path.Combine(Dir,Job.Result),FileMode.CreateNew,FileAccess.Write))
                    f.WriteByte((byte)result);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            finally { Stop(); }
        }))
        {
            Job.CloseServiceHandle(handle);
            throw new InvalidOperationException();
        }
    }
}
#elif !READONLY
internal static class MaintenanceClient
{
    [StructLayout(LayoutKind.Sequential)]
    struct Attributes { public int size; public IntPtr descriptor; public int inherit; }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateDirectory(string path,ref Attributes attr);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr CreateService(IntPtr scm,string name,string display,int rights,int type,int start,int error,
        string file,string group,IntPtr tag,string dependencies,string account,string password);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool StartService(IntPtr service,int count,IntPtr args);

    static void CreatePrivateDirectory(string directory)
    {
        Job.CheckPath(Job.Root);
        var sd=new RawSecurityDescriptor("O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;RC;;;OW)");
        var bytes=new byte[sd.BinaryLength];
        sd.GetBinaryForm(bytes,0);
        var pinned=GCHandle.Alloc(bytes,GCHandleType.Pinned);
        try
        {
            var attr=new Attributes {size=Marshal.SizeOf(typeof(Attributes)),descriptor=pinned.AddrOfPinnedObject()};
            if (!CreateDirectory(directory,ref attr)) throw new Win32Exception();
        }
        finally { pinned.Free(); }
    }

    static void Deploy(string image)
    {
        using (var payload=Assembly.GetExecutingAssembly().GetManifestResourceStream("PairMaintenance"))
        using (var f=new FileStream(image,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            payload.CopyTo(f);
        if (!Job.Matches(File.ReadAllBytes(image),Payload.Hash))
            throw new InvalidDataException("維護程式驗證失敗。");
    }

    static OfflinePair.Outcome Execute(string[] entries)
    {
        if (!Snapshot.Admin) return OfflinePair.Outcome.Denied;
        OfflinePair.Decode(entries);
        string name=Job.Prefix+Guid.NewGuid().ToString("N");
        string dir=Path.Combine(Job.Root,name);
        if (!Job.ValidDirectory(dir)) throw new IOException("找不到安全的維護目錄。");
        string image=Path.Combine(dir,Job.Helper), ticket=Path.Combine(dir,Job.Ticket), result=Path.Combine(dir,Job.Result);
        bool marked=false, stopped=true;
        IntPtr manager=IntPtr.Zero, service=IntPtr.Zero;
        CreatePrivateDirectory(dir);
        try
        {
            Job.CheckPath(dir);
            Deploy(image);
            using (var file=new FileStream(ticket,FileMode.CreateNew,FileAccess.Write))
            using (var writer=new StreamWriter(file,Encoding.ASCII))
                foreach (var line in entries) writer.WriteLine(line);
            manager=Job.OpenSCManager(null,null,3);
            if (manager==IntPtr.Zero) throw new Win32Exception();
            service=CreateService(manager,name,name,0x10014,16,3,1,"\""+image+"\"",null,IntPtr.Zero,null,null,null);
            if (service==IntPtr.Zero) throw new Win32Exception();
            if (!StartService(service,0,IntPtr.Zero)) throw new Win32Exception();
            stopped=false;
            for (int i=0;i<300;i++)
            {
                Job.Status state;
                if (!Job.QueryServiceStatus(service,out state)) throw new Win32Exception();
                if (state.state==1) { stopped=true; break; }
                Thread.Sleep(200);
            }
            if (!stopped) throw new System.TimeoutException("維護服務尚未結束。");
            Job.CheckPath(result);
            var bytes=File.ReadAllBytes(result);
            return bytes.Length==1 ? (OfflinePair.Outcome)bytes[0] : OfflinePair.Outcome.Unknown;
        }
        finally
        {
            if (service!=IntPtr.Zero)
            {
                if (!marked) marked=Job.Mark(service);
                Job.CloseServiceHandle(service);
            }
            if (manager!=IntPtr.Zero) Job.CloseServiceHandle(manager);
            if (stopped)
            {
                for (int i=0;i<20;i++)
                {
                    try
                    {
                        Job.CheckPath(dir);
                        File.Delete(ticket); File.Delete(result); File.Delete(image);
                        Directory.Delete(dir,false);
                        break;
                    }
                    catch (IOException) { Thread.Sleep(120); }
                    catch (UnauthorizedAccessException) { break; }
                }
            }
            if (service!=IntPtr.Zero && !marked) throw new IOException("無法確認服務已標記刪除，請檢查 "+name+"。");
            if (Directory.Exists(dir)) throw new IOException("維護作業或清理未完成，請檢查 "+dir+"。");
        }
    }

    internal static Task<OfflinePair.Outcome> Start(string[] entries)
    {
        return Task.Run(()=>Execute(entries));
    }
}
#endif

