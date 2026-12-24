using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TunnelTree.Core;

namespace TunnelTree.Schema.Tests;

internal static class R023Tests
{
    internal static void Run(Action<bool,string> check)
    {
        string Key(byte n) => Convert.ToBase64String(Enumerable.Repeat(n,32).ToArray());
        VpnConnection Wg(string id, byte index) => new(id, id, "endpoints", new JsonObject
        {
            ["type"]="wireguard", ["private_key"]=Key(index), ["address"]=new JsonArray($"10.11.{index}.2/32"),
            ["peers"]=new JsonArray(new JsonObject { ["public_key"]=Key((byte)(index+10)), ["allowed_ips"]=new JsonArray("0.0.0.0/0"),
                ["address"]="198.51.100."+index, ["port"]=51820 })
        });
        var connections = new[] { Wg("office",1), Wg("servers",2), Wg("ams",3), Wg("sg",4) };
        var catalog = connections.ToDictionary(c=>c.Id);
        var roots = new[] { new VpnNode("lan2","office"), new VpnNode("lan3","servers"), new VpnNode("ams-node","ams",new[]{new VpnNode("sg-node","sg")}) };
        var plan = new VpnRoutingPlan(VpnRoutingPlan.Direct, new[]
        {
            new VpnRouteGroup("Internet",20,true,new[]
            {
                new VpnRouteRule("domain_suffix","chatgpt.com\nopenai.com",VpnRoutingPlan.NodeTarget("sg-node"),20),
                new VpnRouteRule("process_name","Cursor.exe",VpnRoutingPlan.NodeTarget("sg-node"),10),
                new VpnRouteRule("domain","disabled.example",VpnRoutingPlan.NodeTarget("ams-node"),0,false)
            }),
            new VpnRouteGroup("Local networks",10,true,new[]
            {
                new VpnRouteRule("ip_cidr","192.168.3.0/24",VpnRoutingPlan.NodeTarget("lan3"),30),
                new VpnRouteRule("ip_cidr","192.168.2.0/24",VpnRoutingPlan.NodeTarget("lan2"),20),
                new VpnRouteRule("ip_cidr","192.168.1.0/24",VpnRoutingPlan.Direct,10)
            }),
            new VpnRouteGroup("Disabled",0,false,new[]{new VpnRouteRule("domain","disabled-group.example",VpnRoutingPlan.NodeTarget("lan2"))})
        });
        var profile=new VpnProfile("p","Shared",roots,plan);
        string Tag(string n,string c)=>SingBoxConfigBuilder.GetNodeTag(n,c);
        var settings = new SingBoxBaseSettings();
        var config = SingBoxRuntimePolicy.BuildRuntime(profile,catalog,settings,2080,SingBoxRuntimeMode.Tun);
        var route=config["route"]!.AsObject();
        var rules=route["rules"]!.AsArray();
        check(config["endpoints"]!.AsArray().Count==4 && config["inbounds"]!.AsArray().Count==2,"Four WireGuard nodes (three branches) share one TUN and one loopback inbound");
        check(config["endpoints"]!.AsArray().Any(n=>n!["tag"]!.ToString()==Tag("sg-node","sg") && n["detour"]!.ToString()==Tag("ams-node","ams")),"Shared routing preserves cascade detour");
        check(route["final"]!.ToString()==VpnRoutingPlan.DirectTag && config["outbounds"]!.AsArray().Count==1 &&
            config["outbounds"]![0]!["type"]!.ToString()=="direct","Direct is explicitly selected; no implicit fallback");
        check(rules.Count==7 && rules[0]!["action"]!.ToString()=="hijack-dns" && rules[1]!["action"]!.ToString()=="sniff","DNS interception and sniff precede five enabled user rules");
        check(rules[2]!["ip_cidr"]![0]!.ToString()=="192.168.1.0/24" && rules[3]!["outbound"]!.ToString()==Tag("lan2","office") &&
            rules[4]!["outbound"]!.ToString()==Tag("lan3","servers") && rules[5]!["process_name"]![0]!.ToString()=="Cursor.exe" &&
            rules[6]!["domain_suffix"]!.AsArray().Count==2,"Group then rule priority controls generated order and multiple values");
        check(config["dns"]!["reverse_mapping"]!.GetValue<bool>() && config["dns"]!["servers"]![1]!["detour"]!.ToString()==VpnRoutingPlan.DirectTag,
            "Domain rules enable DNS reverse mapping; DNS follows explicit final target");
        var proxy=SingBoxRuntimePolicy.BuildRuntime(profile,catalog,settings,2080,SingBoxRuntimeMode.Proxy);
        check(proxy["route"]!["rules"]!.AsArray().Count==5 && proxy["dns"] is null && proxy["inbounds"]!.AsArray().Count==1,"Same explicit routes available in isolated proxy runtime");

        var json=VpnProfileSerializer.Write(profile);
        var read=VpnProfileSerializer.TryRead(json);
        check(read.Succeeded && read.Profile!.Routing!.OrderedRules().Select(r=>r.Values).SequenceEqual(plan.OrderedRules().Select(r=>r.Values)) &&
            JsonNode.DeepEquals(json,VpnProfileSerializer.Write(read.Profile)),"Profile round-trip preserves priorities, flags and targets");
        var stored=new TunnelTreeConfiguration(TunnelTreeConfiguration.FormatVersion,connections,new[]{profile});
        var readConfig=TunnelTreeConfigurationSerializer.TryRead(stored.WriteJson());
        check(readConfig.Succeeded && JsonNode.DeepEquals(stored.WriteJson(),readConfig.Configuration!.WriteJson()),"Portable store round-trip preserves routing plan");
        var corrupt=stored.WriteJson();
        corrupt["profiles"]![0]!["routing"]!["groups"]![0]!["rules"]![0]!["target"]="node:missing";
        check(!TunnelTreeConfigurationSerializer.TryRead(corrupt).Succeeded,"Broken target rejected when reading store");
        corrupt=stored.WriteJson();
        corrupt["profiles"]![0]!["routing"]=new JsonObject();
        check(!TunnelTreeConfigurationSerializer.TryRead(corrupt).Succeeded,"Damaged routing plan does not silently revert to legacy");
        check(new VpnProfile("p","Shared",roots.Skip(1).ToArray(),plan).Validate().Any(e=>e.Code=="InvalidRouting"),
            "Deleting a referenced node cannot silently reroute traffic");
        check(Rejected(()=>SingBoxRuntimePolicy.BuildRuntime(new VpnProfile("old","Legacy",roots),catalog,settings,2080,SingBoxRuntimeMode.Tun)),
            "Legacy multi-leaf config still requires explicit routing");
        var single=new VpnProfile("legacy","Legacy",new[]{roots[0]});
        check(VpnProfileSerializer.TryRead(VpnProfileSerializer.Write(single)).Profile?.Routing is null &&
            SingBoxRuntimePolicy.BuildRuntime(single,catalog,settings,2080,SingBoxRuntimeMode.Proxy)["route"]!["final"]!.ToString()==Tag("lan2","office"),
            "Legacy single-profile behavior unchanged");

        var parentPlan=new VpnRoutingPlan(VpnRoutingPlan.NodeTarget("ams-node"), Array.Empty<VpnRouteGroup>());
        var parent=SingBoxRuntimePolicy.BuildRuntime(new VpnProfile("p","Parent",roots,parentPlan),catalog,settings,2080,SingBoxRuntimeMode.Tun);
        check(parent["route"]!["final"]!.ToString()==Tag("ams-node","ams") && parent["outbounds"] is null,"Any node including a parent may be the default exit");
        var equal=new VpnRoutingPlan(VpnRoutingPlan.Direct,new[] {
            new VpnRouteGroup("First",10,true,new[]{ new VpnRouteRule("domain","first.example",VpnRoutingPlan.Direct,10),new VpnRouteRule("domain","second.example",VpnRoutingPlan.Direct,10)}),
            new VpnRouteGroup("Second",10,true,new[]{new VpnRouteRule("domain","third.example",VpnRoutingPlan.Direct,10)})});
        check(equal.OrderedRules().Select(r=>r.Values).SequenceEqual(new[]{"first.example","second.example","third.example"}),"Equal priorities use stable stored order");
        var invalid=new VpnRoutingPlan(VpnRoutingPlan.Direct,new[]{new VpnRouteGroup("Bad",0,true,new[]{new VpnRouteRule("ip_cidr","192.168.0.1/99",VpnRoutingPlan.Direct)})});
        check(new VpnProfile("p","Bad",roots,invalid).Validate().Count>0,"Invalid CIDR cannot be saved");
        var tampered=(JsonObject)config.DeepClone();
        tampered["route"]!["rules"]![2]!["outbound"]="missing";
        check(Rejected(()=>SingBoxRuntimePolicy.ValidateRuntimeConfig(tampered,SingBoxRuntimeMode.Tun)),"Unknown output tag rejected by runtime policy");
        tampered=(JsonObject)config.DeepClone();
        tampered["route"]!["rules"]!.AsArray().RemoveAt(0);
        check(Rejected(()=>SingBoxRuntimePolicy.ValidateRuntimeConfig(tampered,SingBoxRuntimeMode.Tun)),"Mandatory DNS interception cannot be removed");
        tampered=(JsonObject)config.DeepClone();
        tampered["route"]!["rules"]![3]!["action"]="reject";
        check(Rejected(()=>SingBoxRuntimePolicy.ValidateRuntimeConfig(tampered,SingBoxRuntimeMode.Tun)),"Unmanaged action rejected");

        string? engine=Environment.GetEnvironmentVariable("TUNNELTREE_TEST_ENGINE") ?? SingBoxProcessManagerTests.FindEnginePath();
        if (engine is null) { Console.WriteLine("SKIP: R023 engine validation (no sing-box)"); return; }
        string temp=Path.Combine(Path.GetTempPath(),"TunnelTree-tests",Guid.NewGuid().ToString("N"));
        try
        {
            using var manager=new SingBoxProcessManager(temp);
            var outcome=manager.CheckAsync(engine,config.ToJsonString(),mode:SingBoxRuntimeMode.Tun).GetAwaiter().GetResult();
            if(outcome.ExitCode!=0) Console.WriteLine(outcome.Error+" "+outcome.Output);
            check(outcome.ExitCode==0,"Real sing-box check accepts multi-branch WireGuard plus cascade and prioritized rules");
        }
        finally { if(Directory.Exists(temp))Directory.Delete(temp,true); }
    }

    private static bool Rejected(Action action)
    { try { action(); return false; } catch(InvalidOperationException) { return true; } }
}
