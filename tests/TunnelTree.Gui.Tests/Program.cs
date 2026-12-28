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
            TunnelTree.App.Localization.LocalizationService.Apply("en");
            var connection=new VpnConnection("conn","Synthetic","outbounds",new JsonObject{["type"]="direct"});
            var p=new VpnProfile("test","Test",[new VpnNode("node","conn",[new VpnNode("nested","conn")])]);
            var q=new VpnProfile("other","Other",[new VpnNode("node2","conn")]);
            var deleteProfile = new VpnProfile("delete-test", "Delete test",
                [new VpnNode("a", "conn", [new VpnNode("b", "conn")]), new VpnNode("c", "conn", [new VpnNode("d", "conn")]), new VpnNode("e", "conn")],
                new VpnRoutingPlan(VpnRoutingPlan.NodeTarget("b"),
                [
                    new VpnRouteGroup("Routes", 15, true,
                    [
                        new VpnRouteRule("domain", "a.example", VpnRoutingPlan.NodeTarget("a"), 10),
                        new VpnRouteRule("domain", "b.example", VpnRoutingPlan.NodeTarget("b"), 20, false),
                        new VpnRouteRule("domain", "c.example", VpnRoutingPlan.NodeTarget("c"), 30),
                        new VpnRouteRule("domain", "e.example", VpnRoutingPlan.NodeTarget("e"), 40)
                    ])
                ]), DnsQueryStrategy.Ipv4Only);
            // Synthetic endpoints use documentation-only addresses; no actual VPN is started.
            var ams = new VpnConnection("ams-config", "AMS test", "endpoints", new JsonObject
            {
                ["type"] = "wireguard", ["address"] = new JsonArray("10.101.0.2/32"),
                ["peers"] = new JsonArray(new JsonObject { ["address"] = "192.0.2.10", ["port"] = 51820 })
            });
            var sg = new VpnConnection("sg-config", "SG test", "endpoints", new JsonObject
            {
                ["type"] = "wireguard", ["address"] = new JsonArray("10.102.0.2/32"),
                ["peers"] = new JsonArray(new JsonObject { ["address"] = "198.51.100.10", ["port"] = 51820 })
            });
            var cascadeProfile = new VpnProfile("cascade-add", "Cascade add", [new VpnNode("ams-add", ams.Id)]);
            var moveProfile = new VpnProfile("cascade-move", "Cascade move", [new VpnNode("ams-move", ams.Id), new VpnNode("sg-move", sg.Id)],
                new VpnRoutingPlan(VpnRoutingPlan.Direct,
                [
                    new VpnRouteGroup("Exits", 10, true,
                    [
                        new VpnRouteRule("domain_suffix", "sg.example", VpnRoutingPlan.NodeTarget("sg-move"), 10),
                        new VpnRouteRule("domain_suffix", "ams.example", VpnRoutingPlan.NodeTarget("ams-move"), 20)
                    ])
                ]), DnsQueryStrategy.Ipv4Only);
            TunnelTreeConfigurationStorage.Save(new TunnelTreeConfiguration(1,[connection,ams,sg],[p,q,deleteProfile,cascadeProfile,moveProfile]),Path.Combine(folder,"configuration.json"));
            ApplicationSettingsStorage.Save(new ApplicationSettings(baseSettings: new SingBoxBaseSettings(
                tun: new TunSettings(dnsServer: "192.0.2.53", bootstrapDnsServer: "192.0.2.54"))),
                Path.Combine(folder, "settings.json"));
            AppBuilder.Configure<TTApp>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).SetupWithoutStarting();
            var window=new MainWindow();var vm=(MainViewModel)window.DataContext!;
            var configureStartup = typeof(MainWindow).GetMethod("ConfigureStartup", BindingFlags.NonPublic | BindingFlags.Instance)!;
            // Simulate a successfully registered tray; headless has no native notification area.
            configureStartup.Invoke(window, [true, false, false]);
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
            Check(window.ShowInTaskbar, "Main window remains on the taskbar");
            var profileTopology = window.FindControl<TunnelTree.App.Controls.TopologyView>("ProfileTopology")!;
            Check(profileTopology.GetVisualDescendants().OfType<Button>().Count(b => b.Tag is ProfileTreeItem) == 3,
                "Main topology draws computer and both node instances including repeated catalog settings");
            var rootItem = vm.SelectedProfileItem!;
            vm.SelectedTreeItem = rootItem.Children[0].Children[0];
            Pump(30);
            Check(ReferenceEquals(vm.SelectedProfileItem, rootItem) && vm.SelectedTopologyPath == "Computer → Synthetic → Synthetic",
                "Selecting a nested node keeps the profile selected and shows the complete path");
            Check(ReferenceEquals(profileTopology.SelectedItem, vm.SelectedTreeItem), "Topology selection follows the existing node selection");
            var cardsBefore = profileTopology.GetVisualDescendants().OfType<Button>().Where(b => b.Tag is ProfileTreeItem).ToArray();
            vm.SelectedTreeItem!.TrafficRate = "synthetic 125 B/s";
            vm.SelectedTreeItem.DownloadRate = 125;
            Pump(30);
            Check(profileTopology.GetVisualDescendants().OfType<Button>().Where(b => b.Tag is ProfileTreeItem).SequenceEqual(cardsBefore) &&
                profileTopology.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "synthetic 125 B/s"),
                "Per-node traffic updates card text without rebuilding topology controls");
            // Catalog inspection is independent of the selected topology node.
            var mainTabs = window.FindControl<TabControl>("MainTabs")!;
            mainTabs.SelectedItem = window.FindControl<TabItem>("CatalogTab");
            Pump(30);
            Check(vm.NodeSettingsTitle.Contains("Catalog") && vm.CatalogUsageText.Contains("Test"),
                "Catalog shows its own settings and profile references");
            mainTabs.SelectedIndex = 0;
            Pump(30);
            Check(vm.SelectedTreeItem?.Node?.Id == "nested", "Returning from catalog preserves the selected node");

            var editProfile = window.GetVisualDescendants().OfType<Button>()
                .Single(b => Equals(b.Content, "Edit profile…"));
            editProfile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(80);
            var editor = (ProfileEditorWindow)typeof(MainWindow).GetField("_profileEditor", BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(window)!;
            Check(editor.IsVisible && !editor.ShowInTaskbar, "Profile editing opens separately as an owned modal");
            editor.GetVisualDescendants().OfType<TabControl>().Single().SelectedIndex = 1;
            Pump(30);
            var dnsSource = editor.FindControl<ComboBox>("DnsSource")!;
            Check(dnsSource.IsEnabled && vm.SelectedDnsSource?.Value is null, "Profile DNS source defaults to application DNS");
            dnsSource.SelectedItem = vm.DnsSourceOptions.Single(o => o.Value == VpnProfile.SplitDns);
            Pump(100);
            Check(vm.SelectedTreeItem?.Profile.DnsSource == VpnProfile.SplitDns && vm.SelectedDnsSource?.Value == VpnProfile.SplitDns,
                "Profile editor stores split DNS source");
            dnsSource.SelectedItem = vm.DnsSourceOptions.Single(o => o.Value is null);
            Pump(100);
            Check(vm.SelectedTreeItem?.Profile.DnsSource is null, "Application DNS restores the legacy policy");
            var dnsStrategy = editor.FindControl<ComboBox>("DnsStrategy")!;
            Check(Equals(dnsStrategy.SelectedItem, "Default") && dnsStrategy.IsEnabled,
                "Profile editor shows Default DNS strategy");
            dnsStrategy.SelectedItem = "IPv4 only (ipv4_only)";
            Pump(100);
            Check(vm.SelectedTreeItem?.Profile.DnsStrategy == DnsQueryStrategy.Ipv4Only &&
                  Equals(dnsStrategy.SelectedItem, "IPv4 only (ipv4_only)"),
                "Changing DNS strategy saves ipv4_only on the selected profile");
            dnsStrategy.SelectedItem = "Default";
            Pump(100);
            Check(vm.SelectedTreeItem?.Profile.DnsStrategy is null, "Default DNS strategy clears the stored profile value");
            editor.Close();
            Pump(80);

            // Exercise the new topology's selection, the real command and its owned dialogs.
            vm.SelectedTreeItem = vm.Profiles.Single(item => item.Profile.Id == deleteProfile.Id);
            Pump(30);
            editProfile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(80);
            var deletionEditor = (ProfileEditorWindow)typeof(MainWindow).GetField("_profileEditor", BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(window)!;
            var deletionTopology = deletionEditor.FindControl<TunnelTree.App.Controls.TopologyView>("EditorTopology")!;
            Button SelectBranch(string id)
            {
                var card = deletionTopology.GetVisualDescendants().OfType<Button>().Single(b => b.Tag is ProfileTreeItem i && i.Node?.Id == id);
                card.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(50);
                Check(vm.SelectedTreeItem?.Node?.Id == id, "Clicking topology card selects node " + id);
                var button = deletionEditor.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Delete branch"));
                Check(button.IsEnabled && button.Command?.CanExecute(null) == true, "Delete command enabled for selected node " + id);
                button.Command!.Execute(null);
                Pump(80);
                return button;
            }
            void DialogButton(Window dialog, string label)
            {
                var button = dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, label));
                Check(button.IsEnabled, "Dialog button enabled: " + label);
                if (button.Command is { } command) command.Execute(button.CommandParameter);
                else button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(100);
            }
            VpnProfile SavedDeletionProfile()
            {
                var stored = TunnelTreeConfigurationStorage.Load(Path.Combine(folder, "configuration.json"));
                Check(stored.Succeeded && stored.Errors.Count == 0 && stored.Configuration!.Connections.Count == 3,
                    "Saved topology is valid and leaves the shared catalog intact");
                return stored.Configuration!.Profiles.Single(x => x.Id == deleteProfile.Id);
            }

            SelectBranch("d");
            var confirm = deletionEditor.OwnedWindows.OfType<ConfirmWindow>().Single();
            Check(!confirm.ShowInTaskbar && ReferenceEquals(confirm.Owner, deletionEditor), "Unreferenced branch confirmation belongs to profile editor");
            DialogButton(confirm, "No");
            Check(SavedDeletionProfile().RootNodes.Single(n => n.Id == "c").Children.Count == 1, "Cancel leaves an unreferenced branch intact");
            SelectBranch("d");
            DialogButton(deletionEditor.OwnedWindows.OfType<ConfirmWindow>().Single(), "Yes");
            Check(SavedDeletionProfile().RootNodes.Single(n => n.Id == "c").Children.Count == 0 &&
                  vm.SelectedTreeItem?.Node?.Id == "c", "Unreferenced child is deleted and parent is selected");

            SelectBranch("a");
            var resolve = deletionEditor.OwnedWindows.Single();
            var replacement = resolve.GetVisualDescendants().OfType<ComboBox>().Single();
            var deleteButton = resolve.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Delete"));
            Check(!resolve.ShowInTaskbar && !deleteButton.IsEnabled && replacement.SelectedItem is null,
                "Referenced branch cannot delete until replacement is explicitly selected");
            Check(replacement.ItemsSource!.Cast<object>().Count() == 3 &&
                  replacement.ItemsSource!.Cast<object>().All(x => !x.ToString()!.Contains("[a]") && !x.ToString()!.Contains("[b]")),
                "Replacement options exclude the entire removed subtree");
            DialogButton(resolve, "Cancel");
            Check(SavedDeletionProfile().RootNodes.Count == 3, "Cancel leaves the referenced subtree and routing intact");

            SelectBranch("a");
            resolve = deletionEditor.OwnedWindows.Single();
            replacement = resolve.GetVisualDescendants().OfType<ComboBox>().Single();
            replacement.SelectedItem = replacement.ItemsSource!.Cast<object>().Single(x => x.ToString()!.EndsWith("[c]"));
            Pump(30);
            DialogButton(resolve, "Delete");
            var deleted = SavedDeletionProfile();
            Check(deleted.RootNodes.Select(n => n.Id).SequenceEqual(new[] { "c", "e" }) &&
                  deleted.Routing!.FinalTarget == VpnRoutingPlan.NodeTarget("c") &&
                  deleted.Routing.Groups[0].Rules.Take(3).All(r => r.Target == VpnRoutingPlan.NodeTarget("c")) &&
                  !deleted.Routing.Groups[0].Rules[1].Enabled && deleted.DnsStrategy == DnsQueryStrategy.Ipv4Only,
                "Parent deletion removes descendants and retargets enabled, disabled and default routes without changing DNS");

            SelectBranch("e");
            resolve = deletionEditor.OwnedWindows.Single();
            resolve.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = true;
            Pump(30);
            DialogButton(resolve, "Delete");
            deleted = SavedDeletionProfile();
            Check(deleted.RootNodes.Single().Id == "c" &&
                  deleted.Routing!.FinalTarget == VpnRoutingPlan.NodeTarget("c") &&
                  deleted.Routing.Groups.Single().Priority == 15 &&
                  deleted.Routing.Groups.Single().Rules.Select(r => r.Priority).SequenceEqual(new[] { 10, 20, 30 }),
                "Explicit removal deletes only affected rules and preserves group, rule priorities and other routes");
            deletionEditor.Close();
            Pump(80);

            ProfileEditorWindow OpenCascadeEditor(VpnProfile profile)
            {
                vm.SelectedTreeItem = vm.Profiles.Single(item => item.Profile.Id == profile.Id);
                Pump(30);
                editProfile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(80);
                return (ProfileEditorWindow)typeof(MainWindow).GetField("_profileEditor", BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(window)!;
            }
            void PickNode(ProfileEditorWindow targetEditor, string id)
            {
                var topology = targetEditor.FindControl<TunnelTree.App.Controls.TopologyView>("EditorTopology")!;
                var card = topology.GetVisualDescendants().OfType<Button>().Single(b => b.Tag is ProfileTreeItem i && i.Node?.Id == id);
                card.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(50);
                Check(vm.SelectedTreeItem?.Node?.Id == id, "Editor selects intended transport/node " + id);
            }
            void RunEditorCommand(ProfileEditorWindow targetEditor, string content)
            {
                var button = targetEditor.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, content));
                Check(button.IsEnabled && button.Command?.CanExecute(null) == true, "Editor command enabled: " + content);
                button.Command!.Execute(null);
                Pump(100);
            }
            JsonObject GenerateTunPreview()
            {
                vm.SelectedMode = SingBoxRuntimeMode.Tun;
                vm.GenerateConfigCommand.Execute(null);
                Pump(60);
                return JsonNode.Parse(vm.GeneratedConfigPreview)!.AsObject();
            }

            var initialMode = vm.SelectedMode;
            var cascadeEditor = OpenCascadeEditor(cascadeProfile);
            PickNode(cascadeEditor, "ams-add");
            var editorCatalog = cascadeEditor.FindControl<ListBox>("EditorCatalog")!;
            editorCatalog.SelectedItem = vm.Connections.Single(c => c.Id == sg.Id);
            Pump(60);
            Check(vm.SelectedTreeItem?.Node?.Id == "ams-add" && vm.SelectedConnection?.Id == sg.Id &&
                  vm.ProposedTopologyPath == "New chain: Computer → AMS test → SG test",
                "Selecting a different catalog entry does not change the selected transport");
            RunEditorCommand(cascadeEditor, "Add exit after selected node");
            var created = vm.SelectedTreeItem!.Profile.RootNodes.Single();
            var child = created.Children.Single();
            Check(created.Id == "ams-add" && child.ConnectionId == sg.Id,
                "Adding SG after AMS stores SG as a child (not the opposite)");
            var generated = GenerateTunPreview();
            string amsTag = SingBoxConfigBuilder.GetNodeTag(created.Id, ams.Id);
            string sgTag = SingBoxConfigBuilder.GetNodeTag(child.Id, sg.Id);
            JsonObject Endpoint(JsonObject config, string tag) => config["endpoints"]!.AsArray().OfType<JsonObject>().Single(o => o["tag"]!.ToString() == tag);
            Check(generated["endpoints"]!.AsArray().Count == 2 &&
                  Endpoint(generated, amsTag)["detour"] is null &&
                  Endpoint(generated, sgTag)["detour"]!.ToString() == amsTag &&
                  generated["route"]!["final"]!.ToString() == sgTag,
                "Actual TUN JSON from editor uses AMS once, SG detour points to AMS and final points to SG");

            editorCatalog.SelectedItem = vm.Connections.Single(c => c.Id == sg.Id);
            Pump(30);
            RunEditorCommand(cascadeEditor, "Add independent connection");
            var duplicate = cascadeEditor.OwnedWindows.OfType<ConfirmWindow>().Single();
            Check(duplicate.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "No")).IsDefault,
                "Reusing the same WireGuard catalog entry asks for confirmation with No as default");
            DialogButton(duplicate, "No");
            Check(vm.SelectedTreeItem!.Profile.RootNodes.Count == 1, "Cancel duplicate leaves the cascade unchanged");
            cascadeEditor.Close();
            Pump(80);

            var moveEditor = OpenCascadeEditor(moveProfile);
            PickNode(moveEditor, "sg-move");
            RunEditorCommand(moveEditor, "Move branch…");
            var moveWindow = moveEditor.OwnedWindows.Single();
            var destination = moveWindow.GetVisualDescendants().OfType<ComboBox>().Single();
            Check(destination.ItemsSource!.Cast<object>().Count() == 1 &&
                  destination.ItemsSource!.Cast<object>().Single().ToString()!.Contains("AMS test") &&
                  !moveWindow.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Move branch…")).IsEnabled,
                "Move excludes current parent and the selected subtree and requires an explicit destination");
            DialogButton(moveWindow, "Cancel");
            Check(vm.SelectedTreeItem!.Profile.RootNodes.Count == 2, "Cancel move leaves both independent nodes");
            RunEditorCommand(moveEditor, "Move branch…");
            moveWindow = moveEditor.OwnedWindows.Single();
            destination = moveWindow.GetVisualDescendants().OfType<ComboBox>().Single();
            destination.SelectedIndex = 0;
            Pump(40);
            DialogButton(moveWindow, "Move branch…");
            var moved = vm.SelectedTreeItem!.Profile;
            var savedMove = TunnelTreeConfigurationStorage.Load(Path.Combine(folder, "configuration.json")).Configuration!.Profiles.Single(x => x.Id == moveProfile.Id);
            Check(moved.RootNodes.Single().Id == "ams-move" && savedMove.RootNodes.Single().Children.Single().Id == "sg-move" &&
                  vm.SelectedTreeItem?.Node?.Id == "sg-move" && moved.DnsStrategy == DnsQueryStrategy.Ipv4Only &&
                  moved.Routing!.Groups[0].Rules.SequenceEqual(moveProfile.Routing!.Groups[0].Rules),
                "Moving SG uses the existing node ID, persists the new parent and preserves routing/DNS");
            generated = GenerateTunPreview();
            amsTag = SingBoxConfigBuilder.GetNodeTag("ams-move", ams.Id);
            sgTag = SingBoxConfigBuilder.GetNodeTag("sg-move", sg.Id);
            var rules = generated["route"]!["rules"]!.AsArray().OfType<JsonObject>().ToArray();
            Check(generated["endpoints"]!.AsArray().Count == 2 &&
                  Endpoint(generated, amsTag)["detour"] is null &&
                  Endpoint(generated, sgTag)["detour"]!.ToString() == amsTag &&
                  rules.Single(r => r["domain_suffix"]?[0]?.ToString() == "sg.example")["outbound"]!.ToString() == sgTag &&
                  rules.Single(r => r["domain_suffix"]?[0]?.ToString() == "ams.example")["outbound"]!.ToString() == amsTag,
                "After moving branch the explicit SG and AMS rules use the correct shared chain");
            moveEditor.Close();
            Pump(80);
            vm.SelectedMode = initialMode;

            vm.SelectedTreeItem = vm.Profiles.Single(item => item.Profile.Id == p.Id);
            Pump(30);
            tabs.SelectedItem = window.FindControl<TabItem>("LogTab");
            Pump(80);
            Check(!new SettingsWindow(vm).ShowInTaskbar && !new ConnectionEditorWindow().ShowInTaskbar &&
                !new TextPromptWindow("New profile", "Profile name:", "New profile").ShowInTaskbar &&
                !new ConfirmWindow("Delete profile", "Delete?").ShowInTaskbar,
                "Modal Settings, connection, prompt and confirm windows stay off the taskbar");
            Check(new SchemaInspectorWindow().ShowInTaskbar, "Schema Inspector remains a normal taskbar window");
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
            tabs.SelectedItem=window.FindControl<TabItem>("ApplicationLogTab");Pump(100);tabs.SelectedItem=window.FindControl<TabItem>("LogTab");Pump(100);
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
            Check(diagnostics.ShowInTaskbar, "Diagnostics remains a normal taskbar window");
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

            var routingPlan = new VpnRoutingPlan(VpnRoutingPlan.NodeTarget("node"),
            [
                new VpnRouteGroup("Keep", 10, true,
                [
                    new VpnRouteRule("domain", "one.example", VpnRoutingPlan.NodeTarget("node"), 10),
                    new VpnRouteRule("domain_suffix", "two.example\nthree.example", VpnRoutingPlan.Direct, 20, false)
                ])
            ]);
            var routingProfile = new VpnProfile("route", "Route", [new VpnNode("node", "conn")], routingPlan);
            var routing = new RoutingEditorWindow(routingProfile, new Dictionary<string, VpnConnection> { ["conn"] = connection }, "node");
            var routingTask = routing.ShowDialog<VpnProfile?>(window);
            Pump(150);
            Check(!routing.ShowInTaskbar && ReferenceEquals(routing.Owner, window),
                "Routing editor is modal to the main window and hidden from the taskbar");
            var summaries = routing.GetVisualDescendants().OfType<TextBox>().Where(t => t.IsReadOnly).Select(t => t.Text).ToArray();
            Check(summaries.Contains("one.example") && summaries.Contains("2 values"), "Routing row shows a single value or the entry count");
            Check(routing.GetVisualDescendants().OfType<Button>().Count(b => Equals(b.Content, "…")) == 2 &&
                routing.GetVisualDescendants().OfType<Button>().Any(b => Equals(b.Content, "+ List")),
                "Each rule has a values editor button and the group has + List");
            routing.GetVisualDescendants().OfType<Button>().First(b => Equals(b.Content, "…"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(150);
            var valuesWindow = routing.OwnedWindows.OfType<RoutingValuesEditorWindow>().Single();
            Check(!valuesWindow.ShowInTaskbar && ReferenceEquals(valuesWindow.Owner, routing),
                "Values editor is modal to the routing window and hidden from the taskbar");
            var valuesBox = valuesWindow.GetVisualDescendants().OfType<TextBox>().Single(t => t.AcceptsReturn);
            Check(valuesBox.Text == "one.example" && valuesBox.AcceptsReturn, "Values editor shows one value per line");
            valuesBox.Text = "one.example\nbad host";
            Pump(50);
            valuesWindow.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "OK"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(50);
            Check(routing.OwnedWindows.OfType<RoutingValuesEditorWindow>().Any(), "Invalid domain list stays in the values editor");
            valuesBox.Text = "one.example, extra.example";
            valuesWindow.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Copy"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(80);
            Check(valuesWindow.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult() == "one.example\nextra.example",
                "Copy writes one value per line");
            valuesWindow.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "OK"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(150);
            Check(routing.GetVisualDescendants().OfType<TextBox>().Where(t => t.IsReadOnly).Any(t => t.Text == "2 values"),
                "Applying the values editor updates the row count");
            routing.GetVisualDescendants().OfType<Button>().First(b => Equals(b.Content, "…"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(150);
            var valuesAgain = routing.OwnedWindows.OfType<RoutingValuesEditorWindow>().Single();
            Check(valuesAgain.GetVisualDescendants().OfType<TextBox>().Single(t => t.AcceptsReturn).Text == "one.example\nextra.example",
                "Reopened values editor shows the copied list");
            valuesAgain.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Cancel"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(150);
            Check(routing.GetVisualDescendants().OfType<TextBox>().Where(t => t.IsReadOnly).Any(t => t.Text == "2 values"),
                "Cancel in the values editor keeps the previously applied list");
            routing.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "+ List"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(150);
            var cancelledList = routing.OwnedWindows.OfType<RoutingListEditorWindow>().Single();
            Check(!cancelledList.ShowInTaskbar && ReferenceEquals(cancelledList.Owner, routing) &&
                cancelledList.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("Throne") == true),
                "Add list is modal to routing, hidden from the taskbar and mentions Throne compatibility");
            cancelledList.GetVisualDescendants().OfType<TextBox>().Single(t => t.AcceptsReturn).Text =
                "processName: skipped.exe";
            cancelledList.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Cancel"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(150);
            Check(routing.GetVisualDescendants().OfType<Button>().Count(b => Equals(b.Content, "…")) == 2,
                "Cancel in Add list does not change the routing draft");
            routing.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "+ List"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(150);
            var listWindow = routing.OwnedWindows.OfType<RoutingListEditorWindow>().Single();
            listWindow.GetVisualDescendants().OfType<TextBox>().Single(t => t.AcceptsReturn).Text =
                "domainSuffix: added.example\nip: 192.168.9.0/24\nprocessName: tool.exe\nprocessPath: C:\\Apps\\tool.exe";
            listWindow.GetVisualDescendants().OfType<ComboBox>().Single().SelectedItem =
                listWindow.GetVisualDescendants().OfType<ComboBox>().Single().Items.OfType<RoutingListEditorWindow.Choice>()
                    .Single(c => c.Key == VpnRoutingPlan.NodeTarget("node"));
            listWindow.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "OK"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(150);
            Check(routing.GetVisualDescendants().OfType<Button>().Count(b => Equals(b.Content, "…")) == 6,
                "Mixed list adds new rules without removing existing ones");
            routing.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Save"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(100);
            var saved = routingTask.GetAwaiter().GetResult();
            Check(saved?.Routing is { Groups.Count: 1 } planSaved &&
                planSaved.Groups[0].Name == "Keep" && planSaved.Groups[0].Priority == 10 && planSaved.Groups[0].Enabled &&
                planSaved.Groups[0].Rules.Count == 6 &&
                planSaved.Groups[0].Rules[0] is { Kind: "domain", Values: "one.example\nextra.example", Priority: 10, Enabled: true } &&
                planSaved.Groups[0].Rules[1] is { Kind: "domain_suffix", Values: "two.example\nthree.example", Priority: 20, Enabled: false, Target: VpnRoutingPlan.Direct } &&
                planSaved.Groups[0].Rules.Skip(2).All(r => r.Target == VpnRoutingPlan.NodeTarget("node") && r.Enabled) &&
                planSaved.Groups[0].Rules[2].Kind == "domain_suffix" && planSaved.Groups[0].Rules[3].Kind == "ip_cidr" &&
                planSaved.Groups[0].Rules[4].Kind == "process_name" && planSaved.Groups[0].Rules[5] is { Kind: "process_path", Values: @"C:\Apps\tool.exe" },
                "Save keeps existing rule state and appends list rules with the chosen exit");
            var cancelledRouting = new RoutingEditorWindow(saved!, new Dictionary<string, VpnConnection> { ["conn"] = connection }, "node");
            var cancelledTask = cancelledRouting.ShowDialog<VpnProfile?>(window);
            Pump(150);
            cancelledRouting.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "+ Group"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(50);
            cancelledRouting.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Cancel"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(100);
            Check(cancelledTask.GetAwaiter().GetResult() is null && saved!.Routing!.Groups[0].Rules.Count == 6,
                "Cancel discards the routing draft and leaves the saved profile unchanged");

            var textPlan = new VpnRoutingPlan(VpnRoutingPlan.Direct,
            [
                new VpnRouteGroup("Text", 10, true,
                [
                    new VpnRouteRule("domain", "google.com", VpnRoutingPlan.NodeTarget("node"), 5, true),
                    new VpnRouteRule("ip_cidr", "192.168.2.0/24", VpnRoutingPlan.Direct, 15, false)
                ])
            ]);
            var textProfile = new VpnProfile("text-route", "TextRoute", [new VpnNode("node", "conn")], textPlan);
            var textRouting = new RoutingEditorWindow(textProfile, new Dictionary<string, VpnConnection> { ["conn"] = connection }, "node");
            var textTask = textRouting.ShowDialog<VpnProfile?>(window);
            Pump(150);
            Check(textRouting.GetVisualDescendants().OfType<Button>().Any(b => Equals(b.Content, "Text")) &&
                textRouting.GetVisualDescendants().OfType<Button>().Any(b => Equals(b.Content, "+ Group from text")),
                "Routing editor can switch a group to text and create a group from text");
            textRouting.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Text"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(80);
            var groupText = textRouting.GetVisualDescendants().OfType<TextBox>().Single(t => t.AcceptsReturn);
            Check(groupText.Text?.Contains("priority=5") == true && groupText.Text.Contains("enabled=false") &&
                groupText.Text.Contains("domain:google.com") && groupText.Text.Contains("ip:192.168.2.0/24"),
                "Extended group text shows mixed exits, priorities and Enabled");
            string originalText = groupText.Text ?? "";
            groupText.Text = originalText + "\n# kind=domain priority=1 enabled=true target=direct\ndomain:bad host";
            Pump(40);
            textRouting.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Apply text"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(40);
            Check(textRouting.GetVisualDescendants().OfType<TextBox>().Any(t => t.AcceptsReturn && (t.Text ?? "").Contains("bad host")),
                "Invalid group text stays in the text editor");
            textRouting.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Cancel text"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(80);
            Check(textRouting.GetVisualDescendants().OfType<Button>().Count(b => Equals(b.Content, "…")) == 2,
                "Cancel text restores the visual rules");
            textRouting.GetVisualDescendants().OfType<Button>().First(b => Equals(b.Content, "…"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(150);
            var ruleText = textRouting.OwnedWindows.OfType<RoutingValuesEditorWindow>().Single();
            Check(ruleText.GetVisualDescendants().OfType<ComboBox>().Any(), "Rule text editor allows a manual type");
            ruleText.GetVisualDescendants().OfType<TextBox>().Single(t => t.AcceptsReturn).Text = "processName:Cursor.exe";
            Pump(40);
            ruleText.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "OK"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(150);
            textRouting.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Text"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(80);
            var editedText = textRouting.GetVisualDescendants().OfType<TextBox>().Single(t => t.AcceptsReturn);
            editedText.Text = "domain:google.com\nsuffix:openai.com\nip:192.168.3.0/24\nprocessName:Codex.exe";
            Pump(40);
            textRouting.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Visual"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(80);
            Check(textRouting.GetVisualDescendants().OfType<Button>().Count(b => Equals(b.Content, "…")) == 4,
                "Applying a mixed group list creates one visual rule per type");
            textRouting.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Save"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(100);
            var textSaved = textTask.GetAwaiter().GetResult();
            Check(textSaved?.Routing is { Groups.Count: 1 } textSavedPlan &&
                textSavedPlan.Groups[0].Rules.Count == 4 &&
                textSavedPlan.Groups[0].Rules[0] is { Kind: "domain", Values: "google.com", Priority: 10 } &&
                textSavedPlan.Groups[0].Rules[1].Kind == "domain_suffix" &&
                textSavedPlan.Groups[0].Rules[2].Kind == "ip_cidr" &&
                textSavedPlan.Groups[0].Rules[3] is { Kind: "process_name", Values: "Codex.exe" } &&
                textSavedPlan.Groups[0].Rules.All(r => r.Enabled && r.Target == VpnRoutingPlan.NodeTarget("node")),
                "Saving after visual conversion keeps separate typed rules and the chosen default exit");

            var connectionsTab = window.FindControl<TabItem>("ConnectionsTab")!;
            var connectionsList = window.FindControl<ListBox>("ConnectionsList")!;
            Check(Equals(connectionsTab.Header, "Connections") && vm.ConnectionsMonitor.Rows.Count == 0 &&
                vm.ConnectionsMonitor.CountText.StartsWith("0 active"),
                "Connections tab starts empty and uses the existing traffic snapshot, not a second poller");
            var monitor = (ActiveConnectionMonitor)typeof(MainViewModel)
                .GetProperty("ConnectionMonitor", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(vm)!;
            var started = DateTimeOffset.UtcNow.AddMinutes(-1);
            string tag = SingBoxConfigBuilder.GetNodeTag("node", "conn");
            var flow = new SingBoxActiveConnection("flow-1", "tcp", "gui.test", "192.0.2.8", "443", "127.0.0.1", "41000",
                "gui.exe", @"C:\Apps\gui.exe", [tag], "final", "", started, 10, 20);
            monitor.ApplySuccess("test", "Test", started, [flow], new Dictionary<string, string> { [tag] = "Synthetic" }, 1, started);
            var projectConnections = typeof(MainViewModel).GetMethod("ProjectConnections", BindingFlags.NonPublic | BindingFlags.Instance)!;
            projectConnections.Invoke(vm, [false]);
            Check(vm.ConnectionsMonitor.Rows.Count == 0, "Hidden Connections tab does not rebuild the table");
            tabs.SelectedItem = connectionsTab;
            Pump(50);
            Check(vm.ConnectionsMonitor.TabVisible && vm.ConnectionsMonitor.Rows.Count == 1 &&
                vm.ConnectionsMonitor.Rows[0].Domain == "gui.test" && vm.ConnectionsMonitor.Rows[0].ExitNode == "Synthetic" &&
                connectionsList.ItemCount == 1,
                "Opening Connections projects the latest sampled rows and mapped node names");
            connectionsList.SelectedIndex = 0;
            Pump(20);
            Check(vm.ConnectionsMonitor.SelectedConnection?.Key.ConnectionId == "flow-1" &&
                vm.ConnectionsMonitor.DetailsText.Contains("gui.exe") && vm.ConnectionsMonitor.DetailsText.Contains("flow-1"),
                "Selected connection shows identifier, process path and other Clash fields");
            vm.ConnectionsMonitor.Live = false;
            var later = flow with { Upload = 50, Download = 80 };
            monitor.ApplySuccess("test", "Test", started, [later], new Dictionary<string, string> { [tag] = "Synthetic" }, 3, started.AddSeconds(2));
            projectConnections.Invoke(vm, [false]);
            Check(vm.ConnectionsMonitor.Rows[0].TrafficText.Contains("10 B") && connectionsList.SelectedIndex == 0,
                "Pause keeps the visible row, counters and selection");
            vm.ConnectionsMonitor.Live = true;
            Pump(20);
            Check(vm.ConnectionsMonitor.Rows[0].TrafficText.Contains("50 B") && vm.ConnectionsMonitor.SelectedConnection?.Key.ConnectionId == "flow-1",
                "Resume updates counters in place and keeps the selected connection");
            window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Copy") && b.IsVisible)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(80);
            Check(window.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult()?.Contains("ID: flow-1") == true,
                "Copy writes the selected connection details");
            tabs.SelectedItem = window.FindControl<TabItem>("LogTab");
            Pump(20);

            void WaitFor(Func<bool> done,string name)
            {
                var timer=System.Diagnostics.Stopwatch.StartNew();
                while (!done() && timer.ElapsedMilliseconds < 5000) Pump(20);
                Check(done(),name);
            }
            var hide = typeof(MainWindow).GetMethod("HideToTray", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var restore = typeof(MainWindow).GetMethod("RestoreFromTray", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var hidden = typeof(MainWindow).GetProperty("HiddenToTray", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var shuttingDown = typeof(MainViewModel).GetProperty("IsShuttingDown", BindingFlags.NonPublic | BindingFlags.Instance)!;
            string? selectedProfileId = vm.SelectedTreeItem?.Profile.Id;
            hide.Invoke(window, null);
            Pump(50);
            Check(!window.IsVisible && hidden.GetValue(window) is true && shuttingDown.GetValue(vm) is false,
                "Hiding to tray keeps the same main window and does not shut down sessions");
            restore.Invoke(window, null);
            Pump(50);
            Check(window.IsVisible && window.ShowInTaskbar && hidden.GetValue(window) is false &&
                ReferenceEquals(window.DataContext, vm) && vm.SelectedTreeItem?.Profile.Id == selectedProfileId,
                "Restoring from tray reuses the main window and keeps the selected profile");
            window.Close();
            Pump(80);
            Check(!window.IsVisible && hidden.GetValue(window) is true && shuttingDown.GetValue(vm) is false,
                "Closing the main window hides it to the tray instead of exiting");
            restore.Invoke(window, null);
            Pump(50);
            Check(window.IsVisible, "The hidden window can be restored after Close");

            // Reproduce the release regression with the same startup handler used by App.
            var requestExit = typeof(MainWindow).GetMethod("RequestExit", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var startupWindow = new MainWindow();
            configureStartup.Invoke(startupWindow, [true, true, false]);
            startupWindow.Show();
            WaitFor(() => hidden.GetValue(startupWindow) is true && !startupWindow.IsVisible,
                "Start minimized hides only the initial window");
            restore.Invoke(startupWindow, null);
            Pump(100);
            Check(startupWindow.IsVisible && startupWindow.ShowInTaskbar && hidden.GetValue(startupWindow) is false,
                "One restore after start minimized stays visible");
            hide.Invoke(startupWindow, null);
            startupWindow.WindowState = WindowState.Minimized;
            restore.Invoke(startupWindow, null);
            Pump(100);
            Check(startupWindow.IsVisible && startupWindow.ShowInTaskbar && startupWindow.WindowState != WindowState.Minimized &&
                hidden.GetValue(startupWindow) is false, "Restoring a hidden minimized window normalizes its state without re-hiding");
            requestExit.Invoke(startupWindow, null);
            WaitFor(() => !startupWindow.IsVisible, "Explicit exit closes the restored startup window");

            var noTrayWindow = new MainWindow();
            configureStartup.Invoke(noTrayWindow, [false, true, false]);
            noTrayWindow.Show();
            Pump(100);
            hide.Invoke(noTrayWindow, null);
            Pump(50);
            Check(noTrayWindow.IsVisible && noTrayWindow.ShowInTaskbar && hidden.GetValue(noTrayWindow) is false,
                "Unavailable tray cannot hide the application, even with start minimized");
            noTrayWindow.WindowState = WindowState.Minimized;
            Pump(50);
            Check(hidden.GetValue(noTrayWindow) is false && noTrayWindow.ShowInTaskbar,
                "Minimizing without a tray retains the taskbar entry");
            restore.Invoke(noTrayWindow, null);
            Pump(50);
            requestExit.Invoke(noTrayWindow, null);
            WaitFor(() => !noTrayWindow.IsVisible, "Without a tray explicit exit remains available");

            var engineSetup = new EngineSetupWindow(true, () => false);
            var activeEngineSetup = typeof(MainWindow).GetField("_engineSetup", BindingFlags.NonPublic | BindingFlags.Instance)!;
            activeEngineSetup.SetValue(window, engineSetup);
            var engineDialogTask = engineSetup.ShowDialog<string?>(window);
            Pump(80);
            hide.Invoke(window, null);
            restore.Invoke(window, null);
            Pump(80);
            Check(engineSetup.IsVisible && window.IsVisible && hidden.GetValue(window) is false,
                "Tray hide/restore does not hide the owner of the initial engine setup dialog");
            engineSetup.Close();
            WaitFor(() => engineDialogTask.IsCompleted, "Initial engine setup dialog can be dismissed");
            activeEngineSetup.SetValue(window, null);

            var settingsWindow = new SettingsWindow(vm);
            settingsWindow.Show(window);
            Pump(80);
            Check(settingsWindow.GetVisualDescendants().OfType<CheckBox>().Any(c => Equals(c.Content, "Minimize to tray")) &&
                settingsWindow.GetVisualDescendants().OfType<CheckBox>().Any(c => Equals(c.Content, "Close to tray")) &&
                settingsWindow.GetVisualDescendants().OfType<CheckBox>().Any(c => Equals(c.Content, "Start minimized")) &&
                settingsWindow.GetVisualDescendants().OfType<CheckBox>().Any(c => Equals(c.Content, "Start with Windows")),
                "Settings General contains the System Tray options");
            Check(settingsWindow.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Language") &&
                settingsWindow.GetVisualDescendants().OfType<ComboBox>().Any(c => c.ItemsSource is System.Collections.IEnumerable items &&
                    items.Cast<object>().Any(i => i.ToString() == "English") &&
                    items.Cast<object>().Any(i => i.ToString() == "Русский")),
                "Settings General contains the Language selector with native language names");
            var settingsTabs = settingsWindow.GetVisualDescendants().OfType<TabControl>().Single();
            settingsTabs.SelectedItem = settingsTabs.Items.OfType<TabItem>().Single(t => Equals(t.Header, "DNS"));
            Pump(80);
            var dnsVm = (SettingsWindowViewModel)settingsWindow.DataContext!;
            Check(settingsWindow.GetVisualDescendants().OfType<CheckBox>().Any(c => Equals(c.Content, "Use DNS of current network")) &&
                settingsWindow.GetVisualDescendants().OfType<CheckBox>().Any(c => Equals(c.Content, "Monitor network DNS changes")),
                "Separate DNS tab contains automatic bootstrap and monitoring switches");
            Check(dnsVm.ManualBootstrapDns && dnsVm.ManualPrimaryDns, "Legacy manual DNS remains editable");
            dnsVm.BootstrapAutomatic = true;
            dnsVm.SelectedPrimaryDns = dnsVm.PrimaryDnsOptions.Single(x => x.Id == PrimaryDnsMode.System);
            Check(!dnsVm.ManualBootstrapDns && !dnsVm.ManualPrimaryDns, "Automatic sources disable the corresponding manual fields");
            settingsWindow.Close();

            TunnelTree.App.Localization.LocalizationService.Apply("ru");
            Pump(80);
            Check(window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Топология") &&
                window.GetVisualDescendants().OfType<Button>().Any(b => Equals(b.Content, "Подключить")),
                "Switching the UI language updates the open main window without restart");
            TunnelTree.App.Localization.LocalizationService.Apply("en");
            Pump(80);
            Check(window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Topology"),
                "Switching back to English restores the main window labels");

            // A real loopback-only process, if the pinned Windows test engine is installed.
            // No TUN, system proxy or external network traffic is started.
            var testEngine = Environment.GetEnvironmentVariable("TUNNELTREE_TEST_ENGINE");
            if (string.IsNullOrEmpty(testEngine))
            {
                for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
                {
                    var candidate = Path.Combine(dir.FullName, "artifacts", "sing-box", "sing-box-1.15.0-beta.4-windows-amd64", "sing-box.exe");
                    if (File.Exists(candidate)) { testEngine = candidate; break; }
                }
            }
            if (!string.IsNullOrEmpty(testEngine) && File.Exists(testEngine))
            {
                var oldSettings = vm.Settings;
                ApplicationSettings WithLog(string level)
                {
                    var b = oldSettings.BaseSettings;
                    return new ApplicationSettings(oldSettings.StorageDirectory, "en", oldSettings.Theme, testEngine,
                        new SingBoxBaseSettings(new LoggingSettings(true, level, true), b.LocalProxy, b.SystemProxy,
                            b.Tun, b.Log, b.Dns, b.Inbounds, b.Outbounds, b.Route, b.Experimental), tray: oldSettings.Tray);
                }
                var baseline = WithLog("info");
                var modified = WithLog("debug");
                void WaitSession(Func<bool> done, string name)
                {
                    var timer = System.Diagnostics.Stopwatch.StartNew();
                    while (!done() && timer.Elapsed < TimeSpan.FromSeconds(20)) Pump(30);
                    Check(done(), name + " (" + vm.ProcessStateText + ")");
                }
                Check(vm.ApplySettings(baseline, out _), "Prepare isolated loopback engine settings");
                vm.SelectedTreeItem = vm.Profiles.Single(item => item.Profile.Id == q.Id);
                vm.SelectedMode = SingBoxRuntimeMode.Proxy;
                try
                {
                    vm.ConnectCommand.Execute(null);
                    WaitSession(() => vm.HasRunningConfiguration && vm.ProcessStateText.StartsWith("Running"), "Loopback test session starts");
                    var actual = vm.RunningConfigPreview;
                    var address = vm.ProxyAddress;
                    Check(vm.CanChangeSettings && vm.ApplySettings(modified, out _), "Settings save while loopback session is running");
                    Check(vm.HasPendingChanges && vm.RunningConfigPreview == actual && vm.ProxyAddress == address &&
                        vm.GeneratedConfigPreview.Contains("debug") && vm.ReconnectCommand.CanExecute(null),
                        "Pending changes preserve the actual session JSON and port until reconnect");
                    Check(vm.ApplySettings(baseline, out _) && !vm.HasPendingChanges, "Reverting settings clears pending changes");
                    Check(vm.ApplySettings(modified, out _) && vm.HasPendingChanges, "Changes can be staged again");
                    vm.ReconnectCommand.Execute(null);
                    WaitSession(() => vm.HasRunningConfiguration && !vm.HasPendingChanges &&
                        vm.ProcessStateText.StartsWith("Running") && vm.RunningConfigPreview.Contains("debug"),
                        "Explicit reconnect launches the saved configuration after preflight");
                }
                finally
                {
                    if (vm.DisconnectCommand.CanExecute(null)) vm.DisconnectCommand.Execute(null);
                    WaitSession(() => !vm.HasRunningConfiguration, "Loopback test session stops");
                    vm.ApplySettings(oldSettings, out _);
                }
            }
            else Console.WriteLine("SKIP: live-edit loopback integration (pinned engine missing)");

            var stop=vm.StopOwnedProcessesAsync();while(!stop.IsCompleted)Pump(10);stop.GetAwaiter().GetResult();
            Check(shuttingDown.GetValue(vm) is true, "Explicit shutdown stops owned sessions");
        }
        finally
        {
            ApplicationJournal.Current.DisposeAsync().AsTask().GetAwaiter().GetResult();
            Directory.Delete(folder, recursive: true);
        }
    }
}
