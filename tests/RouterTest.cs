using System.Net;
using System.Xml.Linq;
using Watchmates;

sealed class RouterTest:HttpMessageHandler
{
    string? tag;
    int adds,deletes;
    string external="8.8.8.8";
    static readonly IPAddress router=IPAddress.Parse("192.168.1.1");
    static readonly IPAddress local=IPAddress.Parse("192.168.1.5");
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage msg,CancellationToken ct)
    {
        if(msg.RequestUri!.Host!=router.ToString()) throw new Exception("Unexpected destination");
        if(msg.Method==HttpMethod.Get) return Reply("<service><serviceType>urn:schemas-upnp-org:service:WANIPConnection:1</serviceType><controlURL>/control</controlURL></service>");
        var xml=XElement.Parse(await msg.Content!.ReadAsStringAsync(ct));
        var call=xml.Elements().Single().Elements().Single();
        string Field(string key)=>call.Element(key)!.Value;
        if(call.Name.LocalName!="GetExternalIPAddress" && (Field("NewProtocol")!="TCP" || Field("NewExternalPort")!="47381"))throw new Exception("Wrong port");
        switch(call.Name.LocalName)
        {
            case "GetExternalIPAddress":return Reply($"<NewExternalIPAddress>{external}</NewExternalIPAddress>");
            case "GetSpecificPortMappingEntry":return tag==null?Reply("<errorCode>714</errorCode>",500):
                Reply($"<NewInternalClient>{local}</NewInternalClient><NewInternalPort>47381</NewInternalPort><NewEnabled>1</NewEnabled><NewLeaseDuration>600</NewLeaseDuration><NewPortMappingDescription>{tag}</NewPortMappingDescription>");
            case "AddPortMapping":
                if(Field("NewLeaseDuration")!="600" || Field("NewInternalClient")!=local.ToString())throw new Exception("Invalid lease");
                tag=Field("NewPortMappingDescription");adds++;return Reply("");
            case "DeletePortMapping":deletes++;tag=null;return Reply("");
            default:throw new Exception("Unexpected SOAP request");
        }
    }
    static HttpResponseMessage Reply(string body,int status=200)=>new((HttpStatusCode)status){Content=new StringContent("<root>"+body+"</root>")};
    public static async Task Run()
    {
        foreach(var scenario in new[]{"renew and release","existing rule","changed owner","carrier NAT"})
        {
            var fake=new RouterTest();
            if(scenario=="existing rule")fake.tag="Other";
            if(scenario=="carrier NAT")fake.external="100.64.1.1";
            using var client=new HttpClient(fake);
            using var gateway=await Gateway.Describe(client,new Uri("http://192.168.1.1/description"),router,local,47381,default);
            using var quit=new CancellationTokenSource(3000);
            int reports=0;
            try{
                await gateway.Maintain(ip=>{
                    if(ip.ToString()!=fake.external)throw new Exception("Wrong IP");
                    if(++reports==2){
                        if(scenario=="changed owner")fake.tag="Other";
                        quit.Cancel();
                    }
                },quit.Token,TimeSpan.FromMilliseconds(10));
            }
            catch(OperationCanceledException) when(quit.IsCancellationRequested){}
            catch(Gateway.Problem) when(scenario is "existing rule" or "carrier NAT"){}
            if(scenario is "existing rule" or "carrier NAT"){
                if(fake.adds!=0 || fake.deletes!=0 || reports!=0)throw new Exception(scenario);
            } else if(fake.adds!=2 || reports!=2 || fake.deletes!=(scenario=="changed owner"?0:1))throw new Exception(scenario);
            Console.WriteLine("PASS "+scenario);
        }
    }
}
