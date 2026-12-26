using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class Window : Form
{
    static readonly Color Navy = Color.FromArgb(22,46,72);
    static readonly Color Teal = Color.FromArgb(0,99,103);
    static readonly Color Rust = Color.FromArgb(162,55,29);
    static readonly Color Paper = Color.FromArgb(245,248,250);
    static readonly Color Border = Color.FromArgb(216,226,231);

    readonly Label radio = Line(), hint = Line(), count = Line(), status = Line();
    readonly Button pairs = MakeButton("解除配對"), nodes = MakeButton("清除離線裝置");
    readonly Button refresh = MakeButton("重新整理"), action = MakeButton("解除所選配對");
    internal readonly DataGridView table = new DataGridView();
    readonly Timer timer = new Timer { Interval=5000 };
    bool offline, busy, writing;
    string lastRadio, current;
    string[] restore;
    int unsupported;
    readonly int unit;
    int Px(int n) { return (int)Math.Round(n*unit/96.0); }

    static Label Line()
    {
        return new Label { Dock=DockStyle.Fill, TextAlign=ContentAlignment.MiddleLeft,
            AutoEllipsis=true, UseMnemonic=false, Margin=Padding.Empty };
    }

    static Button MakeButton(string label)
    {
        var b = new Button { Dock=DockStyle.Fill, FlatStyle=FlatStyle.Flat, Text=label,
            BackColor=Color.White, ForeColor=Navy, Cursor=Cursors.Hand, UseVisualStyleBackColor=false };
        b.FlatAppearance.BorderColor = Border;
        return b;
    }

    TableLayoutPanel LayoutGrid(params int[] widths)
    {
        var g = new TableLayoutPanel { Dock=DockStyle.Fill, Margin=Padding.Empty,
            RowCount=1, ColumnCount=widths.Length };
        foreach (int w in widths) g.ColumnStyles.Add(w == 0 ? new ColumnStyle(SizeType.Percent,100)
                                                           : new ColumnStyle(SizeType.Absolute,Px(w)));
        return g;
    }

    internal Window(bool showOffline, params string[] review)
    {
        restore=review;
        // .NET Framework 無法從 UNC 路徑擷取圖示，改用預設圖示。
        string path=Application.ExecutablePath;
        if (!new Uri(path).IsUnc) Icon=Icon.ExtractAssociatedIcon(path);
        using (Graphics g=Graphics.FromHwnd(IntPtr.Zero)) unit=(int)g.DpiX;
        AutoScaleMode=AutoScaleMode.None;
        Font=new Font("Microsoft JhengHei UI",10);
        BackColor=Paper;
        ForeColor=Navy;
        Text="藍牙配對管理" + (Snapshot.Admin ? "  •  系統管理員" : "");
#if READONLY
        Text+="  •  唯讀測試";
#endif
        StartPosition=FormStartPosition.CenterScreen;
        var area=Screen.PrimaryScreen.WorkingArea;
        Size=new Size(Math.Min(Px(1030),area.Width),Math.Min(Px(625),area.Height));
        MinimumSize=new Size(Math.Min(Px(740),area.Width),Math.Min(Px(455),area.Height));
        var outer=LayoutGrid(0);
        outer.RowCount=6;
        foreach (int h in new[] {70,59,66,0,58,42})
            outer.RowStyles.Add(h==0 ? new RowStyle(SizeType.Percent,100) : new RowStyle(SizeType.Absolute,Px(h)));
        Controls.Add(outer);
        var header=LayoutGrid(230,0);
        header.BackColor=Navy; header.ForeColor=Color.White;
        header.Padding=new Padding(Px(22),0,Px(22),0);
        var title=Line();
        title.Text="藍牙配對管理";
        title.Font=new Font(Font.FontFamily,17,FontStyle.Bold);
        header.Controls.Add(title,0,0);
        radio.TextAlign=ContentAlignment.MiddleRight;
        radio.ForeColor=Color.FromArgb(190,235,232);
        header.Controls.Add(radio,1,0);
        outer.Controls.Add(header,0,0);

        var nav=LayoutGrid(130,157,0,122);
        nav.Padding=new Padding(Px(16),Px(10),Px(16),Px(2));
        nav.Controls.Add(pairs,0,0); nav.Controls.Add(nodes,1,0); nav.Controls.Add(refresh,3,0);
        outer.Controls.Add(nav,0,1);
        hint.Margin=new Padding(Px(22),0,Px(22),0);
        outer.Controls.Add(hint,0,2);
        table.Dock=DockStyle.Fill;
        table.Margin=new Padding(Px(19),0,Px(19),0);
        table.BackgroundColor=Color.White;
        table.BorderStyle=BorderStyle.None;
        table.EnableHeadersVisualStyles=false;
        table.ColumnHeadersDefaultCellStyle.BackColor=Color.FromArgb(225,235,240);
        table.ColumnHeadersDefaultCellStyle.ForeColor=Navy;
        table.ColumnHeadersDefaultCellStyle.SelectionBackColor=table.ColumnHeadersDefaultCellStyle.BackColor;
        table.ColumnHeadersHeight=Px(37);
        table.RowTemplate.Height=Px(43);
        table.RowHeadersVisible=false;
        table.AllowUserToAddRows=table.AllowUserToDeleteRows=table.AllowUserToResizeRows=false;
        table.MultiSelect=false;
        table.GridColor=Border;
        table.CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal;
        table.ColumnHeadersBorderStyle=DataGridViewHeaderBorderStyle.None;
        table.DefaultCellStyle.Padding=new Padding(Px(4),0,Px(4),0);
        table.DefaultCellStyle.SelectionBackColor=Color.FromArgb(209,239,236);
        table.DefaultCellStyle.SelectionForeColor=Navy;
        table.AlternatingRowsDefaultCellStyle.BackColor=Color.FromArgb(250,252,253);
        table.SelectionMode=DataGridViewSelectionMode.FullRowSelect;
        table.AccessibleName="勾選要處理的藍牙裝置";
        table.Columns.Add(new DataGridViewCheckBoxColumn {HeaderText="選取",Width=Px(60),Resizable=DataGridViewTriState.False});
        AddColumn("裝置名稱",32,135); AddColumn("類型",10,73); AddColumn("裝置位址",20,166);
        AddColumn("來源接收器",24,175); AddColumn("狀態",14,117);
        table.CurrentCellDirtyStateChanged += delegate {
            if (table.IsCurrentCellDirty) table.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        table.CellValueChanged += delegate { if (!busy) UpdateCount(); };
        outer.Controls.Add(table,0,3);
        var bottom=LayoutGrid(0,210);
        bottom.Padding=new Padding(Px(20),Px(6),Px(16),Px(6));
        bottom.Controls.Add(count,0,0); bottom.Controls.Add(action,1,0);
        outer.Controls.Add(bottom,0,4);
        status.Padding=new Padding(Px(20),0,Px(16),0);
        status.BackColor=Color.FromArgb(228,240,241);
        outer.Controls.Add(status,0,5);

        pairs.Click += async delegate { await Change(false); };
        nodes.Click += async delegate { await Change(true); };
        refresh.Click += async delegate { await Reload(false); };
        action.Click += async delegate { await RunSelected(); };
        timer.Tick += async delegate { if (!busy) await Reload(true); };
        Shown += async delegate { await Change(showOffline); };
        FormClosing += delegate(object sender,FormClosingEventArgs e) { if (writing) e.Cancel=true; };
        FormClosed += delegate { timer.Dispose(); };
    }

    void AddColumn(string title, int weight, int min)
    {
        table.Columns.Add(new DataGridViewTextBoxColumn { HeaderText=title, ReadOnly=true,
            SortMode=DataGridViewColumnSortMode.NotSortable, MinimumWidth=Px(min),
            FillWeight=weight, AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill });
    }

    internal List<Entry> Selected()
    {
        return table.Rows.Cast<DataGridViewRow>().Where(r=>r.Tag!=null && true.Equals(r.Cells[0].Value))
            .Select(r=>(Entry)r.Tag).ToList();
    }

    // 提權重開時傳遞選取指紋，命令列不包含藍牙位址，也不能直接觸發移除。
    internal static string Fingerprint(Entry e)
    {
        using (var hash=SHA256.Create())
            return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(e.Id+"\n"+e.Name))).Replace("-","");
    }

    bool Other(Entry e) { return !offline && e.Source!=current; }

