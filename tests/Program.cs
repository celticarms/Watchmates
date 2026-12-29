using Watchmates;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Net;
using System.Net.Sockets;

SaveExtrasTest.Run();
var gate=new JoinWindow();
if(gate.Ready(0,false,100,100) || gate.Ready(400,true,100,100) || gate.Ready(600,true,100,100) ||
   gate.Ready(800,true,200,100) || gate.Ready(1000,true,200,100) || gate.Ready(1150,false,200,100) ||
   gate.Ready(1200,true,200,100) || gate.Ready(1350,true,200,100) || gate.Ready(1700,true,200,100) ||
   gate.Ready(1900,true,200,100) || !gate.Ready(2050,true,200,100) || gate.Waiting ||
   gate.Ready(2100,true,0,0))throw new Exception("Unsafe join window transition");
Console.WriteLine("PASS focus, resize, stalled frames and minimized startup");
FrameTest.Run();
if(args.Contains("--dedicated")) { await DedicatedTest.Run(); await DedicatedTest.Run(true); return; }
if(args.Contains("--relay")) { await LobbyTest.Run(); return; }
await RouterTest.Run();
if(args.Contains("--router"))return;
var ips=Enumerable.Range(1,9).Select(n=>IPAddress.Parse($"127.0.0.{n}")).ToArray();
using var probe=new TcpListener(ips[0],0);
probe.Start();
int port=((IPEndPoint)probe.LocalEndpoint).Port;
probe.Stop();
var cfg=Invite.Create(IPAddress.Loopback,port);
using var actual=cfg.LoadCertificate();
var code=Invite.Pack(cfg.Address,port,actual.GetCertHash(HashAlgorithmName.SHA256),cfg.Key);
var guest=Invite.Parse(code);
if(!guest.Address.Equals(cfg.Address) || guest.Port!=port || guest.Key!=cfg.Key || guest.Identity!=actual.GetCertHashString(HashAlgorithmName.SHA256))
    throw new Exception("Invite mismatch");
foreach(var invalid in new[]{"","WM4-","WM4-"+new string('A',94),code[..^1]})
{
    try{Invite.Parse(invalid);throw new Exception("Accepted bad code");}catch(FormatException){}
}
Console.WriteLine("PASS direct invite roundtrip and malformed codes");
var links=ips.Select((ip,i)=>new Link(i==0?cfg:guest,
    s=>Console.WriteLine($"{i} {s}"))).ToArray();
var states=ips.Select(_=>new[]{1,2,3}).ToArray();
var seen=ips.Select(_=>new List<Order>()).ToArray();
void Tick(int i) => links[i].Tick("crew",()=>states[i].ToArray(),(k,v)=>states[i][k]=v,
    o=>{seen[i].Add(o);return true;});
void Pump(int count=60)
{
    for(int n=0;n<count;n++)
    {
        for(int i=0;i<8;i++) Tick(i);
        Thread.Sleep(8);
    }
}
void Require(bool ok,string what)
{
    if(!ok) throw new Exception(what);
    Console.WriteLine("PASS "+what);
}
try
{
    var menuHost=Link.Start(cfg,null,Console.WriteLine);
    var menuGuest=Link.Start(guest,null,Console.WriteLine);
    try {
        for(int i=0;i<300 && !menuGuest.Connected;i++)await Task.Delay(20);
        Require(menuHost.Count==2 && menuGuest.Connected && menuHost.LanCode==code,"menu connection before save load");
        menuGuest.Close();
        for(int i=0;i<150 && menuHost.Count!=1;i++) await Task.Delay(20);
        Require(menuHost.Count==1,"menu disconnect frees seat");
    }finally{menuHost.Close();menuGuest.Close();}
    await Task.Delay(300);
    Tick(0);
    foreach(var bad in new[]{guest with {Key=new string('0',64)},guest with {Identity=new string('0',64)}})
    {
        var probeLink=new Link(bad,_=>{});
        bool rejected=false;
        try {
            for(int n=0;n<400;n++) {
                Tick(0);
                probeLink.Tick("crew",()=>[1,2,3],(_,_)=>{},_=>true);
                Thread.Sleep(10);
            }
        } catch(IOException){rejected=true;} finally {probeLink.Close();}
        Require(rejected && links[0].Players==1,"bad credential rejected");
    }
    Pump(160);
    Require(links[0].Players==8 && links[1..8].All(l=>l.Players==2),"host plus seven guests");
    Tick(8);
    Pump();
    bool refused=false;
    try { Tick(8); } catch(IOException){refused=true;}
    Require(refused && links[0].Players==8,"ninth player rejected");
    states[0][0]=2;states[3][1]=4;states[7][2]=5;
    Pump();
    Require(states[..8].All(s=>s.SequenceEqual(new[]{2,4,5})),"simultaneous edits");
    states[0][1]=1;states[5][1]=3;
    Pump();
    Require(states[..8].All(s=>s[1]==1),"host conflict resolution");
    var orders=new[]{new Order("move",7,1,2),new Order("build",0,4,5,0,"Test"),new Order("bridge",Mode:1)};
    for(int i=0;i<3;i++)links[i].Submit(orders[i]);
    Pump();
    Require(Enumerable.Range(0,8).All(i=>seen[i].Count==(i<3?2:3) &&
        orders.Where((_,j)=>j!=i).All(o=>seen[i].Contains(o))),"orders relayed once without echo");
    bool mismatch=false;
    try { links[5].Tick("different",()=>[],(_,_)=>{},_=>true); } catch(InvalidOperationException){mismatch=true;}
    Require(mismatch,"changed roster stops sync");
}
finally {foreach(var l in links)l.Close();}





