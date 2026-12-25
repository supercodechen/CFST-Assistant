using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml.Linq;

namespace CfstAssistant
{
    static class Program
    {
        public static readonly string Home = AppDomain.CurrentDomain.BaseDirectory;
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--test-worker") return SelfTest.Worker(args);
            if (args.Length > 0 && args[0] == "--self-test") return SelfTest.Run();
            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e) {
                MessageBox.Show(e.Exception.Message, "CFST 优选助手", MessageBoxButtons.OK, MessageBoxIcon.Error);
            };
            Application.Run(new MainForm(args.Contains("--ui-smoke")));
            return 0;
        }
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    }

    sealed class Options
    {
        public int Threads = 100, Probes = 8, Port = 443, Latency = 60, Downloads = 10, Duration = 10, Display = 10;
        public decimal Loss = 0, Speed = 0;
        public string Input = "ip.txt", Output = "result-first.csv", Url = "";
        public static string Quote(string text)
        {
            // Windows CommandLineToArgvW escaping; paths may contain spaces or end in a backslash.
            return "\"" + Regex.Replace(Regex.Replace(text,@"(\\*)""", "$1$1\\\""),@"(\\+)$", "$1$1") + "\"";
        }
        static string Token(string text) { return Regex.IsMatch(text, @"^[a-zA-Z0-9_.-]+$") ? text : Quote(text); }
        public string Arguments()
        {
            return "-f " + Token(Input) + " -n " + Threads + " -t " + Probes + " -tp " + Port + " -tl " + Latency +
                " -tlr " + Loss.ToString("0.############################",CultureInfo.InvariantCulture) + " -dn " + Downloads + " -dt " + Duration +
                " -sl " + Speed.ToString("0.############################",CultureInfo.InvariantCulture) + " -p " + Display + " -o " + Token(Output) +
                (String.IsNullOrWhiteSpace(Url) ? "" : " -url " + Quote(Url.Trim()));
        }
        public void Validate()
        {
            if (Threads < 1 || Threads > 1000 || Probes < 1 || Probes > 100 || Port < 1 || Port > 65535 ||
                Latency < 1 || Downloads < 1 || Downloads > 1000 || Duration < 1 || Duration > 600 ||
                Loss < 0 || Loss > 1 || Speed < 0 || Display < 0) throw new InvalidOperationException("参数超出有效范围。");
            if (String.IsNullOrWhiteSpace(Input) || !File.Exists(Path.IsPathRooted(Input) ? Input : Path.Combine(Program.Home, Input)))
                throw new InvalidOperationException("找不到 IP 列表文件，请选择 ip.txt 或 ipv6.txt。");
            if (String.IsNullOrWhiteSpace(Output) || Output != Path.GetFileName(Output) || Output.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                !Output.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("结果文件请填写 .csv 文件名，不包含目录。");
            if (!String.IsNullOrWhiteSpace(Url)) {
                Uri uri;
                if (!Uri.TryCreate(Url.Trim(), UriKind.Absolute, out uri) || (uri.Scheme != "https" && uri.Scheme != "http") || Url.Contains("\""))
                    throw new InvalidOperationException("下载地址必须是有效的 HTTP 或 HTTPS URL。");
            }
        }
        public void Save(string path)
        {
            new XDocument(new XElement("settings", new XAttribute("threads", Threads), new XAttribute("probes", Probes),
                new XAttribute("port", Port), new XAttribute("latency", Latency), new XAttribute("loss", Loss),
                new XAttribute("downloads", Downloads), new XAttribute("duration", Duration), new XAttribute("speed", Speed),
                new XAttribute("display", Display), new XAttribute("input", Input), new XAttribute("output", Output), new XAttribute("url", Url))).Save(path);
        }
        public static Options Load(string path)
        {
            if (!File.Exists(path)) return new Options();
            try {
                XElement x = XDocument.Load(path).Root;
                return new Options { Threads = (int)x.Attribute("threads"), Probes = (int)x.Attribute("probes"), Port = (int)x.Attribute("port"),
                    Latency = (int)x.Attribute("latency"), Loss = (decimal)x.Attribute("loss"), Downloads = (int)x.Attribute("downloads"),
                    Duration = (int)x.Attribute("duration"), Speed = (decimal)x.Attribute("speed"), Display = (int)x.Attribute("display"),
                    Input = (string)x.Attribute("input"), Output = (string)x.Attribute("output"), Url = (string)x.Attribute("url") ?? "" };
            } catch { return new Options(); }
        }
    }

    sealed class Result
    {
        public string IP, Region;
        public int Sent, Received;
        public double Loss, Latency, Speed;
        public static List<string> Cells(string line)
        {
            var cells = new List<string>(); var value = new StringBuilder(); bool quoted = false;
            for (int i = 0; i < line.Length; i++) {
                char c = line[i];
                if (c == '"') { if (quoted && i + 1 < line.Length && line[i + 1] == '"') { value.Append('"'); i++; } else quoted = !quoted; }
                else if (c == ',' && !quoted) { cells.Add(value.ToString()); value.Clear(); } else value.Append(c);
            }
            if (quoted) throw new FormatException("CSV 引号不完整。");
            cells.Add(value.ToString()); return cells;
        }
        public static List<Result> Read(string path)
        {
            var all = new List<Result>();
            string[] lines = File.ReadAllLines(path, Encoding.UTF8);
            if (lines.Length == 0) throw new FormatException("结果文件为空。");
            var header = Cells(lines[0].TrimStart('\ufeff'));
            if (header.Count < 6 || header[0] != "IP 地址") throw new FormatException("结果不是 CFST CSV 格式。");
            foreach (string line in lines.Skip(1).Where(s => !String.IsNullOrWhiteSpace(s))) {
                var c = Cells(line); System.Net.IPAddress ip;
                if (c.Count < 6 || !System.Net.IPAddress.TryParse(c[0], out ip)) throw new FormatException("结果中存在无效 IP 或缺失列。");
                var r = new Result { IP = c[0], Sent = Int32.Parse(c[1], CultureInfo.InvariantCulture), Received = Int32.Parse(c[2], CultureInfo.InvariantCulture),
                    Loss = Double.Parse(c[3], CultureInfo.InvariantCulture), Latency = Double.Parse(c[4], CultureInfo.InvariantCulture),
                    Speed = Double.Parse(c[5], CultureInfo.InvariantCulture), Region = c.Count > 6 ? c[6] : "—" };
                if (Double.IsNaN(r.Loss) || Double.IsInfinity(r.Loss) || r.Loss < 0 || r.Loss > 1 || Double.IsNaN(r.Latency) || Double.IsInfinity(r.Latency) || r.Latency < 0 ||
                    Double.IsNaN(r.Speed) || Double.IsInfinity(r.Speed) || r.Speed < 0 || r.Sent < 0 || r.Received < 0 || r.Received > r.Sent)
                    throw new FormatException("结果中存在无效数值。");
                all.Add(r);
            }
            return all.OrderByDescending(r => r.Speed).ThenBy(r => r.Latency).ToList();
        }
    }

    sealed class Engine : IDisposable
    {
        readonly object gate = new object(); Process process; bool cancelled;
        public void Cancel() { lock (gate) { cancelled = true; if (process != null) try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { } } }
        public bool Cancelled { get { lock (gate) return cancelled; } }
        public async Task<int> Run(string executable, string arguments, string folder, Action<string> line)
        {
            var p = new Process { StartInfo = new ProcessStartInfo(executable, arguments) {
                WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            }};
            lock (gate) {
                if (cancelled) return -1;
                p.Start(); process = p;
                // Windows CFST waits for Enter after printing; EOF prevents it from hanging invisibly.
                p.StandardInput.Close();
            }
            try {
                await Task.WhenAll(Task.Run(() => Pump(p.StandardOutput, line)), Task.Run(() => Pump(p.StandardError, line)), Task.Run(() => p.WaitForExit()));
                return p.ExitCode;
            } finally { lock (gate) { process = null; p.Dispose(); } }
        }
        static void Pump(StreamReader reader, Action<string> line)
        {
            var b = new StringBuilder(); var buf = new char[256]; int count;
            while ((count = reader.Read(buf, 0, buf.Length)) > 0) {
                for (int i = 0; i < count; i++) {
                    char c = buf[i];
                    if (c == '\r' || c == '\n') { if (b.Length > 0) { line(b.ToString()); b.Clear(); } }
                    else if (c != '\b') { b.Append(c); if (b.Length >= 4096) { line(b.ToString()); b.Clear(); } }
                }
            }
            if (b.Length > 0) line(b.ToString());
        }
        public void Dispose() { Cancel(); }
    }

    sealed class MainForm : Form
    {
        static readonly Color Canvas = Color.FromArgb(15, 17, 23), Surface = Color.FromArgb(23, 26, 35),
            Field = Color.FromArgb(31, 35, 47), Ink = Color.FromArgb(238, 241, 248), Muted = Color.FromArgb(158, 168, 190),
            Accent = Color.FromArgb(139, 153, 255), Border = Color.FromArgb(46, 52, 69), Green = Color.FromArgb(99, 216, 174);
        readonly Dictionary<string, NumericUpDown> numbers = new Dictionary<string, NumericUpDown>();
        readonly ToolTip tips = new ToolTip();
        readonly Panel settings = new Panel();
        readonly TextBox input = new TextBox(), output = new TextBox(), url = new TextBox(), log = new TextBox(), command = new TextBox();
        readonly Label state = new Label(), best = new Label(), metrics = new Label(), source = new Label(), elapsed = new Label();
        readonly Button start = new Button(), stop = new Button(), copy = new Button(), open = new Button();
        readonly DataGridView grid = new DataGridView(); readonly ProgressBar progress = new ProgressBar();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly Stopwatch watch = new Stopwatch();
        List<Result> results = new List<Result>(); string currentFile = ""; Engine engine; bool running, closing;
        readonly bool smoke; string smokeLog = "";
        readonly object outputGate = new object(); readonly Queue<string> pending = new Queue<string>();
        StringBuilder fullLog = new StringBuilder();
        public MainForm(bool smoke)
        {
            this.smoke = smoke;
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96f,96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = "CFST 优选助手"; ClientSize = new Size(1140, 800); MinimumSize = new Size(1030, 760);
            BackColor = Canvas; ForeColor = Ink; Font = new Font("Microsoft YaHei UI", 9f);
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = new Icon(Path.Combine(Program.Home, "app.ico")); } catch { }
            Build(); Apply(Options.Load(Path.Combine(Program.Home, "settings.xml")));
            ResumeLayout(true);
            Resize += delegate { FitRightControls(); };
            timer.Interval = 150; timer.Tick += delegate { Drain(); if (running) elapsed.Text = watch.Elapsed.ToString(@"mm\:ss") + "  已用时"; }; timer.Start();
            Shown += delegate {
                FitRightControls();
                if (smoke) RunSmoke();
                else {
                    string existing = Path.Combine(Program.Home, output.Text);
                    if (File.Exists(existing)) try { ShowResults(existing, "上次保存 · " + File.GetLastWriteTime(existing).ToString("MM-dd HH:mm")); state.Text = "就绪 · 已载入上次结果"; } catch { }
                }
            };
            FormClosing += delegate(object sender, FormClosingEventArgs e) {
                if (running) { e.Cancel = true; closing = true; state.Text = "正在停止测速后关闭…"; engine.Cancel(); }
            };
            FormClosed += delegate { timer.Stop(); tips.Dispose(); if (engine != null) engine.Dispose(); };
        }
        Label LabelAt(Control parent, string text, int x, int y, int width, int height, float size, Color color, bool bold)
        {
            var label = new Label { Text = text, Location = new Point(x,y), Size = new Size(width,height), ForeColor = color,
                Font = new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular), AutoEllipsis = true };
            parent.Controls.Add(label); return label;
        }
        void FitRightControls()
        {
            if(copy.Parent==null || open.Parent==null || command.Parent==null) return;
            float scale; using(var g=CreateGraphics()) scale=g.DpiX/96f;
            int margin=(int)(16*scale);
            FitLabels(this);
            copy.Left=copy.Parent.ClientSize.Width-copy.Width-margin;
            open.Left=open.Parent.ClientSize.Width-open.Width;
            source.Width=Math.Max(20,open.Left-(int)(12*scale));
            best.Width=Math.Max(20,copy.Left-best.Left-margin);
            best.Height=Math.Max(best.Height,(int)Math.Ceiling(best.Font.GetHeight())+4);
            metrics.Top=Math.Max(metrics.Top,best.Bottom+(int)(3*scale));
            metrics.Width=Math.Max(20,metrics.Parent.ClientSize.Width-metrics.Left-margin);
            state.Width=Math.Max(20,state.Parent.ClientSize.Width-state.Left);
            progress.Width=progress.Parent.ClientSize.Width;
            command.Width=command.Parent.ClientSize.Width;
        }
        static void FitLabels(Control parent)
        {
            foreach(Control child in parent.Controls) {
                var label=child as Label;
                if(label!=null && !label.Text.Contains("\n")) label.Height=Math.Max(label.Height,(int)Math.Ceiling(label.Font.GetHeight())+3);
                if(child.HasChildren) FitLabels(child);
            }
        }
        Button ButtonAt(Control parent, string text, int x, int y, int width, bool primary, EventHandler click)
        {
            var b = new Button(); StyleButton(b, text, primary); b.SetBounds(x,y,width,38); b.Click += click; parent.Controls.Add(b); return b;
        }
        void StyleButton(Button b, string text, bool primary)
        {
            b.Text = text; b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderColor = Border; b.FlatAppearance.BorderSize = primary ? 0 : 1;
            b.BackColor = primary ? Accent : Field; b.ForeColor = primary ? Canvas : Ink; b.Cursor = Cursors.Hand;
            b.Font = new Font(Font, FontStyle.Bold); b.Height = 38; b.UseVisualStyleBackColor = false;
        }
        void StyleText(TextBox box, string accessible)
        {
            box.BackColor = Field; box.ForeColor = Ink; box.BorderStyle = BorderStyle.FixedSingle; box.AccessibleName = accessible;
        }
        void Build()
        {
            var header = new Panel { Dock = DockStyle.Top, Size = new Size(1140,92), BackColor = Canvas }; Controls.Add(header);
            LabelAt(header, "CFST",24,17,102,32,21,Ink,true);
            LabelAt(header,"优选助手",131,23,180,29,15,Muted,false);
            LabelAt(header,"找到适合当前线路的 Cloudflare IP",26,57,530,24,10,Muted,false);
            var badge = LabelAt(header,"本地运行  /  免安装",855,30,250,28,10,Green,false); badge.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(24,0,24,20), BackColor = Canvas };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,310)); body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            Controls.Add(body); body.BringToFront();
            settings.Dock = DockStyle.Fill; settings.AutoScroll = true; settings.BackColor = Surface; settings.Margin = new Padding(0,0,18,0); body.Controls.Add(settings,0,0);
            LabelAt(settings,"测速参数",16,16,160,27,13,Ink,true);
            ButtonAt(settings,"恢复默认",188,12,84,false,delegate { Apply(new Options()); });
            LabelAt(settings,"默认：≤ 60 ms · 测试丢包 0%",16,49,260,24,9,Muted,false);
            int y = 85;
            AddNumber("n","并发线程",100,1,1000,0,ref y,"同时探测数；越高越快，但可能影响测得延迟。");
            AddNumber("t","延迟探测次数",8,1,100,0,ref y,"每个 IP 探测次数。8 次无丢包不等于长期零丢包。");
            AddNumber("tp","端口",443,1,65535,0,ref y,"延迟与下载测试使用的端口。");
            AddNumber("tl","延迟上限 / ms",60,1,9999,0,ref y,"严格保留平均延迟符合上限的候选，不自动放宽。");
            AddNumber("tlr","丢包率上限 / 0–1",0,0,1,2,ref y,"0 表示本轮不接受失败探测；0.1 表示 10%。");
            AddNumber("dn","下载测速数量",10,1,1000,0,ref y,"从延迟靠前的候选开始下载测试。设置速度下限后可能扩大队列。");
            AddNumber("dt","单 IP 下载 / 秒",10,1,600,0,ref y,"每个 IP 的下载测试最长时间。");
            AddNumber("sl","速度下限 / MB/s",0,0,100000,2,ref y,"0 表示不筛除低速结果。高门槛可能增加耗时和流量。");
            AddNumber("p","控制台显示数量",10,0,1000,0,ref y,"原始 CFST 输出数量；表格展示 CSV 全部记录，包括未下载测试项。");
            LabelAt(settings,"IP 列表文件",16,y,240,21,9,Muted,false); y += 24;
            StyleText(input,"IP 列表文件"); input.SetBounds(16,y,206,27); settings.Controls.Add(input);
            ButtonAt(settings,"…",229,y-2,43,false,delegate {
                using(var d = new OpenFileDialog { Filter="IP 列表 (*.txt)|*.txt|所有文件 (*.*)|*.*",InitialDirectory=Program.Home }) {
                    if(d.ShowDialog(this)==DialogResult.OK) input.Text=d.FileName;
                }
            }); y += 38;
            LabelAt(settings,"结果文件名",16,y,230,20,9,Muted,false); y += 23;
            StyleText(output,"结果文件名"); output.SetBounds(16,y,256,27); settings.Controls.Add(output); y += 39;
            LabelAt(settings,"下载测试地址（可选）",16,y,256,20,9,Muted,false); y += 23;
            StyleText(url,"下载测试地址"); url.SetBounds(16,y,256,27); settings.Controls.Add(url); y += 34;
            LabelAt(settings,"留空使用 CFST 内置地址。全部下载失败时，\n请检查地址是否可用；本工具不更改网络设置。",16,y,256,51,9,Muted,false);
            settings.AutoScrollMinSize = new Size(0,y+64);
            foreach(var n in numbers.Values) n.ValueChanged += delegate { Preview(); };
            input.TextChanged += delegate { Preview(); }; output.TextChanged += delegate { Preview(); }; url.TextChanged += delegate { Preview(); };

            var right = new TableLayoutPanel { Dock=DockStyle.Fill, RowCount=6, ColumnCount=1, Margin=new Padding(0) };
            right.RowStyles.Add(new RowStyle(SizeType.Absolute,70)); right.RowStyles.Add(new RowStyle(SizeType.Absolute,118));
            right.RowStyles.Add(new RowStyle(SizeType.Percent,100)); right.RowStyles.Add(new RowStyle(SizeType.Absolute,38));
            right.RowStyles.Add(new RowStyle(SizeType.Absolute,135)); right.RowStyles.Add(new RowStyle(SizeType.Absolute,42)); body.Controls.Add(right,1,0);
            var actions = new Panel { Dock=DockStyle.Fill, Size=new Size(640,70), Margin=new Padding(0) }; right.Controls.Add(actions,0,0);
            StyleButton(start,"开始优选",true); start.SetBounds(0,0,132,40); start.Click += async delegate { await RunAsync(false); }; actions.Controls.Add(start); AcceptButton=start;
            StyleButton(stop,"停止",false); stop.SetBounds(142,0,74,40); stop.Enabled=false; stop.Click += delegate { if(engine!=null){ engine.Cancel(); stop.Enabled=false; state.Text="正在停止…"; } }; actions.Controls.Add(stop);
            state.SetBounds(231,2,445,25); state.Text="就绪 · 点击开始测速"; state.ForeColor=Green; state.Anchor=AnchorStyles.Left|AnchorStyles.Top|AnchorStyles.Right; actions.Controls.Add(state);
            elapsed.SetBounds(231,29,360,22); elapsed.Text="不会修改 Hosts 或代理设置"; elapsed.ForeColor=Muted; actions.Controls.Add(elapsed);
            progress.SetBounds(0,57,650,3); progress.Anchor=AnchorStyles.Left|AnchorStyles.Top|AnchorStyles.Right; progress.Maximum=100; actions.Controls.Add(progress);
            var hero = new Panel { Dock=DockStyle.Fill, Size=new Size(640,118), BackColor=Surface, Margin=new Padding(0,0,0,12) }; right.Controls.Add(hero,0,1);
            LabelAt(hero,"本轮优选",16,12,110,22,9,Muted,false);
            best.SetBounds(14,34,390,36); best.Font=new Font("Segoe UI",23,FontStyle.Bold); best.Text="等待测速"; best.ForeColor=Ink; hero.Controls.Add(best);
            metrics.SetBounds(16,77,615,22); metrics.ForeColor=Muted; metrics.Text="按实测下载速度排序，延迟用于辅助比较"; metrics.Anchor=AnchorStyles.Left|AnchorStyles.Top|AnchorStyles.Right; hero.Controls.Add(metrics);
            StyleButton(copy,"复制选中 IP",false); copy.SetBounds(496,21,142,37); copy.Anchor=AnchorStyles.Top|AnchorStyles.Right; copy.Enabled=false;
            copy.Click += delegate { CopySelected(); }; hero.Controls.Add(copy);
            grid.Dock=DockStyle.Fill; grid.Margin=new Padding(0); grid.BackgroundColor=Surface; grid.BorderStyle=BorderStyle.None;
            grid.ReadOnly=true; grid.AllowUserToAddRows=false; grid.AllowUserToDeleteRows=false; grid.AllowUserToResizeRows=false;
            grid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill; grid.SelectionMode=DataGridViewSelectionMode.FullRowSelect;
            grid.MultiSelect=false; grid.RowHeadersVisible=false; grid.EnableHeadersVisualStyles=false; grid.ColumnHeadersHeight=34;
            grid.ColumnHeadersDefaultCellStyle=new DataGridViewCellStyle {BackColor=Field,ForeColor=Muted,SelectionBackColor=Field,Font=new Font(Font,FontStyle.Bold)};
            grid.DefaultCellStyle=new DataGridViewCellStyle {BackColor=Surface,ForeColor=Ink,SelectionBackColor=Color.FromArgb(47,56,84),SelectionForeColor=Ink,Padding=new Padding(4,0,4,0),FormatProvider=CultureInfo.InvariantCulture};
            grid.RowTemplate.Height=33; grid.GridColor=Border; grid.CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal;
            grid.Columns.Add("IP","IP 地址"); grid.Columns[0].FillWeight=175;
            grid.Columns.Add("Latency","延迟 ms"); grid.Columns.Add("Loss","丢包 %"); grid.Columns.Add("Speed","MB/s"); grid.Columns.Add("Region","地区");
            grid.Columns[1].ValueType=typeof(double); grid.Columns[1].DefaultCellStyle.Format="F2";
            grid.Columns[2].ValueType=typeof(double); grid.Columns[2].DefaultCellStyle.Format="F1";
            grid.Columns[3].ValueType=typeof(double); grid.Columns[3].DefaultCellStyle.Format="F2";
            grid.CellDoubleClick += delegate { CopySelected(); }; right.Controls.Add(grid,0,2);
            var toolbar=new Panel {Dock=DockStyle.Fill,Size=new Size(640,38),Margin=new Padding(0)}; right.Controls.Add(toolbar,0,3);
            source.SetBounds(0,9,430,24); source.ForeColor=Muted; source.Text="尚无结果"; source.AutoEllipsis=true; source.Anchor=AnchorStyles.Left|AnchorStyles.Top|AnchorStyles.Right; toolbar.Controls.Add(source);
            StyleButton(open,"打开结果",false); open.SetBounds(532,2,105,31); open.Anchor=AnchorStyles.Top|AnchorStyles.Right; open.Enabled=false; open.Click+=delegate { OpenResult(); }; toolbar.Controls.Add(open);
            var logPanel=new Panel {Dock=DockStyle.Fill,Margin=new Padding(0)}; right.Controls.Add(logPanel,0,4);
            log.Dock=DockStyle.Fill; StyleText(log,"测速日志"); log.Multiline=true; log.ReadOnly=true; log.ScrollBars=ScrollBars.Vertical; log.Font=new Font("Microsoft YaHei UI",8.5f); log.WordWrap=true;
            log.Text="测速前请暂停大下载，并确保测速流量使用你要评估的线路。\r\n60 ms + 零失败探测是严格条件；没有结果时会原样报告。\r\n软件启动不会联网，点击“开始优选”才会发起测速并消耗流量。"; logPanel.Controls.Add(log);
            var footer = new Panel {Dock=DockStyle.Fill,Size=new Size(640,42),Margin=new Padding(0)}; right.Controls.Add(footer,0,5);
            StyleText(command,"实际执行参数"); command.ReadOnly=true; command.SetBounds(0,8,640,28); command.Anchor=AnchorStyles.Left|AnchorStyles.Top|AnchorStyles.Right; command.Font=new Font("Consolas",8f); footer.Controls.Add(command);
        }
        void AddNumber(string key,string label,decimal value,decimal min,decimal max,int places,ref int y,string tip)
        {
            var l=LabelAt(settings,label,16,y+4,164,24,9,Ink,false);
            var n=new NumericUpDown {Minimum=min,Maximum=max,Value=value,DecimalPlaces=places,Increment=places>0?0.01m:1m,
                BackColor=Field,ForeColor=Ink,BorderStyle=BorderStyle.FixedSingle,TextAlign=HorizontalAlignment.Right,AccessibleName=label};
            n.SetBounds(185,y,87,29); settings.Controls.Add(n); numbers[key]=n; tips.SetToolTip(l,tip); tips.SetToolTip(n,"-"+key+"  "+tip); y+=37;
        }
        Options Gather()
        {
            return new Options { Threads=(int)numbers["n"].Value,Probes=(int)numbers["t"].Value,Port=(int)numbers["tp"].Value,
                Latency=(int)numbers["tl"].Value,Loss=numbers["tlr"].Value,Downloads=(int)numbers["dn"].Value,Duration=(int)numbers["dt"].Value,
                Speed=numbers["sl"].Value,Display=(int)numbers["p"].Value,Input=input.Text.Trim(),Output=output.Text.Trim(),Url=url.Text.Trim() };
        }
        void Apply(Options o)
        {
            decimal[] values={o.Threads,o.Probes,o.Port,o.Latency,o.Loss,o.Downloads,o.Duration,o.Speed,o.Display};
            string[] keys={"n","t","tp","tl","tlr","dn","dt","sl","p"};
            for(int i=0;i<keys.Length;i++) { var n=numbers[keys[i]]; n.Value=Math.Max(n.Minimum,Math.Min(n.Maximum,values[i])); }
            input.Text=o.Input; output.Text=o.Output; url.Text=o.Url; Preview();
        }
        void Preview() { if(numbers.Count==9) { command.Text="cfst.exe "+Gather().Arguments(); tips.SetToolTip(command,command.Text); } }
        void Enqueue(string line) { lock(outputGate) { if(pending.Count<4000) pending.Enqueue(line); fullLog.AppendLine(line); } }
        void Drain()
        {
            var b=new StringBuilder(); lock(outputGate) { while(pending.Count>0) b.AppendLine(pending.Dequeue()); }
            if(b.Length==0) return;
            string clean=Regex.Replace(b.ToString(),@"\x1B\[[0-?]*[ -/]*[@-~]","");
            log.AppendText(clean); if(log.TextLength>100000) log.Text=log.Text.Substring(log.TextLength-70000);
            log.SelectionStart=log.TextLength; log.ScrollToCaret();
            if(clean.Contains("开始下载测速")) state.Text="下载测速中 · 比较实测吞吐量";
            else if(clean.Contains("开始延迟测速")) state.Text="延迟测速中 · 筛选 ≤ "+numbers["tl"].Value+" ms";
        }
        async Task RunAsync(bool fixture)
        {
            if(running) return;
            Options o=Gather(); string run="";
            try {
                o.Validate();
                string exe=Path.Combine(Program.Home,"cfst.exe"); if(!File.Exists(exe)) throw new FileNotFoundException("缺少 cfst.exe，请保留完整软件文件夹。");
                if(!fixture) o.Save(Path.Combine(Program.Home,"settings.xml"));
                run=Path.Combine(Program.Home,fixture?"verification":"results",DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")); Directory.CreateDirectory(run);
                // One output directory per run prevents cancelled/empty runs from reusing an old result.
                string sourceInput=Path.IsPathRooted(o.Input)?o.Input:Path.Combine(Program.Home,o.Input);
                string localInput=Path.GetFileName(sourceInput); File.Copy(sourceInput,Path.Combine(run,localInput));
                o.Input=localInput;
                File.WriteAllText(Path.Combine(run,"command.txt"),"cfst.exe "+o.Arguments(),new UTF8Encoding(true));
                running=true; start.Enabled=false; settings.Enabled=false; stop.Enabled=true; copy.Enabled=false; open.Enabled=false;
                results.Clear(); grid.Rows.Clear(); currentFile=""; best.Text="正在筛选…"; metrics.Text="先测延迟与丢包，再比较下载速度";
                source.Text="本轮运行 · "+DateTime.Now.ToString("HH:mm:ss"); state.Text="正在启动 CFST…";
                lock(outputGate) { fullLog.Clear(); pending.Clear(); }
                log.Clear(); Enqueue("执行：cfst.exe "+o.Arguments());
                watch.Restart(); progress.Style=ProgressBarStyle.Marquee; progress.MarqueeAnimationSpeed=30;
                engine=new Engine();
                int code=await engine.Run(fixture?Application.ExecutablePath:exe,fixture?"--test-worker success":o.Arguments(),run,Enqueue);
                Drain(); watch.Stop();
                string file=Path.Combine(run,o.Output);
                if(engine.Cancelled) { state.Text="已停止 · 本轮结果不作为推荐"; best.Text="测速已停止"; metrics.Text="已保留运行日志，可再次开始。"; }
                else if(code!=0) { state.Text="测速失败 · 退出码 "+code; best.Text="本轮未完成"; metrics.Text="请查看下方日志；旧结果未被覆盖。"; }
                else if(!File.Exists(file)) { state.Text="完成 · 没有符合条件的 IP"; best.Text="暂无达标 IP"; metrics.Text="延迟上限和丢包门槛保持不变，可检查日志或手动调整后重试。"; }
                else {
                    var parsed=Result.Read(file);
                    if(!fixture) File.Copy(file,Path.Combine(Program.Home,o.Output),true);
                    ShowResults(file,"本轮结果 · "+DateTime.Now.ToString("MM-dd HH:mm"));
                    state.Text=parsed.Count==0?"完成 · 没有符合条件的 IP":"测速完成 · "+parsed.Count+" 条记录";
                }
                Enqueue("本轮用时："+watch.Elapsed.ToString(@"mm\:ss")+"；日志目录："+run); Drain();
            } catch(Exception e) {
                watch.Stop(); state.Text="未完成 · "+e.Message; best.Text="本轮未完成"; metrics.Text="请检查日志与参数，已有 CSV 不会被当成新结果。"; Enqueue(e.ToString()); Drain();
                if(!running) MessageBox.Show(this,e.Message,"参数或文件检查",MessageBoxButtons.OK,MessageBoxIcon.Information);
            } finally {
                if(run!="") try { lock(outputGate) File.WriteAllText(Path.Combine(run,"run.log"),fullLog.ToString(),new UTF8Encoding(true)); } catch { }
                running=false; start.Enabled=true; settings.Enabled=true; stop.Enabled=false; progress.MarqueeAnimationSpeed=0; progress.Style=ProgressBarStyle.Blocks;
                elapsed.Text=watch.Elapsed.ToString(@"mm\:ss")+"  已用时";
                if(engine!=null) { engine.Dispose(); engine=null; }
                if(closing) Close();
            }
        }
        void ShowResults(string path,string stamp)
        {
            results=Result.Read(path); grid.Rows.Clear(); currentFile=path; open.Enabled=true;
            foreach(var r in results) { int i=grid.Rows.Add(r.IP,r.Latency,r.Loss*100,r.Speed,r.Region); grid.Rows[i].Tag=r;
                if(r.Speed==0) grid.Rows[i].DefaultCellStyle.ForeColor=Muted;
            }
            var measured=results.Where(r=>r.Speed>0).ToList();
            if(measured.Count>0) { var r=measured[0]; best.Text=r.IP;
                metrics.Text=String.Format(CultureInfo.InvariantCulture,"{0:F2} MB/s   ·   {1:F2} ms   ·   丢包 {2:F1}%   ·   {3}",r.Speed,r.Latency,r.Loss*100,r.Region);
                copy.Enabled=true;
            } else { best.Text=results.Count>0?"暂无可推荐的下载结果":"暂无达标 IP"; metrics.Text=results.Count>0?"0 MB/s 可能未测或下载失败；请检查测速地址和日志。":"可手动调整门槛后重试，软件不会自动放宽条件。"; copy.Enabled=results.Count>0; }
            source.Text=stamp+"  /  "+measured.Count+" 个有下载结果，"+results.Count+" 条记录";
            tips.SetToolTip(source,path); if(grid.Rows.Count>0) grid.Rows[0].Selected=true;
        }
        void CopySelected()
        {
            if(grid.SelectedRows.Count==0) return;
            try { Clipboard.SetText((string)grid.SelectedRows[0].Cells[0].Value); state.Text="已复制选中的 IP"; }
            catch(Exception e) { MessageBox.Show(this,"复制失败："+e.Message); }
        }
        void OpenResult()
        {
            if(!File.Exists(currentFile)) return;
            try { Process.Start(new ProcessStartInfo("explorer.exe","/select,"+Options.Quote(currentFile)) {UseShellExecute=true}); }
            catch(Exception e) { MessageBox.Show(this,e.Message); }
        }
        async void RunSmoke()
        {
            IDataObject originalClipboard=null;
            try {
                originalClipboard=Clipboard.GetDataObject();
                Apply(new Options()); await RunAsync(true);
                if(grid.Rows.Count!=2 || best.Text!="104.21.33.195" || !start.Enabled || stop.Enabled || !copy.Enabled) throw new Exception("UI result/state validation failed");
                FitRightControls();
                if(copy.Right>copy.Parent.ClientSize.Width || open.Right>open.Parent.ClientSize.Width || best.Height<best.Font.GetHeight()) throw new Exception("High-DPI result controls are clipped: copy="+copy.Bounds+", open="+open.Bounds+", best="+best.Bounds+", font="+best.Font.GetHeight());
                grid.ClearSelection(); grid.Rows[0].Selected=true; grid.CurrentCell=grid.Rows[0].Cells[0];
                CopySelected();
                bool clipboardOK=false;
                for(int retry=0;retry<5;retry++) {
                    if(Clipboard.GetText()=="104.21.33.195") {clipboardOK=true;break;}
                    Thread.Sleep(100); CopySelected();
                }
                if(!clipboardOK) throw new Exception("Copy selected IP failed");
                grid.Sort(grid.Columns[1],System.ComponentModel.ListSortDirection.Ascending);
                if((string)grid.Rows[0].Cells[0].Value!="104.21.33.195") throw new Exception("Numeric latency sort failed");
                using(var bitmap=new Bitmap(Width,Height)) { DrawToBitmap(bitmap,new Rectangle(0,0,Width,Height)); bitmap.Save(Path.Combine(Program.Home,"verification","interface.png")); }
                smokeLog="PASS: UI launch, default settings, child process, result table, best IP, completion controls, high-DPI layout, clipboard, numeric sort and render.";
            } catch(Exception e) { smokeLog="FAIL: "+e; }
            finally { if(originalClipboard!=null) try {Clipboard.SetDataObject(originalClipboard,true);} catch { } }
            File.WriteAllText(Path.Combine(Program.Home,"verification","ui-smoke.txt"),smokeLog,Encoding.UTF8);
            Close();
        }
    }

    static class SelfTest
    {
        const string Header="IP 地址,已发送,已接收,丢包率,平均延迟,下载速度(MB/s),地区码\n";
        public static int Worker(string[] args)
        {
            string mode=args.Length>1?args[1]:"success";
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)) {AutoFlush=true});
            Console.SetError(new StreamWriter(Console.OpenStandardError(),new UTF8Encoding(false)) {AutoFlush=true});
            Console.SetIn(new StreamReader(Console.OpenStandardInput(),Encoding.UTF8));
            Console.Write("开始延迟测速\r进度 50%\r"); Console.Error.WriteLine("测试 stderr");
            if(mode=="wait") { Thread.Sleep(15000); return 0; }
            if(mode=="fail") return 7;
            if(mode=="empty") return 0;
            // The stdin must already be closed; this would block if the wrapper forgot to close it.
            Console.ReadLine();
            File.WriteAllText("result-first.csv",Header+"172.66.136.6,8,8,0.00,55.64,2.94,HKG\n104.21.33.195,8,8,0.00,40.03,4.43,HKG\n",new UTF8Encoding(true));
            Console.WriteLine("开始下载测速\n测速完成"); return 0;
        }
        public static int Run()
        {
            var notes=new List<string>(); string folder=Path.Combine(Program.Home,"verification","test-"+DateTime.Now.ToString("yyyyMMddHHmmssfff")); Directory.CreateDirectory(folder);
            Action<bool,string> check=(ok,label)=>{if(!ok) throw new Exception(label); notes.Add("PASS: "+label);};
            try {
                var o=new Options(); check(o.Arguments()=="-f ip.txt -n 100 -t 8 -tp 443 -tl 60 -tlr 0 -dn 10 -dt 10 -sl 0 -p 10 -o result-first.csv","Exact requested defaults"); o.Validate();
                o.Loss=0.00m; o.Speed=0.00m;
                check(o.Arguments().Contains("-tlr 0 -dn") && o.Arguments().Contains("-sl 0 -p"),"Numeric editor decimals preserve exact argument text");
                o.Save(Path.Combine(folder,"settings.xml")); check(Options.Load(Path.Combine(folder,"settings.xml")).Arguments()==o.Arguments(),"Settings round trip");
                var lines=new List<string>(); var gate=new object();
                using(var runner=new Engine()) {
                    int code=runner.Run(Application.ExecutablePath,"--test-worker success",folder,s=>{lock(gate) lines.Add(s);}).GetAwaiter().GetResult();
                    check(code==0 && !runner.Cancelled,"Process completes despite Windows-style stdin wait");
                }
                check(lines.Contains("进度 50%") && lines.Contains("测试 stderr"),"Carriage-return progress and UTF-8 stdout/stderr captured");
                string file=Path.Combine(folder,"result-first.csv"); var rows=Result.Read(file);
                check(rows.Count==2 && rows[0].IP=="104.21.33.195" && rows[0].Loss==0,"Real CSV values, zero loss and numeric speed ranking");
                check(Result.Cells("\"a,b\",\"c\"\"d\"").SequenceEqual(new[]{"a,b","c\"d"}),"Quoted CSV cells");
                File.WriteAllText(Path.Combine(folder,"zero.csv"),Header+"104.21.33.195,8,8,0,42,0,HKG\n",Encoding.UTF8);
                check(Result.Read(Path.Combine(folder,"zero.csv"))[0].Speed==0,"Zero speed preserved rather than invented");
                File.WriteAllText(Path.Combine(folder,"invalid.csv"),Header+"104.21.33.195,8,8,0,42,NaN,HKG\n",Encoding.UTF8);
                bool rejected=false; try {Result.Read(Path.Combine(folder,"invalid.csv"));} catch(FormatException){rejected=true;}
                check(rejected,"Invalid numeric CSV rejected");
                using(var runner=new Engine()) { var run=runner.Run(Application.ExecutablePath,"--test-worker wait",folder,s=>{}); Thread.Sleep(300);runner.Cancel();check(run.GetAwaiter().GetResult()!=0 && runner.Cancelled,"Stop terminates only owned child process"); }
                using(var runner=new Engine()) {check(runner.Run(Application.ExecutablePath,"--test-worker fail",folder,s=>{}).GetAwaiter().GetResult()==7,"Nonzero exit code retained");}
                string empty=Path.Combine(folder,"empty-run");Directory.CreateDirectory(empty);
                using(var runner=new Engine()) { runner.Run(Application.ExecutablePath,"--test-worker empty",empty,s=>{}).GetAwaiter().GetResult(); }
                check(!File.Exists(Path.Combine(empty,"result-first.csv")) && File.Exists(file),"Isolated empty run cannot reuse old result");
                var realLines=new List<string>();
                using(var runner=new Engine()) {
                    int realCode=runner.Run(Path.Combine(Program.Home,"cfst-fast.exe"),"-h",Program.Home,s=>{lock(gate) realLines.Add(s);}).GetAwaiter().GetResult();
                    check(realCode==0 && realLines.Any(s=>s.Contains("-mode")) && realLines.Any(s=>s.Contains("-tlr")),"Bundled Go engine launches and help is captured without external network tests");
                }
                File.WriteAllText(Path.Combine(Program.Home,"verification","self-test.txt"),String.Join("\r\n",notes),Encoding.UTF8); return 0;
            } catch(Exception e) { notes.Add("FAIL: "+e);File.WriteAllText(Path.Combine(Program.Home,"verification","self-test.txt"),String.Join("\r\n",notes),Encoding.UTF8);return 1; }
        }
    }
}