#if READONLY
    bool NeedAdmin { get { return false; } }
#else
    bool NeedAdmin { get { return (offline || Selected().Any(Other)) && !Snapshot.Admin; } }
#endif

    void UpdateCount()
    {
        var selected=Selected();
        int n=selected.Count;
        bool foreign=selected.Any(Other);
        count.Text=String.Format("共 {0} 筆　已選 {1} 筆",table.Rows.Count,n)
            + (unsupported>0 ? "　另有 "+unsupported+" 筆無法辨識" : "");
        action.Text=foreign ? (NeedAdmin ? "離線解除配對（管理員）" : "離線解除配對") :
                    NeedAdmin ? "以系統管理員重開" : offline ? "清除所選離線裝置" : "解除所選配對";
        action.Enabled=!busy && (NeedAdmin || n!=0);
        action.BackColor=action.Enabled ? (NeedAdmin ? Teal : Rust) : Border;
        action.ForeColor=Color.White;
    }

    void Busy(bool loading)
    {
        busy=loading;
        timer.Enabled=!loading;
        pairs.Enabled=nodes.Enabled=refresh.Enabled=table.Enabled=!loading;
        UpdateCount();
    }

    async Task Change(bool old)
    {
        if (busy) return;
        if (offline!=old) table.Rows.Clear();
        offline=old;
        nodes.BackColor=pairs.ForeColor=old ? Teal : Color.White;
        pairs.BackColor=nodes.ForeColor=old ? Color.White : Teal;
        hint.ForeColor=old ? Rust : Navy;
        hint.Text=old
            ? "只列出裝置與藍牙列舉器都不在場的舊紀錄。清除主裝置後，服務或配對可能保留，重插接收器時可能再出現。"
            : "勾選要解除的配對，請核對裝置與接收器位址。其他接收器的配對將使用離線解除，需要管理員權限。";
        await Reload(false);
    }

    internal void ShowRows(Snapshot s, List<Entry> keep)
    {
        table.Rows.Clear();
        current=s.Current;
        lastRadio=s.RadioLabel;
        radio.Text="目前接收器　"+lastRadio;
        unsupported=s.Unsupported;
        foreach (var e in s.Rows.OrderBy(e=>e.Name).ThenBy(e=>e.Source).ThenBy(e=>e.Remote))
        {
            string state=offline ? "離線 · "+e.Services.Count+" 服務" : e.Connected ? "已連線" : e.Source==s.Current ? "目前接收器" : "離線解除";
            bool check=keep.Any(x=>x.Id==e.Id && x.Name==e.Name) || (restore.Length>0 && restore.Contains(Fingerprint(e)));
            var row=table.Rows[table.Rows.Add(check,e.Name,e.Kind,e.Remote,e.Source,state)];
            row.Tag=e;
            row.Cells[4].ToolTipText=e.Id;
            row.Cells[5].Style.ForeColor=e.Connected ? Rust : Teal;
        }
        table.CurrentCell=null;
        restore=new string[0];
    }

    void Note(string message, bool warn)
    {
        status.ForeColor=warn ? Rust : Teal;
        status.Text=message;
    }

    async Task Reload(bool auto)
    {
        if (busy) return;
        if (auto)
        {
            timer.Stop();
            try
            {
                var now=new Snapshot();
                await now.GetRadio();
                if (busy || IsDisposed || now.RadioLabel==lastRadio) return;
            }
            catch (Exception) { if (!busy && !IsDisposed) Note("偵測失敗，請按「重新整理」。",true); return; }
            finally { if (!busy && !IsDisposed) timer.Start(); }
        }
        Busy(true);
        try
        {
            var list=await Snapshot.Read(offline);
            if (IsDisposed) return;
            ShowRows(list,Selected());
            Note(NeedAdmin ? "目前可預覽。以系統管理員重開後，請重新勾選裝置。" :
                 list.Rows.Count==0 ? "此清單目前沒有可處理的裝置。" :
                 auto ? "已偵測到接收器變更，請確認清單後再操作。" :
                 Selected().Count>0 ? "請重新核對勾選項目，再按按鈕確認。" : "只有在確認指定裝置後才會執行移除。",false);
        }
        catch (Exception ex)
        {
            if (!IsDisposed) { table.Rows.Clear(); Note("無法取得清單，請重新整理。"+ex.Message,true); }
        }
        finally { if (!IsDisposed) Busy(false); }
    }

    internal Form Review(List<Entry> list)
    {
        bool foreign=list.Any(Other);
        var box=new Form { Text=offline ? "確認清除離線裝置" : foreign ? "確認離線解除配對" : "確認解除配對",
            StartPosition=FormStartPosition.CenterParent, Font=Font, Icon=Icon, ShowInTaskbar=false,
            Size=new Size(Math.Min(Width,Px(850)),Math.Min(Height,Px(440))), MinimizeBox=false,
            MinimumSize=new Size(Px(520),Px(330)), BackColor=Paper, Padding=new Padding(Px(16)) };
        var top=Line();
        top.Dock=DockStyle.Top; top.Height=Px(foreign ? 112 : 82); top.ForeColor=Rust;
        top.Text="請核對以下 "+list.Count+" 筆裝置。"+(offline ?
            "將一併移除 "+list.Sum(e=>e.Services.Count)+" 個已核對的服務。其他服務及配對資料可能保留，重插接收器後可能再出現。" :
            (foreign ? "離線解除將建立一次性 LocalSystem 維護服務，刪除 Windows 登錄內所選配對的金鑰與裝置關聯，無法復原。完成後移除服務及暫存檔。" : "")+
            "解除配對會中斷連線，日後須重新配對。若包含鍵盤或滑鼠，請先準備其他輸入裝置。");
        var details=new TextBox { Dock=DockStyle.Fill, Multiline=true, ReadOnly=true, ScrollBars=ScrollBars.Vertical,
            AccessibleName="待確認裝置與位址", BackColor=Color.White, ForeColor=Navy,
            Text=String.Join("\r\n\r\n",list.Select((e,i)=>(i+1)+". "+(Other(e) ? "【離線解除】" : "")+e.Detail+"\r\n"+e.Id+
                (offline ? "\r\n同一裝置的離線服務共 "+e.Services.Count+" 個\r\n"+String.Join("\r\n",e.Services) : ""))) };
        var buttons=LayoutGrid(0,120,150);
        buttons.Dock=DockStyle.Bottom; buttons.Height=Px(52); buttons.Padding=new Padding(0,Px(7),0,0);
        var cancel=MakeButton("取消");
        cancel.DialogResult=DialogResult.Cancel;
        var confirm=MakeButton(offline ? "確認清除" : "確認解除");
        confirm.DialogResult=DialogResult.OK; confirm.BackColor=Rust; confirm.ForeColor=Color.White;
        buttons.Controls.Add(cancel,1,0); buttons.Controls.Add(confirm,2,0);
        box.CancelButton=cancel; box.AcceptButton=cancel;
        box.Controls.Add(details); box.Controls.Add(top); box.Controls.Add(buttons);
        box.Shown += delegate { details.Select(0,0); cancel.Focus(); };
        return box;
    }

    async Task RunSelected()
    {
        if (busy) return;
#if !READONLY
        if (NeedAdmin)
        {
            try
            {
                string args=offline ? "--offline" : "--review "+String.Join(" ",Selected().Select(Fingerprint));
                var info=new ProcessStartInfo(Application.ExecutablePath,args) { UseShellExecute=true,
                    Verb="runas",WorkingDirectory=Environment.SystemDirectory };
                using (Process.Start(info)) { Close(); }
            }
            catch (Exception ex) { Note("未以系統管理員開啟。"+ex.Message,true); }
            return;
        }
#endif
        var list=Selected();
        if (list.Count==0) return;
        Busy(true);
        try
        {
            bool confirmed;
            using (var box=Review(list)) confirmed=box.ShowDialog(this)==DialogResult.OK;
            if (!confirmed) return;
            writing=true;
            var lines=new List<string>();
            var pending=new List<Entry>();
            var foreign=list.Where(Other).ToList();
            string batchError=null;
            if (foreign.Count>0)
            {
                Note("正在核對 "+foreign.Count+" 筆離線配對並進行一次性維護…",false);
#if READONLY
                batchError="唯讀測試，未執行移除";
#else
                batchError=await OfflinePair.Run(foreign,confirmed,Snapshot.Admin,
                    () => Snapshot.Read(false), MaintenanceClient.Start);
#endif
            }
            int i=0;
            foreach (var e in list)
            {
                Note("處理中　"+(++i)+" / "+list.Count+"　"+e.Remote,false);
                string error;
                try
                {
                    if (Other(e)) error=batchError;
                    else if (batchError!=null) error="離線解除未完成，已略過此項。";
                    else error=await Snapshot.Remove(e,offline);
                }
                catch (Exception ex) { error=ex.Message; }
                if (error!=null) pending.Add(e);
                lines.Add(e.Detail+"\r\n"+(error!=null ? "未完成或未能驗證　"+error :
                          offline ? "已清除 Windows 離線主裝置和 "+e.Services.Count+" 個服務。" :
                          Other(e) ? "已離線解除並核對登錄與配對清單。服務已停止並標記刪除，暫存檔已清除。" : "已解除配對並確認清單。"));
            }
            if (offline)
            {
                try
                {
                    var scan=await Snapshot.Read(false);
                    for (int n=0;n<list.Count;n++)
                    {
                        bool seen=scan.Rows.Any(x=>x.Remote==list[n].Remote && x.Le==list[n].Le);
                        lines[n]+="\r\n"+(seen ? "仍有同位址配對，可能屬於其他接收器。" :
                            scan.Unsupported>0 ? "無法確認配對狀態。" : "未見同位址配對，未驗證金鑰。");
                    }
                }
                catch (Exception) { lines.Add("無法查詢清除後的配對狀態。"); }
            }
            try { ShowRows(await Snapshot.Read(offline),pending); }
            catch (Exception ex) { table.Rows.Clear(); lines.Add("清單更新失敗　"+ex.Message); }
            string summary="已確認完成 "+(list.Count-pending.Count)+" 筆，未完成或未確認 "+pending.Count+" 筆。";
            if (offline) summary+="若中途停止，部分服務可能已移除。重插接收器後舊配對可能再出現。";
            else if (pending.Count>0) summary+=batchError ?? "請查看各筆原因。";
            Note(summary,pending.Count>0);
            using (var report=new Form { Text="處理結果", StartPosition=FormStartPosition.CenterParent, Font=Font, Icon=Icon,
                        Size=new Size(Math.Min(Width,Px(820)),Math.Min(Height,Px(425))),ShowInTaskbar=false })
            {
                report.Controls.Add(new TextBox { Multiline=true, ReadOnly=true, Dock=DockStyle.Fill,
                    ScrollBars=ScrollBars.Vertical, Text=summary+"\r\n\r\n"+String.Join("\r\n\r\n",lines),
                    BackColor=Color.White, ForeColor=Navy, AccessibleName="處理結果" });
                var ok=MakeButton("關閉");
                ok.Dock=DockStyle.Bottom; ok.Height=Px(42); ok.DialogResult=DialogResult.OK;
                report.Controls.Add(ok);
                report.AcceptButton=ok; report.CancelButton=ok; report.ShowDialog(this);
            }
        }
        finally { writing=false; if (!IsDisposed) Busy(false); }
    }

    [STAThread]
    static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var ids=args.Length>1 && args[0]=="--review" && Snapshot.Admin ? args.Skip(1).ToArray() : new string[0];
        Application.Run(new Window(args.Length==1 && args[0]=="--offline",ids));
    }
}
