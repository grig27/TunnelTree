using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using System.Reflection;
using System.Text.Json.Nodes;
using TunnelTree.App.ViewModels;
using TunnelTree.App.Diagnostics;
using TunnelTree.App.Views;
using TunnelTree.Core;
using TTApp=TunnelTree.App.App;

namespace TunnelTree.Gui.Tests;

/// <summary>Headless UI regression for log selection, without starting sing-box or touching a real installation.</summary>
internal static class Program
{
    [STAThread]
    public static void Main()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "data");
        string legacy = Path.Combine(AppContext.BaseDirectory, "settings.json");
        if (Directory.Exists(folder) || File.Exists(legacy) || File.Exists(legacy + ".bak"))
            throw new InvalidOperationException("Run the GUI test in an isolated output directory (unexpected existing data).");
        Directory.CreateDirectory(folder);
        try
        {
            ApplicationJournal.Start(Path.Combine(folder, "logs"));
            var connection=new VpnConnection("conn","Synthetic","outbounds",new JsonObject{["type"]="direct"});
            var p=new VpnProfile("test","Test",[new VpnNode("node","conn")]);
            var q=new VpnProfile("other","Other",[new VpnNode("node2","conn")]);
            TunnelTreeConfigurationStorage.Save(new TunnelTreeConfiguration(1,[connection],[p,q]),Path.Combine(folder,"configuration.json"));
            AppBuilder.Configure<TTApp>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).SetupWithoutStarting();
            var window=new MainWindow();var vm=(MainViewModel)window.DataContext!;
            var append=typeof(MainViewModel).GetMethod("AppendLog", BindingFlags.NonPublic|BindingFlags.Instance)!;
            void Append(string id,string message) => append.Invoke(vm,[id,"test",message]);
            for(int i=0;i<100;i++)Append(p.Id,$"synthetic line {i} words for selecting");
            Append(q.Id,"only other profile");
            var tabs=window.FindControl<TabControl>("BottomTabs")!;
            var log=window.FindControl<TextBox>("LogBox")!;
            var live=window.FindControl<CheckBox>("FollowLog")!;
            var refresh=typeof(MainWindow).GetMethod("RefreshLog",BindingFlags.NonPublic|BindingFlags.Instance)!;
            void Tick()=>refresh.Invoke(window,[false]);
            void Check(bool ok,string name){if(!ok)throw new Exception("FAIL: "+name);Console.WriteLine("PASS: "+name);}
            void Pump(int milliseconds)
            {
                var timer=System.Diagnostics.Stopwatch.StartNew();
                do { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); } while(timer.ElapsedMilliseconds < milliseconds);
            }
            window.Show();Pump(100);
            Check(log.Text?.Contains("synthetic line 99")==true && live.IsChecked==true,"Live log is displayed");
            Point pt=log.TranslatePoint(new Point(18,18),window)!.Value;
            window.MouseDown(pt,MouseButton.Left,RawInputModifiers.None);
            window.MouseMove(pt+new Vector(250,20),RawInputModifiers.LeftMouseButton);
            window.MouseUp(pt+new Vector(250,20),MouseButton.Left,RawInputModifiers.None);
            Pump(100);
            Check(live.IsChecked==false && !string.IsNullOrEmpty(log.SelectedText),"Mouse drag pauses and selects actual log text");
            var text=log.Text;var selected=log.SelectedText;int begin=log.SelectionStart,end=log.SelectionEnd;
            Parallel.For(0,100_000,i=>Append(p.Id,$"incoming {i} {new string('x',64)}"));
            Append(p.Id,"latest marker");
            Pump(600);Tick();
            Check(log.Text==text && log.SelectedText==selected && log.SelectionStart==begin && log.SelectionEnd==end,"Selection survives 100000 concurrent log writes and timer");
            log.Copy();Pump(100);
            Check(window.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult()==selected,"Copy selected text via actual TextBox clipboard");
            live.IsChecked=true;Pump(200);
            Check(log.Text?.Contains("latest marker")==true && log.Text.Length<=24_000 && log.SelectionStart==log.SelectionEnd && vm.DiagnosticLog(p.Id).Length>log.Text.Length,"Resume follows fresh bounded preview; full buffer still retained");
            window.MouseWheel(pt,new Vector(0,1),RawInputModifiers.None);Pump(100);
            Check(live.IsChecked==false,"Mouse wheel pauses automatic follow");
            vm.SelectedTreeItem=vm.Profiles.Single(item=>item.Profile.Id==q.Id);
            Tick();Check(log.Text?.Contains("only other profile")==true && !log.Text.Contains("latest marker"),"Profile switch resets snapshot even while paused");
            vm.SelectedTreeItem=vm.Profiles.Single(item=>item.Profile.Id==p.Id);
            Tick();
            text=log.Text;Append(p.Id,"later message");
            tabs.SelectedIndex=1;Pump(100);tabs.SelectedIndex=0;Pump(100);
            Check(log.Text==text,"Leaving and returning to paused tab preserves snapshot");
            live.IsChecked=true;Pump(100);Check(log.Text?.Contains("later message")==true,"Resume after tab switching updates preview");
            // The main view's Clear button explicitly refreshes even while the viewer is paused.
            live.IsChecked=false;
            window.GetVisualDescendants().OfType<Button>().Single(b=>Equals(b.Content,"Clear")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(log.Text=="","Clear updates the paused preview");
            Append(p.Id,"diagnostic marker");
            var diagnostics=new DiagnosticsWindow(vm);
            diagnostics.Show(window);
            Pump(100);
            var pages=diagnostics.FindControl<TabControl>("Pages")!;
            pages.SelectedItem=pages.Items.OfType<TabItem>().Single(t=>Equals(t.Header,"Log"));
            var diagLog=diagnostics.FindControl<TextBox>("LogTextBox")!;
            var auto=diagnostics.FindControl<CheckBox>("AutoRefresh")!;
            WaitFor(()=>diagLog.Text?.Contains("diagnostic marker")==true,"Diagnostics log loaded");
            Point dp=diagLog.TranslatePoint(new Point(18,18),diagnostics)!.Value;
            diagnostics.MouseDown(dp,MouseButton.Left,RawInputModifiers.None);
            diagnostics.MouseMove(dp+new Vector(140,0),RawInputModifiers.LeftMouseButton);
            diagnostics.MouseUp(dp+new Vector(140,0),MouseButton.Left,RawInputModifiers.None);
            Pump(100);
            Check(auto.IsChecked==false && !string.IsNullOrEmpty(diagLog.SelectedText),"Selecting diagnostics log pauses its automatic refresh");
            string? diagText=diagLog.Text; string diagSelection=diagLog.SelectedText;
            Append(p.Id,"new diagnostic marker");
            Pump(2200);
            Check(diagLog.Text==diagText && diagLog.SelectedText==diagSelection,"Diagnostics selection survives automatic refresh interval");
            diagnostics.GetVisualDescendants().OfType<Button>().Single(b=>Equals(b.Content,"Refresh")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(()=>diagLog.Text?.Contains("new diagnostic marker")==true,"Explicit diagnostics refresh still works");
            diagnostics.Close();

            // Application log is global and has its own independent selection and follow state.
            ApplicationJournal.Current.Write("test", "application marker");
            tabs.SelectedItem = window.FindControl<TabItem>("ApplicationLogTab");
            var appLog = window.FindControl<TextBox>("ApplicationLogBox")!;
            var appLive = window.FindControl<CheckBox>("FollowApplicationLog")!;
            Pump(100);
            Check(appLog.Text?.Contains("application marker") == true && !appLog.Text.Contains("diagnostic marker") &&
                appLog.Text.Contains("Settings loaded"), "Application tab displays global startup and engine selection, not profile output");
            Point ap = appLog.TranslatePoint(new Point(18,18), window)!.Value;
            window.MouseDown(ap, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(ap + new Vector(160,0), RawInputModifiers.LeftMouseButton);
            window.MouseUp(ap + new Vector(160,0), MouseButton.Left, RawInputModifiers.None);
            Pump(100);
            Check(appLive.IsChecked == false && !string.IsNullOrEmpty(appLog.SelectedText), "Application log selection pauses its own follow state");
            string? appText = appLog.Text;
            string appSelection = appLog.SelectedText;
            ApplicationJournal.Current.Write("test", "app later marker");
            vm.SelectedTreeItem = vm.Profiles.Single(item => item.Profile.Id == q.Id);
            Pump(650);
            Check(appLog.Text == appText && appLog.SelectedText == appSelection,
                "Application log selection survives timer and profile change");
            appLive.IsChecked = true;
            Pump(100);
            Check(appLog.Text?.Contains("app later marker") == true, "Application log resumes independently");
            window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Copy app log"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(100);
            Check(window.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult() == ApplicationJournal.Current.Text(), "Copy application log delivers full retained history");
            window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Copy path"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(100);
            Check(window.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult() == ApplicationJournal.Current.FilePath, "Copy path gives the actual file");

            void WaitFor(Func<bool> done,string name)
            {
                var timer=System.Diagnostics.Stopwatch.StartNew();
                while (!done() && timer.ElapsedMilliseconds < 5000) Pump(20);
                Check(done(),name);
            }
            var stop=vm.StopOwnedProcessesAsync();while(!stop.IsCompleted)Pump(10);stop.GetAwaiter().GetResult();
        }
        finally
        {
            ApplicationJournal.Current.DisposeAsync().AsTask().GetAwaiter().GetResult();
            Directory.Delete(folder, recursive: true);
        }
    }
}
