using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class Tests
{
    static int checks;
    static void Assert(bool test, string name)
    {
        if (!test) { Console.WriteLine("Failure: "+name); throw new Exception(name); }
        checks++;
    }

    static void TestLogic()
    {
        const string id=@"BTHENUM\DEV_112233445566\A&F1A1&0&BluetoothDevice_112233445566";
        const string parent=@"BTH\MS_BTHBRB\7&321&1&1";
        const string service=@"BTHENUM\{0000110B-0000-1000-8000-00805F9B34FB}_LOCALMFG&000A\A&F1A1&0&112233445566_C00000000";
        var old=Entry.Offline(id,"耳機",false,parent,false);
        Assert(old!=null && old.Remote=="11:22:33:44:55:66","classic");
        Assert(Entry.Offline(@"BTHLE\Dev_112233445566\A&F1A1&0&112233445566","滑鼠",false,
            @"BTH\MS_BTHLE\8&11&0&3",false).Le,"LE");
        Assert(Entry.Offline(id,"test",true,parent,false)==null,"present");
        Assert(Entry.Offline(id,"test",false,parent,true)==null,"present parent");
        Assert(Entry.Offline(id,"test",false,parent,null)==null,"unknown parent");
        Assert(Entry.Offline(id,"test",null,parent,false)==null,"unknown state");
        foreach (string s in new[] { id+"*",id+"\n",id+"\" /subtree",id+" ",id.Replace("Device_11","Device_22"),
                @"USB\VID_1122&PID_3322\A&1234&1",parent,service })
            Assert(Entry.Offline(s,"test",false,parent,false)==null,"invalid id");
        old.Container=Guid.NewGuid();
        Assert(old.MatchesService(service,parent,false,old.Container),"same service");
        Assert(!old.MatchesService(service,parent,true,old.Container),"present service");
        Assert(!old.MatchesService(service,parent,false,Guid.Empty),"no container");
        Assert(!old.MatchesService(service,parent+"2",false,old.Container),"other radio");
        Assert(!old.MatchesService(service,parent,false,Guid.NewGuid()),"other container");
        Assert(!old.MatchesService(service.Replace("1122","7788"),parent,false,old.Container),"other endpoint");
        Assert(!old.MatchesService(service.Replace("F1A1","F1A2"),parent,false,old.Container),"other link");
        Assert(!old.MatchesService(service+"\"",parent,false,old.Container),"service input");
        var scan=new Snapshot();
        scan.AllIds.Add(id);
        Assert(!scan.Verified(old,null),"main still present");
        old.Services.Add(service);
        scan.AllIds.Clear();
        scan.AllIds.Add(service);
        Assert(!scan.Verified(old,null),"service still present");
        scan.AllIds.Clear();
        Assert(!scan.Verified(old,"error"),"error never success");
        Assert(scan.Verified(old,null),"removed");
        var a=Entry.Pair("Bluetooth#Bluetooth11:22:AA:BB:CC:DD-11:22:33:44:55:66",false,"藍牙耳機");
        var b=Entry.Pair("Bluetooth#Bluetooth11:22:AA:BB:CC:EE-11:22:33:44:55:66",false,"藍牙耳機");
        var le=Entry.Pair("BluetoothLE#BluetoothLE11:22:AA:BB:CC:DD-11:22:33:44:55:67",true,"軌跡球");
        scan.Current=a.Source;
        scan.UniqueRadio=true;
        scan.Rows.Add(a);
        Assert(scan.CanUseAddress(a),"native unique");
        scan.UniqueRadio=false;
        Assert(!scan.CanUseAddress(a),"ambiguous radio");
        scan.UniqueRadio=true;
        scan.Rows.Add(b);
        scan.Rows.Add(le);
        Assert(!scan.CanUseAddress(a) && !scan.CanUseAddress(b),"duplicate address");
        Assert(!scan.CanUseAddress(le),"LE");
        Assert(scan.Recheck(Entry.Pair(a.Id,false,"其他名稱"))==null,"device changed");
        using (var w=new Window(false))
        {
            using (var plain=new Form())
                Assert(w.ShowIcon && (w.Icon!=plain.Icon || new Uri(Application.ExecutablePath).IsUnc),"主視窗使用自訂圖示");
            w.ShowRows(scan,new List<Entry>());
            Assert(w.Selected().Count==0,"default selection");
            w.ShowRows(scan,new List<Entry>{b});
            Assert(w.Selected().Single()==b,"same name");
            scan.Rows.Reverse();
            w.ShowRows(scan,w.Selected());
            Assert(w.Selected().Single()==b,"keep selection");
            w.ShowRows(scan,new List<Entry>{a,b});
            Assert(w.Selected().Count==2,"multi");
            using (var dialog=w.Review(w.Selected()))
            {
                Assert(dialog.ShowIcon && dialog.Icon==w.Icon,"確認視窗沿用主視窗圖示");
                Assert(dialog.AcceptButton==dialog.CancelButton,"safe default");
                dialog.Shown += delegate { dialog.CancelButton.PerformClick(); };
                Assert(dialog.ShowDialog()==DialogResult.Cancel,"cancelled");
            }
        }
    }

    sealed class Fake : OfflinePair.Store
    {
        internal bool committed, denied, missing, fail, stale;
        internal readonly List<string> staged=new List<string>();
        public bool AssociationExists(OfflinePair p,bool prepare)
        {
            if (prepare && denied && p.Le) throw new UnauthorizedAccessException();
            return !committed || stale;
        }
        public bool BondExists(OfflinePair p,bool prepare) { return !missing && !committed; }
        public void Revoke(OfflinePair p)
        {
            if (fail && staged.Count==1) throw new IOException();
            staged.Add(p.Radio+"|"+(p.Le ? "LE" : "BT")+"|"+p.Device+"|"+p.Association);
        }
        public void Commit() { committed=true; }
        public void Dispose() { }
    }

    static void TestOffline()
    {
        var a=Entry.Pair("Bluetooth#Bluetooth11:22:AA:BB:CC:DD-11:22:33:44:55:66",false,"同名");
        var b=Entry.Pair("Bluetooth#Bluetooth11:22:AA:BB:CC:EE-11:22:33:44:55:66",false,"同名");
        var c=Entry.Pair("BluetoothLE#BluetoothLE11:22:AA:BB:CC:DD-11:22:33:44:55:66",true,"同名");
        a.ConfirmedOffline=b.ConfirmedOffline=c.ConfirmedOffline=true;
        var list=new List<Entry>{a,b,c};
        var s=new Snapshot{Current="11:22:AA:BB:CC:AB",UniqueRadio=true};
        s.Rows.AddRange(list);
        var after=new Snapshot();
        Fake tx=null;
        bool checkedRadio=true, confirmed=true, admin=true;
        Func<string[],Task<OfflinePair.Outcome>> execute=lines=>
            Task.FromResult(OfflinePair.RevokeBatch(lines,()=>tx,targets=>checkedRadio));
        Func<string> run=()=>OfflinePair.Run(list,confirmed,admin,
            ()=>Task.FromResult(tx.committed ? after : s),execute).GetAwaiter().GetResult();
        tx=new Fake();
        Assert(run()==null && tx.committed && tx.staged.Distinct().Count()==3,"two adapters three targets");
        Assert(tx.staged[0].EndsWith(@"1122AABBCCDD|BT|112233445566|SYSTEM\CurrentControlSet\Services\DeviceAssociationService\State\Store\"+a.Id),"exact classic");
        Assert(tx.staged[2].Contains(@"BTHPORT\Parameters\Keys\1122AABBCCDD|LE|112233445566|"),"exact LE");
        s.UniqueRadio=false;
        s.NoRadio=true;
        tx=new Fake();
        Assert(run()==null && tx.committed,"verified absent radio");
        tx=new Fake();
        s.NoRadio=false;
        Assert(run()!=null && !tx.committed,"unknown radio");
        s.UniqueRadio=true;
        s.Current=a.Source;
        Assert(run()!=null && tx.staged.Count==0,"source active");
        s.Current="11:22:AA:BB:CC:AB";
        c.Connected=true;
        Assert(run()!=null && tx.staged.Count==0,"connected");
        c.Connected=false;
        c.ConfirmedOffline=false;
        Assert(run()!=null && tx.staged.Count==0,"unknown endpoint");
        c.ConfirmedOffline=true;
        checkedRadio=false;
        Assert(run()!=null && tx.staged.Count==0,"service radio check");
        checkedRadio=true;
        confirmed=false;
        Assert(run()!=null && tx.staged.Count==0,"no consent");
        confirmed=true;
        admin=false;
        Assert(run()!=null && tx.staged.Count==0,"unprivileged");
        admin=true;
        tx=new Fake {denied=true};
        Assert(run()!=null && tx.staged.Count==0 && !tx.committed,"access denied on last entry");
        tx=new Fake {missing=true};
        Assert(run()!=null && tx.staged.Count==0 && !tx.committed,"missing record");
        tx=new Fake {fail=true};
        Assert(run()!=null && tx.staged.Count==1 && !tx.committed,"partial staging rolled back");
        tx=new Fake {stale=true};
        Assert(run()!=null && tx.committed,"registry verification failed");
        after.AllIds.Add(a.Id);
        tx=new Fake();
        Assert(run()!=null && tx.committed,"WinRT stale");
        after.AllIds.Clear();
        tx=new Fake();
        int calls=0;
        Assert(OfflinePair.RevokeBatch(list.Select(OfflinePair.Encode).ToArray(),()=>tx,t=>++calls<3)
            ==OfflinePair.Outcome.ReceiverPresent && !tx.committed,"radio changed before commit");
        string line=OfflinePair.Encode(a);
        foreach (var bad in new[] {line+"|x",line.Replace("BT|","LE|"),line.Replace(a.Id,a.Id+@"\*"),
            line.Replace("|"+a.Source,"|"+b.Source),line.Replace("11:22:33:44:55:66","00:00:00:00:00:00"),line+" ",
            line.Replace("11:22:33:44:55:66",a.Source),line.Replace("Bluetooth#","Bluetooth#\n")})
        {
            tx=new Fake();
            Assert(OfflinePair.RevokeBatch(new[]{bad},()=>tx,t=>true)==OfflinePair.Outcome.WrongJob && !tx.committed,"invalid ticket");
        }
        Assert(OfflinePair.RevokeBatch(new[]{line,line},()=>tx,t=>true)==OfflinePair.Outcome.WrongJob,"duplicate");
        string job=Job.Prefix+Guid.NewGuid().ToString("N");
        string image=Path.Combine(Job.Root,job,Job.Helper);
        Assert(Job.ValidHost(true,image,job),"expected helper");
        Assert(!Job.ValidHost(false,image,job),"not system");
        Assert(!Job.ValidHost(true,image+"x",job),"renamed binary");
        Assert(!Job.ValidHost(true,image,job+"a"),"wrong service");
        Assert(!Job.ValidHost(true,Path.Combine(Path.GetTempPath(),job,Job.Helper),job),"writable folder");
        Assert(!Job.Matches(new byte[]{0},"INVALID"),"invalid payload");
        using (var w=new Window(false,Window.Fingerprint(b)))
        {
            w.ShowRows(s,new List<Entry>());
            Assert(w.Selected().Single()==b,"recover selected only");
            using (var dialog=w.Review(list))
            {
                Assert(dialog.Text.Contains("離線解除") && dialog.Controls.OfType<Label>().Any(x=>x.Text.Contains("LocalSystem")),"service warning");
                dialog.Shown+=delegate { dialog.CancelButton.PerformClick(); };
                Assert(dialog.ShowDialog()==DialogResult.Cancel,"cancel bypasses service");
            }
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (args.Contains("--preview")) { Application.Run(new Window(args.Contains("--offline"))); return 0; }
        TestLogic();
        TestOffline();
        foreach (bool offline in new[] { false,true })
        {
            var result=Snapshot.Read(offline).GetAwaiter().GetResult();
            if (!offline) Console.WriteLine("Offline AEP candidates: "+result.Rows.Count(e=>e.Source!=result.Current && e.ConfirmedOffline));
            Console.WriteLine("{0}: rows={1} unsupported={2} services={3} defaultRadio={4}",
                offline ? "Offline":"Pairs", result.Rows.Count,result.Unsupported,
                result.Rows.Sum(x=>x.Services.Count),result.Current!=null);
            using (var app=new Window(offline))
            {
                var wait=new Timer {Interval=150};
                int ticks=0;
                wait.Tick+=delegate {
                    if (++ticks>160) throw new Exception("UI timeout");
                    if (app.table.Enabled && app.table.Rows.Count==result.Rows.Count)
                    {
                        Assert(app.Selected().Count==0,"no default writes");
                        Assert(app.table.Width>0 && app.table.Height>0,"grid rendered");
                        Console.WriteLine("UI: {0} x {1} grid={2} x {3}",app.Width,app.Height,app.table.Width,app.table.Height);
                        wait.Stop();
                        app.Close();
                    }
                };
                wait.Start();
                Application.Run(app);
                wait.Dispose();
            }
        }
        Console.WriteLine("Passed {0} checks. Read-only QA.",checks);
        return 0;
    }
}


