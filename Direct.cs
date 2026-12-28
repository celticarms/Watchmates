using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Buffers.Binary;

namespace Watchmates;

static class Invite
{
    public static Settings Create(IPAddress address,int port=47381)
    {
        using var rsa=RSA.Create(2048);
        var request=new CertificateRequest("CN=Watchmates",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        using var cert=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5),DateTimeOffset.UtcNow.AddDays(2));
        var key=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        return new(true,address,Convert.ToBase64String(cert.Export(X509ContentType.Pfx,key)),key,port);
    }

    public static string Pack(IPAddress address,int port,byte[] pin,string key)
    {
        Span<byte> bytes=stackalloc byte[70];
        address.GetAddressBytes().CopyTo(bytes);
        BinaryPrimitives.WriteUInt16BigEndian(bytes[4..],checked((ushort)port));
        pin.CopyTo(bytes[6..]);
        Convert.FromHexString(key).CopyTo(bytes[38..]);
        return "WM4-"+Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_');
    }

    public static Settings Parse(string value)
    {
        var code=value.Trim();
        if(code.Length!=98 || !code.StartsWith("WM4-",StringComparison.Ordinal)) throw new FormatException();
        var bytes=Convert.FromBase64String(code[4..].Replace('-','+').Replace('_','/')+"==");
        if(bytes.Length!=70 || bytes[0] is 0 or >=224 || (bytes[0]==169 && bytes[1]==254)) throw new FormatException();
        var ip=new IPAddress(bytes.AsSpan(0,4));
        var port=BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(4));
        if(port<1024) throw new FormatException();
        var result=new Settings(false,ip,Convert.ToHexString(bytes,6,32),Convert.ToHexString(bytes,38,32),port);
        if(Pack(ip,port,bytes[6..38],result.Key)!=code) throw new FormatException();
        return result;
    }

    public static (IPAddress Local,IPAddress? Router) Network()
    {
        var paths=new List<(IPAddress Local,IPAddress? Router)>();
        foreach(var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if(nic.OperationalStatus!=OperationalStatus.Up || nic.NetworkInterfaceType is not
                (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet)) continue;
            var props=nic.GetIPProperties();
            var gw=props.GatewayAddresses.Select(g=>g.Address).FirstOrDefault(a=>a.AddressFamily==AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
            if(gw==null) continue;
            foreach(var addr in props.UnicastAddresses.Where(a=>a.Address.AddressFamily==AddressFamily.InterNetwork))
                paths.Add((addr.Address,gw));
        }
        if(paths.Count==0) throw new IOException("No IPv4 network with a gateway.");
        // UDP Connect chooses a route locally without transmitting any payload.
        try
        {
            using var route=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
            route.Connect(IPAddress.Parse("192.0.2.1"),9);
            var local=((IPEndPoint)route.LocalEndPoint!).Address;
            foreach(var path in paths) if(path.Local.Equals(local)) return path;
        }
        catch(SocketException) {}
        return paths[0];
    }
}

partial class Link
{
    public volatile string LanCode="",InternetCode="",Status="Connecting...";
    public bool Connected=>Volatile.Read(ref connected)>0;
    public int Count=>(cfg.Dedicated ? 0 : 1)+Volatile.Read(ref connected);
    int connected,started;
    IPAddress? router;
    byte[]? fingerprint;
    public string Address=>cfg.Address.ToString();
    public string ManualCode(IPAddress ip)=>Invite.Pack(ip,cfg.Port,fingerprint!,cfg.Key);
    public static Link Start(Settings settings,IPAddress? gateway,Action<string> logger,bool persistent=false)
    {
        var l=new Link(settings,logger){Persistent=persistent,router=gateway};
        l.Begin();
        return l;
    }
    void Begin()
    {
        if(Interlocked.Exchange(ref started,1)==0) _=Task.Run(Run);
    }
    Task? mapping;
    void OnExit(object? sender,EventArgs e)
    {
        Close();
        try { mapping?.Wait(TimeSpan.FromSeconds(2)); } catch(AggregateException) {}
    }
    async Task Map(CancellationToken ct)
    {
        if(router==null) {Status="Automatic mapping off";return;}
        Status="Requesting temporary UPnP mapping...";
        try
        {
            using var device=await Gateway.Find(cfg.Address,router,cfg.Port,ct);
            await device.Maintain(ip=>{
                InternetCode=ManualCode(ip);
                Status="UPnP active on TCP "+cfg.Port;
            },ct);
        }
        catch(Exception e) when(!ct.IsCancellationRequested)
        {
            InternetCode="";
            Status=e is Gateway.Problem ? e.Message : "UPnP unavailable. LAN or manual forwarding.";
            notices.Enqueue("UPnP: "+e.Message);
        }
        catch(Exception) when(ct.IsCancellationRequested) {}
    }
}



