using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Watchmates;

sealed class Gateway(HttpClient http,Uri control,string service,IPAddress local,int port) : IDisposable
{
    public sealed class Problem(string message):IOException(message);
    sealed class Fault(string code):IOException("UPnP fault "+code){public string Code=>code;}
    const int Lease=600;
    readonly string tag="Watchmates-"+Guid.NewGuid().ToString("N")[..8];
    public void Dispose()=>http.Dispose();
    static bool AtRouter(Uri uri,IPAddress router)=>uri.Scheme=="http" && uri.UserInfo=="" &&
        IPAddress.TryParse(uri.Host,out var ip) && ip.Equals(router);
    static XElement Xml(string xml)
    {
        using var reader=XmlReader.Create(new StringReader(xml),new XmlReaderSettings {
            DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=262144 });
        return XElement.Load(reader);
    }
    static string Field(XElement root,string key)=>root.Descendants().FirstOrDefault(x=>x.Name.LocalName==key)?.Value.Trim()??"";
    public static async Task<Gateway> Describe(HttpClient client,Uri location,IPAddress router,IPAddress local,int port,CancellationToken ct)
    {
        if(!AtRouter(location,router)) throw new IOException("Unexpected device address.");
        var doc=Xml(await client.GetStringAsync(location,ct));
        var root=Uri.TryCreate(Field(doc,"URLBase"),UriKind.Absolute,out var baseUri)?baseUri:location;
        foreach(var item in doc.Descendants().Where(x=>x.Name.LocalName=="service"))
        {
            var type=Field(item,"serviceType");
            if(type is not ("urn:schemas-upnp-org:service:WANIPConnection:1" or
                "urn:schemas-upnp-org:service:WANIPConnection:2" or "urn:schemas-upnp-org:service:WANPPPConnection:1")) continue;
            if(Uri.TryCreate(root,Field(item,"controlURL"),out var url) && AtRouter(url,router))
                return new(client,url,type,local,port);
        }
        throw new IOException("No gateway service.");
    }
    public static async Task<Gateway> Find(IPAddress local,IPAddress router,int port,CancellationToken ct)
    {
        using var udp=new UdpClient(new IPEndPoint(local,0));
        udp.Ttl=2;
        udp.Client.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastInterface,local.GetAddressBytes());
        var address=new IPEndPoint(IPAddress.Parse("239.255.255.250"),1900);
        var msg=Encoding.ASCII.GetBytes("M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: urn:schemas-upnp-org:device:InternetGatewayDevice:1\r\n\r\n");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(6));
        for(int attempt=0;attempt<2;attempt++) await udp.SendAsync(msg,address,deadline.Token);
        while(true)
        {
            var reply=await udp.ReceiveAsync(deadline.Token);
            if(!reply.RemoteEndPoint.Address.Equals(router))continue;
            var line=Encoding.ASCII.GetString(reply.Buffer).Split('\n').FirstOrDefault(l=>l.StartsWith("LOCATION:",StringComparison.OrdinalIgnoreCase));
            if(line==null || !Uri.TryCreate(line[9..].Trim(),UriKind.Absolute,out var uri) || !AtRouter(uri,router))continue;
            var http=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){
                Timeout=TimeSpan.FromSeconds(3),MaxResponseContentBufferSize=262144};
            try{return await Describe(http,uri,router,local,port,deadline.Token);}
            catch{http.Dispose();throw;}
        }
    }
    async Task<XElement> Call(string action,CancellationToken ct,params XElement[] args)
    {
        XNamespace soap="http://schemas.xmlsoap.org/soap/envelope/";
        XNamespace ns=service;
        var body=new XElement(soap+"Envelope",new XAttribute(XNamespace.Xmlns+"s",soap),
            new XAttribute(soap+"encodingStyle","http://schemas.xmlsoap.org/soap/encoding/"),
            new XElement(soap+"Body",new XElement(ns+action,new XAttribute(XNamespace.Xmlns+"u",ns),args)));
        using var request=new HttpRequestMessage(HttpMethod.Post,control);
        request.Headers.Add("SOAPACTION",$"\"{service}#{action}\"");
        request.Content=new StringContent(body.ToString(SaveOptions.DisableFormatting),Encoding.UTF8,"text/xml");
        using var result=await http.SendAsync(request,ct);
        var xml=Xml(await result.Content.ReadAsStringAsync(ct));
        var error=Field(xml,"errorCode");
        if(error.Length>0)throw new Fault(error);
        result.EnsureSuccessStatusCode();
        return xml;
    }
    XElement[] Key()=>[new("NewRemoteHost",""),new("NewExternalPort",port),new("NewProtocol","TCP")];
    async Task<XElement?> Existing(CancellationToken ct)
    {
        try{return await Call("GetSpecificPortMappingEntry",ct,Key());}
        catch(Fault e) when(e.Code=="714"){return null;}
    }
    bool Ours(XElement entry)=>Field(entry,"NewInternalClient")==local.ToString() &&
        Field(entry,"NewInternalPort")==port.ToString() && Field(entry,"NewPortMappingDescription")==tag;
    public static bool Public(IPAddress ip)
    {
        var a=ip.GetAddressBytes();
        return a.Length==4 && a[0] is not (0 or 10 or 127 or >=224)
            && !(a[0]==100 && a[1] is >=64 and <=127) && !(a[0]==169 && a[1]==254)
            && !(a[0]==172 && a[1] is >=16 and <=31) && !(a[0]==192 && a[1]==168)
            && !(a[0]==198 && a[1] is 18 or 19);
    }
    public async Task Maintain(Action<IPAddress> publish,CancellationToken ct,TimeSpan? refresh=null)
    {
        bool attempted=false;
        try
        {
            while(true)
            {
                var ip=IPAddress.Parse(Field(await Call("GetExternalIPAddress",ct),"NewExternalIPAddress"));
                if(!Public(ip)) throw new Problem("Upstream NAT detected. LAN only.");
                var current=await Existing(ct);
                if(current!=null && !Ours(current)) throw new Problem("TCP port in use. Existing rule preserved.");
                attempted=true;
                await Call("AddPortMapping",ct,[..Key(),new("NewInternalPort",port),
                    new("NewInternalClient",local),new("NewEnabled",1),
                    new("NewPortMappingDescription",tag),new("NewLeaseDuration",Lease)]);
                var check=await Existing(ct);
                if(check==null || !Ours(check) || !int.TryParse(Field(check,"NewLeaseDuration"),out int duration) ||
                   duration<=0 || Field(check,"NewEnabled") is not ("1" or "true"))
                    throw new Problem("Router did not confirm a temporary mapping.");
                publish(ip);
                await Task.Delay(refresh??TimeSpan.FromSeconds(Math.Min(Lease,duration)/2.0),ct);
            }
        }
        finally
        {
            if(attempted)
            {
                using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(5));
                if(await Existing(cleanup.Token) is {} entry && Ours(entry))
                    await Call("DeletePortMapping",cleanup.Token,Key());
            }
        }
    }
}
