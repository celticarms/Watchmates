using Watchmates;

static class LobbyTest
{
    public static async Task Run()
    {
        await using var app=Rooms.Create(["--urls","http://127.0.0.1:0","--Logging:LogLevel:Default","Warning"]);
        await app.StartAsync();
        var uri=new Uri(app.Urls.Single().Replace("http:","ws:")+"/room");
        var links=new List<Link>();
        Link Open(string code)
        {
            var l=Link.Lobby(uri,code,_=>{});
            links.Add(l);
            return l;
        }
        static async Task Until(Func<bool> ok,string name,Action? tick=null)
        {
            for(int n=0;n<500;n++)
            {
                tick?.Invoke();
                if(ok()){Console.WriteLine("PASS "+name);return;}
                await Task.Delay(10);
            }
            throw new Exception(name);
        }
        try
        {
            var host=Open("");
            await Until(()=>host.Code.Length==10,"create room");
            for(int n=1;n<8;n++) Open(host.Code);
            await Until(()=>host.InRoom==8 && links.All(l=>l.Code==host.Code),"join by code before loading save");
            var full=Open(host.Code);
            var invalid=Open("0000000000");
            await Until(()=>full.Error=="Room full." && invalid.Error=="Room not found.","reject ninth player and unknown code");
            var seen=new int[8];
            var state=new int[8];
            void Pump()
            {
                for(int i=0;i<8;i++)
                    links[i].Tick("crew",()=>[state[i]],(_,v)=>state[i]=v,o=>{seen[i]++;return true;});
            }
            await Until(()=>host.Players==8 && links.Take(8).All(l=>l.Players>=2),"synchronize eight loaded clients",Pump);
            links[5].Submit(new Order("move",7,2,3));
            state[3]=4;
            await Until(()=>seen.Sum()==7 && seen[5]==0 && state.All(v=>v==4),"relay orders and settings",Pump);
            links[4].Close();
            await Until(()=>host.InRoom==7,"guest leaves");
            host.Close();
            await Until(()=>links[1].Error!=null,"host closes room");
        }
        finally {foreach(var l in links)l.Close();await app.StopAsync();}
    }
}
