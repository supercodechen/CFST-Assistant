using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace CfstAssistant {
 static class ModernProgram {
  [STAThread] static int Main(string[] args) {
   if(args.Contains("--self-test")) return SelfTest.Run();
   if(args.Contains("--test-worker")) return SelfTest.Worker(args);
   if(args.Contains("--fixture-v2")) return Fixture(args);
   var app=new Application();
   app.DispatcherUnhandledException+=delegate(object s,DispatcherUnhandledExceptionEventArgs e){
    File.AppendAllText(Path.Combine(Program.Home,"application-error.log"),e.Exception+"\r\n",Encoding.UTF8);
    MessageBox.Show("操作未完成："+e.Exception.Message,"CFST 优选助手");e.Handled=true;
   };
   try {var ui=new ModernWindow(args.Contains("--ui-smoke"));app.Run(ui.Window);return 0;}
   catch(Exception e){File.WriteAllText(Path.Combine(Program.Home,"startup-error.log"),e.ToString(),Encoding.UTF8);return 1;}
  }
  static int Fixture(string[] args) {
   Console.SetOut(new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)){AutoFlush=true});
   Console.SetIn(new StreamReader(Console.OpenStandardInput(),Encoding.UTF8));
   if(args.Contains("wait")){System.Threading.Thread.Sleep(15000);return 0;}
   if(args.Contains("fail")){Console.WriteLine("{\"type\":\"error\",\"message\":\"fixture failure\"}");return 7;}
   if(args.Contains("download-failed")) {File.WriteAllText("result-first.csv","IP 地址,已发送,已接收,丢包率,平均延迟,下载速度(MB/s),地区码\n",Encoding.UTF8);Console.WriteLine("{\"type\":\"done\",\"count\":0,\"outcome\":\"download_failed\",\"tcp_passed\":2531,\"http_checked\":50,\"http_passed\":0,\"download_attempts\":50,\"message\":\"TCP 已通过 2531 个 IP；实际下载请求被拒绝：HTTP 403\"}");return 0;}
   if(args.Contains("empty")) {File.WriteAllText("result-first.csv","IP 地址,已发送,已接收,丢包率,平均延迟,下载速度(MB/s),地区码\n",Encoding.UTF8);Console.WriteLine("{\"type\":\"done\",\"count\":0,\"seconds\":0.1,\"bytes\":0}");return 0;}
   Console.WriteLine("{\"type\":\"source\",\"candidates\":2048,\"blocks\":5955,\"mode\":\"fast\"}");
   Console.WriteLine("{\"type\":\"progress\",\"stage\":\"tcp\",\"done\":2048,\"total\":2048,\"passed\":36}");
   Console.WriteLine("{\"type\":\"result\",\"result\":{\"ip\":\"104.16.12.8\",\"sent\":8,\"received\":8,\"loss\":0,\"latency\":39.82,\"speed\":8.73,\"region\":\"HKG\",\"state\":\"verified\"}}");
   Console.WriteLine("{\"type\":\"result\",\"result\":{\"ip\":\"172.67.88.20\",\"sent\":8,\"received\":8,\"loss\":0,\"latency\":45.16,\"speed\":6.21,\"region\":\"HKG\",\"state\":\"verified\"}}");
   File.WriteAllText("result-first.csv","IP 地址,已发送,已接收,丢包率,平均延迟,下载速度(MB/s),地区码\n104.16.12.8,8,8,0,39.82,8.73,HKG\n172.67.88.20,8,8,0,45.16,6.21,HKG\n",Encoding.UTF8);
   Console.WriteLine("{\"type\":\"done\",\"count\":2,\"seconds\":42.6,\"bytes\":65536000}");return 0;
  }
 }
 public sealed class ResultRow {
  public string IP {get;set;} public double Latency {get;set;} public double LossPercent {get;set;}
  public double Speed {get;set;} public string Region {get;set;}
 }
 public sealed class HistoryRow {public string Title {get;set;} public string Description {get;set;} public string Path {get;set;}}
 sealed class ModernWindow {
  public Window Window;
  readonly ObservableCollection<ResultRow> rows=new ObservableCollection<ResultRow>();
  readonly JavaScriptSerializer json=new JavaScriptSerializer();
  Options options;Engine engine;bool running,closing,refreshing,fixture,hasDone;int generation;
  int budget=2048,timeout=1000;string mode="fast",currentFile="",currentRun="";string lastError="",fixtureMode="";
  string lastOutcome="",lastSummary="";
  int probeOffset,passOffset,lastProbeDone,lastPassed;
  readonly Stopwatch watch=new Stopwatch();readonly DispatcherTimer clock=new DispatcherTimer();
  readonly object logGate=new object();readonly StringBuilder fullLog=new StringBuilder();
  T Get<T>(string name)where T:class{return Window.FindName(name) as T;}
  void Text(string name,string value){Get<TextBlock>(name).Text=value;}
  void Click(string name,RoutedEventHandler action){Get<Button>(name).Click+=action;}
  public ModernWindow(bool smoke) {
   using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Modern.xaml")) Window=(Window)XamlReader.Load(stream);
   Window.Icon=BitmapFrame.Create(new Uri(Path.Combine(Program.Home,"app.ico")));
   Window.MaxHeight=SystemParameters.WorkArea.Height;Window.MaxWidth=SystemParameters.WorkArea.Width;
   Get<DataGrid>("ResultsGrid").ItemsSource=rows;
   options=Options.Load(Path.Combine(Program.Home,"settings.xml"));LoadExtra();FillSettings();
   Click("StartButton",async delegate{await Run(false);});
   Click("StopButton",delegate{if(engine!=null){engine.Cancel();Get<Button>("StopButton").IsEnabled=false;Text("StateBadge","正在停止");}});
   Click("SettingsButton",delegate{FillSettings();Get<Grid>("SettingsOverlay").Visibility=Visibility.Visible;});
   Click("CloseSettings",delegate{Get<Grid>("SettingsOverlay").Visibility=Visibility.Collapsed;});
   Click("SaveButton",delegate{try{ReadSettings();options.Save(Path.Combine(Program.Home,"settings.xml"));SaveExtra();Get<Grid>("SettingsOverlay").Visibility=Visibility.Collapsed;SourceInfo();}catch(Exception e){Text("SettingsError",e.Message);}});
   Click("ResetButton",delegate{options=new Options();budget=2048;timeout=1000;FillSettings();});
   Click("UpstreamPreset",delegate{options=new Options{Threads=200,Probes=4,Latency=200,Loss=1,Downloads=20};budget=2048;timeout=1000;Get<RadioButton>("FullMode").IsChecked=true;FillSettings();Text("SettingsError","已填入原版 -tl 200 -dn 20 的等效参数，并切换完整扫描。点击保存后生效。");});
   Click("CopyBestButton",delegate{Copy(rows.OrderByDescending(r=>r.Speed).FirstOrDefault());});
   Get<DataGrid>("ResultsGrid").MouseDoubleClick+=delegate{Copy(Get<DataGrid>("ResultsGrid").SelectedItem as ResultRow);};
   Click("OpenResultButton",delegate{if(currentRun!="")OpenFolder(currentRun);});
   Click("ToggleLog",delegate{var log=Get<TextBox>("LogBox");log.Visibility=log.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;});
   Click("NavTest",delegate{Page(0);});Click("NavSource",delegate{SourceInfo();Page(1);});Click("NavHistory",delegate{LoadHistory();Page(2);});
   Click("RefreshSourceButton",async delegate{await RefreshSource();});
   Click("LocalSourceButton",delegate{if(running||refreshing)return;options.Input="ip.txt";options.Save(Path.Combine(Program.Home,"settings.xml"));SourceInfo();});
   Click("CustomSourceButton",delegate{if(running||refreshing)return;var d=new OpenFileDialog{Filter="IP 列表 (*.txt)|*.txt",InitialDirectory=Program.Home};if(d.ShowDialog(Window)==true){options.Input=d.FileName;options.Save(Path.Combine(Program.Home,"settings.xml"));SourceInfo();}});
   Click("OpenHistoryButton",delegate{string dir=Path.Combine(Program.Home,"results");Directory.CreateDirectory(dir);OpenFolder(dir);});
   Get<ListBox>("HistoryList").MouseDoubleClick+=delegate{var h=Get<ListBox>("HistoryList").SelectedItem as HistoryRow;if(h!=null)OpenFolder(h.Path);};
   Get<RadioButton>("FastMode").Checked+=delegate{mode="fast";};Get<RadioButton>("FullMode").Checked+=delegate{mode="full";};Get<RadioButton>("HistoryMode").Checked+=delegate{mode="history";};
   Window.PreviewKeyDown+=delegate(object s,KeyEventArgs e){if(e.Key==Key.Escape)Get<Grid>("SettingsOverlay").Visibility=Visibility.Collapsed;};
   clock.Interval=TimeSpan.FromMilliseconds(250);clock.Tick+=delegate{if(running)Text("TimeMetric",watch.Elapsed.ToString(@"mm\:ss"));};clock.Start();
   Window.Closing+=delegate(object s,System.ComponentModel.CancelEventArgs e){if(running||refreshing){e.Cancel=true;closing=true;if(engine!=null)engine.Cancel();Text("StageText","正在停止子进程后关闭…");}};
   Window.Closed+=delegate{clock.Stop();if(engine!=null)engine.Dispose();};
   Window.ContentRendered+=async delegate{SourceInfo();if(smoke)await Smoke();};
  }
  void Page(int index){
   string[] pages={"TestPage","SourcePage","HistoryPage"},navs={"NavTest","NavSource","NavHistory"};
   for(int i=0;i<3;i++){Get<UIElement>(pages[i]).Visibility=i==index?Visibility.Visible:Visibility.Collapsed;Get<Button>(navs[i]).Background=new SolidColorBrush((Color)ColorConverter.ConvertFromString(i==index?"#243D62":"#101E35"));Get<Button>(navs[i]).Foreground=new SolidColorBrush((Color)ColorConverter.ConvertFromString(i==index?"#FFFFFF":"#9CAAC0"));}
   Text("PageTitle",new[]{"找到更适合你的 IP","更好的候选，从来源开始","每一次探索，都有记录"}[index]);
   Text("PageSubtitle",new[]{"多阶段筛选，把时间花在更有价值的候选上。","官方网段 + 本机历史表现，避免依赖过时的固定榜单。","保留参数、结果和诊断信息，便于复现与比较。"}[index]);
  }
  void LoadExtra(){try{var x=json.Deserialize<Dictionary<string,object>>(File.ReadAllText(Path.Combine(Program.Home,"interface-settings.json")));budget=Convert.ToInt32(x["budget"]);timeout=Convert.ToInt32(x["timeout"]);}catch{} }
  void SaveExtra(){File.WriteAllText(Path.Combine(Program.Home,"interface-settings.json"),json.Serialize(new{budget=budget,timeout=timeout}),Encoding.UTF8);}
  void FillSettings(){
   string[] names={"ThreadsInput","ProbesInput","LatencyInput","LossInput","DownloadsInput","DurationInput","PortInput","SpeedInput","BudgetInput","TimeoutInput"};
   object[] values={options.Threads,options.Probes,options.Latency,options.Loss,options.Downloads,options.Duration,options.Port,options.Speed,budget,timeout};
   for(int i=0;i<names.Length;i++)Get<TextBox>(names[i]).Text=Convert.ToString(values[i],CultureInfo.InvariantCulture);
   Get<TextBox>("FileInput").Text=options.Input;Get<TextBox>("OutputInput").Text=options.Output;Get<TextBox>("UrlInput").Text=options.Url;Text("SettingsError","");
  }
  int Integer(string name){int v;if(!Int32.TryParse(Get<TextBox>(name).Text.Trim(),out v))throw new Exception("请填写有效整数。");return v;}
  decimal Decimal(string name){decimal v;if(!System.Decimal.TryParse(Get<TextBox>(name).Text.Trim(),NumberStyles.Number,CultureInfo.InvariantCulture,out v))throw new Exception("请填写有效数字，小数使用英文点号。");return v;}
  void ReadSettings(){
   var o=new Options{Threads=Integer("ThreadsInput"),Probes=Integer("ProbesInput"),Latency=Integer("LatencyInput"),Loss=Decimal("LossInput"),Downloads=Integer("DownloadsInput"),Duration=Integer("DurationInput"),Port=Integer("PortInput"),Speed=Decimal("SpeedInput"),Display=10,Input=Get<TextBox>("FileInput").Text.Trim(),Output=Get<TextBox>("OutputInput").Text.Trim(),Url=Get<TextBox>("UrlInput").Text.Trim()};
   int b=Integer("BudgetInput"),t=Integer("TimeoutInput");o.Validate();if(b<1||b>100000||t<100||t>10000)throw new Exception("抽样预算 1–100000；连接超时 100–10000 ms。");options=o;budget=b;timeout=t;
  }
  void SourceInfo(){
   Text("CurrentSource",options.Input);Text("ModeHint","门槛  "+options.Latency+" ms · "+(options.Loss*100).ToString("0.##")+"% 失败率");
   string file=Path.IsPathRooted(options.Input)?options.Input:Path.Combine(Program.Home,options.Input);
   if(File.Exists(file)){int count=File.ReadAllLines(file).Count(s=>!String.IsNullOrWhiteSpace(s)&&!s.TrimStart().StartsWith("#"));Text("SourceDetails",count+" 行来源 · 快速抽样预算 "+budget+" · 历史记录最多保留 7 天并重新测量。\n完整扫描按 /24 子网抽样，不代表逐个扫描所有地址。");}
   string official=Path.Combine(Program.Home,"official-ip.txt.source.json");if(File.Exists(official))try {var d=json.Deserialize<Dictionary<string,object>>(File.ReadAllText(official));Text("OfficialStatus","上次获取："+d["fetched_at"]+" · "+d["prefixes"]+" 段");}catch{}
  }
  void Enable(bool enabled){
   Get<Button>("StartButton").IsEnabled=enabled;Get<Button>("SettingsButton").IsEnabled=enabled;Get<Grid>("Modes").IsEnabled=enabled;
   foreach(string s in new[]{"RefreshSourceButton","LocalSourceButton","CustomSourceButton"})Get<Button>(s).IsEnabled=enabled;
   Get<Button>("StopButton").IsEnabled=!enabled;
  }
  void Log(string text){
   var box=Get<TextBox>("LogBox");string line=DateTime.Now.ToString("HH:mm:ss")+"  "+text;
   lock(logGate)fullLog.AppendLine(line);
   box.AppendText(line+"\r\n");if(box.Text.Length>90000)box.Text=box.Text.Substring(box.Text.Length-60000);box.ScrollToEnd();
  }
  void QueueEvent(string line,int id){
   lock(logGate)fullLog.AppendLine(line);
   if(Window.Dispatcher.HasShutdownStarted)return;
   Window.Dispatcher.BeginInvoke(new Action(delegate{if(id==generation)Event(line);}));
  }
  string S(Dictionary<string,object>d,string key){object v;return d.TryGetValue(key,out v)&&v!=null?Convert.ToString(v,CultureInfo.InvariantCulture):"";}
  double N(Dictionary<string,object>d,string key){double n;return Double.TryParse(S(d,key),NumberStyles.Float,CultureInfo.InvariantCulture,out n)?n:0;}
  void Event(string line){
   Dictionary<string,object>d;try{d=json.Deserialize<Dictionary<string,object>>(line);}catch{Log(line);return;}
   string type=S(d,"type"),stage=S(d,"stage");
   if(type=="source"){Text("ProbeMetric","0 / "+S(d,"candidates"));Text("ProbeHint",S(d,"candidates")+" 个候选 / "+S(d,"blocks")+" 个来源子网");Text("StateBadge","并发探测");Log("候选 "+S(d,"candidates")+"；来源子网 "+S(d,"blocks")+"；模式 "+S(d,"mode"));}
   if(type=="progress") {
    double total=N(d,"total"),done=N(d,"done");
    if(stage=="tcp") {lastProbeDone=probeOffset+(int)done;lastPassed=passOffset+(int)N(d,"passed");Text("ProbeMetric",lastProbeDone+" / "+(probeOffset+(int)total));Text("PassMetric",lastPassed.ToString());Text("StageText","并发探测 · "+lastProbeDone+" / "+(probeOffset+(int)total)+"，通过 "+lastPassed);Get<ProgressBar>("RunProgress").Value=total>0?10+done/total*40:0;}
    if(stage=="http"){Text("StateBadge","HTTP 预检");Text("StageText","HTTP 可用性预检 · "+done+" / "+total+"，通过 "+S(d,"passed"));Get<ProgressBar>("RunProgress").Value=total>0?50+done/total*10:50;}
    if(stage=="download"){Text("StateBadge","下载验证");Text("StageText","独立下载验证 · "+S(d,"ip")+" · 已验证 "+S(d,"passed"));Get<ProgressBar>("RunProgress").Value=total>0?60+done/total*38:60;}
   }
   if(type=="stage") {if(stage=="refine"){probeOffset=lastProbeDone;passOffset=lastPassed;Text("StageText","补充探索优秀子网 · "+S(d,"candidates")+" 个额外候选");}Log(stage+" · "+S(d,"message")+ (stage=="tcp_done"?"探测次数 "+S(d,"attempts")+" / 原计划 "+S(d,"full_attempts"):""));}
   if(type=="result") {
    var m=d["result"] as Dictionary<string,object>;if(m!=null&&S(m,"state")=="verified"&&N(m,"speed")>0){
     var row=new ResultRow{IP=S(m,"ip"),Latency=N(m,"latency"),LossPercent=N(m,"loss")*100,Speed=N(m,"speed"),Region=S(m,"region")};
     var old=rows.FirstOrDefault(r=>r.IP==row.IP);if(old!=null)rows.Remove(old);rows.Add(row);UpdateBest();Log("实测 "+row.IP+"  "+row.Speed.ToString("F2")+" MB/s");}
   }
   if(type=="diagnostic"){Log((S(d,"ip")==""?"":S(d,"ip")+" · ")+S(d,"message"));}
   if(type=="error"){lastError=S(d,"message");Log("未完成："+lastError);}
   if(type=="done"){hasDone=true;lastOutcome=S(d,"outcome");lastSummary=S(d,"message");if(d.ContainsKey("tcp_passed"))Text("PassMetric",S(d,"tcp_passed"));Log("本轮完成 · "+S(d,"count")+" 个下载验证结果；用时 "+N(d,"seconds").ToString("F1")+" 秒；下载 "+(N(d,"bytes")/1024/1024).ToString("F1")+" MiB");if(lastSummary!="")Log(lastSummary);Text("TimeHint",(N(d,"bytes")/1024/1024).ToString("F1")+" MiB 测试流量");}
  }
  void UpdateBest(){
   Text("VerifiedMetric",rows.Count.ToString());Text("ResultCount",rows.Count+" 个");Get<StackPanel>("EmptyState").Visibility=rows.Count==0?Visibility.Visible:Visibility.Collapsed;
   var best=rows.OrderByDescending(r=>r.Speed).FirstOrDefault();Get<Button>("CopyBestButton").IsEnabled=best!=null;
   if(best!=null){Text("BestIP",best.IP);Text("BestNote",best.Speed.ToString("F2")+" MB/s   ·   "+best.Latency.ToString("F2")+" ms   ·   失败率 "+best.LossPercent.ToString("F1")+"%   ·   "+best.Region);}
   Get<DataGrid>("ResultsGrid").Items.SortDescriptions.Clear();Get<DataGrid>("ResultsGrid").Items.SortDescriptions.Add(new System.ComponentModel.SortDescription("Speed",System.ComponentModel.ListSortDirection.Descending));
  }
  async Task Run(bool test){
   if(running||refreshing)return;Page(0);fixture=test;string logRun="";
   try {
    options.Validate();string exe=Path.Combine(Program.Home,"cfst-fast.exe");if(!File.Exists(exe))throw new FileNotFoundException("缺少 cfst-fast.exe，请保留完整软件目录。");
    currentRun=Path.Combine(Program.Home,test?"verification":"results",DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));Directory.CreateDirectory(currentRun);
    logRun=currentRun;
    string sourceFile=Path.IsPathRooted(options.Input)?options.Input:Path.Combine(Program.Home,options.Input);string inputName=Path.GetFileName(sourceFile);
    if(inputName.Equals(options.Output,StringComparison.OrdinalIgnoreCase))throw new Exception("输入文件与结果文件不能同名。");
    File.Copy(sourceFile,Path.Combine(currentRun,inputName));
    var runOptions=Options.Load(Path.Combine(Program.Home,"settings.xml"));runOptions.Threads=options.Threads;runOptions.Probes=options.Probes;runOptions.Port=options.Port;runOptions.Latency=options.Latency;runOptions.Loss=options.Loss;runOptions.Downloads=options.Downloads;runOptions.Duration=options.Duration;runOptions.Speed=options.Speed;runOptions.Input=inputName;runOptions.Output=options.Output;runOptions.Url=options.Url;
    string arguments=runOptions.Arguments()+" -mode "+mode+" -budget "+budget+" -timeout "+timeout+" -history "+Options.Quote(Path.Combine(Program.Home,"history-cache.json"));
    File.WriteAllText(Path.Combine(currentRun,"command.txt"),"cfst-fast.exe "+arguments,Encoding.UTF8);
    if(!test){options.Save(Path.Combine(Program.Home,"settings.xml"));SaveExtra();}
    running=true;hasDone=false;lastError="";lastOutcome="";lastSummary="";probeOffset=passOffset=lastProbeDone=lastPassed=0;generation++;int id=generation;Enable(false);rows.Clear();UpdateBest();currentFile="";
    Get<Button>("OpenResultButton").IsEnabled=false;Get<TextBox>("LogBox").Clear();lock(logGate)fullLog.Clear();watch.Restart();
    Text("BestIP","正在寻找本轮优选…");Text("BestNote","仅本轮完整通过探测、HTTP 和下载验证的 IP 才参与排名。");Text("EmptyTitle","测速进行中");Text("EmptyNote","候选验证通过后逐条展示。");Text("TimeHint","不自动放宽筛选门槛");Text("VerifiedMetric","0");Text("PassMetric","0");Text("StateBadge","候选生成");Text("ResultSource",test?"界面验证 · 以下为合成数据，不是真实测速":"本轮实测 · "+DateTime.Now.ToString("MM-dd HH:mm"));
    Log("命令：cfst-fast.exe "+arguments);
    engine=new Engine();int code=await engine.Run(test?Assembly.GetExecutingAssembly().Location:exe,test?"--fixture-v2 "+fixtureMode:arguments,currentRun,s=>QueueEvent(s,id));
    await Window.Dispatcher.InvokeAsync(delegate{},DispatcherPriority.Background);watch.Stop();
    if(engine.Cancelled){rows.Clear();UpdateBest();Text("StateBadge","已停止");Text("BestIP","本轮测速已停止");Text("BestNote","部分结果不作为最终推荐；上次成功 CSV 保持不变。");Text("StageText","已停止 · 可以调整设置后重新开始");}
    else if(code!=0||!hasDone){rows.Clear();UpdateBest();Text("StateBadge","未完成");Text("BestIP","这次没有完成测速");Text("BestNote",lastError==""?"请展开日志查看原因。":lastError);Text("StageText","未完成 · 旧结果没有被当成本轮结果");}
    else {
     string csv=Path.Combine(currentRun,options.Output);if(!File.Exists(csv))throw new Exception("引擎结束但没有生成 CSV，请检查日志。");
     var confirmed=Result.Read(csv).Where(r=>r.Speed>0).ToList();rows.Clear();foreach(var m in confirmed)rows.Add(new ResultRow{IP=m.IP,Latency=m.Latency,LossPercent=m.Loss*100,Speed=m.Speed,Region=m.Region});UpdateBest();
     currentFile=csv;Get<Button>("OpenResultButton").IsEnabled=true;Get<ProgressBar>("RunProgress").Value=100;
     Text("StateBadge",rows.Count>0?"测速完成":"暂无达标 IP");Text("StageText","已完成 · "+rows.Count+" 个可推荐结果 · 仅代表当前线路和时段");
     if(rows.Count==0){Text("BestIP","本轮暂无达标 IP");Text("BestNote","门槛保持不变；可展开日志检查延迟过滤或下载地址。");Text("EmptyTitle","没有通过全部验证的候选");Text("EmptyNote","软件没有自动放宽延迟或失败率门槛。");}
     if(rows.Count==0&&lastOutcome=="download_failed"){Text("StateBadge","下载验证失败");Text("BestIP","有低延迟 IP，但下载未成功");Text("BestNote",lastSummary);Text("EmptyTitle","TCP 可用，下载请求未通过");Text("EmptyNote","查看日志中的 HTTP、TLS 或超时原因；不代表没有可用 IP。");Text("StageText",lastSummary);Get<TextBox>("LogBox").Visibility=Visibility.Visible;}
     else if(rows.Count==0&&lastOutcome=="tcp_empty"){Text("BestIP","没有 IP 通过延迟筛选");Text("BestNote",lastSummary);Text("EmptyTitle","本轮 TCP 筛选未找到达标项");Text("EmptyNote","尚未执行下载测试。");}
     else if(rows.Count==0&&lastOutcome=="speed_filtered"){Text("StateBadge","速度未达标");Text("BestIP","已有下载数据，速度低于门槛");Text("BestNote",lastSummary);Text("EmptyTitle","下载成功，但未达到速度下限");}
     if(!test)File.Copy(csv,Path.Combine(Program.Home,options.Output),true);
    }
   }catch(Exception e){lastError=e.Message;Log(e.ToString());Text("StateBadge","未完成");Text("BestIP","请检查设置或运行日志");Text("BestNote",e.Message);}
   finally {
    if(logRun!="")try {lock(logGate)File.WriteAllText(Path.Combine(logRun,"run.log"),fullLog.ToString(),Encoding.UTF8);}catch{}
    running=false;watch.Stop();Text("TimeMetric",watch.Elapsed.ToString(@"mm\:ss"));Enable(true);Get<Button>("StopButton").IsEnabled=false;
    if(engine!=null){engine.Dispose();engine=null;}if(closing)Window.Close();
   }
  }
  async Task RefreshSource(){
   if(running||refreshing)return;refreshing=true;Enable(false);Get<Button>("StopButton").IsEnabled=false;Text("OfficialStatus","正在获取官方 IPv4 网段并校验…");
   try{generation++;int id=generation;engine=new Engine();string target=Path.Combine(Program.Home,"official-ip.txt");
    int code=await engine.Run(Path.Combine(Program.Home,"cfst-fast.exe"),"-refresh -f "+Options.Quote(target),Program.Home,s=>QueueEvent(s,id));
    await Window.Dispatcher.InvokeAsync(delegate{},DispatcherPriority.Background);
    if(code!=0||!File.Exists(target))throw new Exception("更新未成功，原 IP 文件保持不变。");
    options.Input="official-ip.txt";options.Save(Path.Combine(Program.Home,"settings.xml"));SourceInfo();
   }catch(Exception e){Text("OfficialStatus",e.Message);}finally{refreshing=false;Enable(true);Get<Button>("StopButton").IsEnabled=false;if(engine!=null){engine.Dispose();engine=null;}if(closing)Window.Close();}
  }
  void Copy(ResultRow row){if(row==null)return;try{Clipboard.SetText(row.IP);Text("StageText","已复制 "+row.IP);}catch(Exception e){Text("StageText","复制未完成："+e.Message);}}
  void OpenFolder(string path){try{Process.Start(new ProcessStartInfo("explorer.exe",Options.Quote(path)){UseShellExecute=true});}catch(Exception e){Text("StageText",e.Message);}}
  void LoadHistory(){
   var data=new List<HistoryRow>();string path=Path.Combine(Program.Home,"results");if(Directory.Exists(path))foreach(string dir in Directory.GetDirectories(path).OrderByDescending(d=>d).Take(40)){
    string summary=Path.Combine(dir,"run-summary.json");string desc="旧版或未完成记录 · 双击打开目录";
    if(File.Exists(summary))try{var d=json.Deserialize<Dictionary<string,object>>(File.ReadAllText(summary));var a=d.ContainsKey("results")?d["results"] as object[]:null;desc="模式 "+S(d,"mode")+" · 用时 "+N(d,"seconds").ToString("F1")+" 秒 · "+(a==null?0:a.Length)+" 个下载结果";}catch{}
    data.Add(new HistoryRow{Title=Path.GetFileName(dir),Description=desc,Path=dir});
   }Get<ListBox>("HistoryList").ItemsSource=data;
  }
  void Screenshot(string name){
   var log=Get<TextBox>("LogBox");string originalLog=log.Text;
   try{
    log.Text=originalLog.Replace(Program.Home,"[app-directory]\\");Window.UpdateLayout();
    var content=(FrameworkElement)Window.Content;
    var bitmap=new RenderTargetBitmap((int)Window.ActualWidth,(int)Window.ActualHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(Window);
    var cropped=new CroppedBitmap(bitmap,new Int32Rect(0,0,Math.Min(bitmap.PixelWidth,(int)content.ActualWidth),Math.Min(bitmap.PixelHeight,(int)content.ActualHeight)));
    var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(cropped));using(var s=File.Create(Path.Combine(Program.Home,"verification",name)))encoder.Save(s);
   }finally{log.Text=originalLog;}
  }
  async Task Smoke(){
   string result="";try{
    options=new Options();FillSettings();ReadSettings();if(options.Arguments()!=new Options().Arguments())throw new Exception("Default parameters changed");
    await Run(true);if(rows.Count!=2||Get<TextBlock>("BestIP").Text!="104.16.12.8"||!Get<Button>("StartButton").IsEnabled||Get<Button>("StopButton").IsEnabled)throw new Exception("Process / results / controls failed");
    Text("ResultSource","界面验证 · 合成示例，不是当前网络真实测速");Text("TimeMetric","00:42");Text("StateBadge","测速完成");Screenshot("modern-overview.png");
    Page(1);Screenshot("modern-sources.png");Page(0);Get<Grid>("SettingsOverlay").Visibility=Visibility.Visible;Screenshot("modern-settings.png");Get<Grid>("SettingsOverlay").Visibility=Visibility.Collapsed;
    Window.Width=1060;Window.Height=760;Window.UpdateLayout();Screenshot("modern-compact.png");
    var button=Get<Button>("StartButton");if(button.ActualWidth<100||Get<DataGrid>("ResultsGrid").ActualHeight<80)throw new Exception("Compact layout clipping");
    fixtureMode="empty";await Run(true);if(rows.Count!=0||Get<Button>("CopyBestButton").IsEnabled||Get<TextBlock>("StateBadge").Text!="暂无达标 IP")throw new Exception("Empty run reused old results");
    fixtureMode="download-failed";await Run(true);if(Get<TextBlock>("StateBadge").Text!="下载验证失败"||!Get<TextBlock>("BestNote").Text.Contains("2531")||Get<TextBox>("LogBox").Visibility!=Visibility.Visible)throw new Exception("HTTP failures confused with TCP-empty results");
    Screenshot("modern-download-failure.png");
    Get<Button>("UpstreamPreset").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));ReadSettings();
    if(options.Threads!=200||options.Probes!=4||options.Latency!=200||options.Loss!=1||options.Downloads!=20||mode!="full")throw new Exception("Upstream parameter preset mismatch");
    options=new Options();FillSettings();Get<RadioButton>("FastMode").IsChecked=true;
    fixtureMode="fail";await Run(true);if(rows.Count!=0||Get<TextBlock>("StateBadge").Text!="未完成")throw new Exception("Failed run accepted");
    fixtureMode="wait";var waiting=Run(true);await Task.Delay(250);engine.Cancel();await waiting;if(rows.Count!=0||Get<TextBlock>("StateBadge").Text!="已停止"||!Get<Button>("StartButton").IsEnabled)throw new Exception("Stop failed");
    fixtureMode="";
    result="PASS: WPF startup; exact defaults; child JSONL pipe; verified-only results; speed ordering; controls; source/settings pages; 1240x840 and 1060x760 layout; empty-run isolation; TCP-vs-download-failure diagnostics; upstream 200/4/200ms/1.0/20/full preset; nonzero exit; stop recovery.";
   }catch(Exception e){result="FAIL: "+e;}
   File.WriteAllText(Path.Combine(Program.Home,"verification","modern-ui-test.txt"),result,Encoding.UTF8);Window.Close();
  }
 }
}
