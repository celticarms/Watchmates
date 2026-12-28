using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

var app = Rooms.Create(args);
await app.RunAsync();

public static class Rooms
{
    public static WebApplication Create(string[] args)
    {
        var builder=WebApplication.CreateBuilder(args);
        builder.Services.AddRateLimiter(o=>o.AddFixedWindowLimiter("connect",l=>{
            l.PermitLimit=120; l.Window=TimeSpan.FromMinutes(1); l.QueueLimit=0;
        }));
        var app=builder.Build();
        var rooms=new ConcurrentDictionary<string,Room>();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval=TimeSpan.FromSeconds(20) });
        app.UseRateLimiter();
        app.MapGet("/",()=>"Watchmates relay 3");
        app.MapGet("/room",async (HttpContext ctx)=>{
            if(!ctx.WebSockets.IsWebSocketRequest || rooms.Count>=256) {ctx.Response.StatusCode=503;return;}
            using var ws=await ctx.WebSockets.AcceptWebSocketAsync();
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var client=new Client(ws);
            try
            {
                var command=Encoding.ASCII.GetString(await Read(ws,timeout.Token,32));
                if(command=="host")
                {
                    var room=new Room(client);
                    var code=RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZ23456789",10);
                    if(!rooms.TryAdd(code,room)) return;
                    try
                    {
                        await client.Send(Encoding.ASCII.GetBytes("+"+code));
                        await room.HostLoop(ctx.RequestAborted);
                    }
                    finally {rooms.TryRemove(code,out _); room.Close();}
                }
                else if(command.Length==10 && rooms.TryGetValue(command,out var room))
                    await room.Join(client,ctx.RequestAborted);
                else await client.Send("-Room not found"u8.ToArray());
            }
            catch(Exception ex) when(ex is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException) {}
        }).RequireRateLimiting("connect");
        return app;
    }
    static async Task<byte[]> Read(WebSocket socket,CancellationToken token,int limit=131073)
    {
        var buf=new byte[limit];
        int n=0;
        do {
            var r=await socket.ReceiveAsync(buf.AsMemory(n),token);
            if(r.MessageType!=WebSocketMessageType.Binary || r.Count==0) throw new IOException();
            n+=r.Count;
            if(r.EndOfMessage) return buf[..n];
        } while(n<limit);
        throw new IOException();
    }
    sealed class Client(WebSocket socket)
    {
        public WebSocket Socket=>socket;
        public int Waiting;
        readonly SemaphoreSlim gate=new(1);
        public async Task Send(byte[] bytes)
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(8));
            await gate.WaitAsync(timeout.Token);
            try {await socket.SendAsync(bytes.AsMemory(),WebSocketMessageType.Binary,true,timeout.Token);}
            finally {gate.Release();}
        }
    }
    sealed class Room(Client host)
    {
        readonly ConcurrentDictionary<byte,Client> guests=new();
        int next;
        volatile bool closed;
        public void Close()
        {
            closed=true;
            foreach(var guest in guests.Values) guest.Socket.Abort();
        }
        public async Task Join(Client guest,CancellationToken token)
        {
            byte id;
            lock(guests)
            {
                id=closed || guests.Count>=7 || next>=127 ? (byte)0 : (byte)++next;
                if(id!=0) guests[id]=guest;
            }
            if(id==0){await guest.Send("-Room full"u8.ToArray());return;}
            try
            {
                if(closed)return;
                await guest.Send("+Joined"u8.ToArray());
                await host.Send([id]);
                while(true)
                {
                    var data=await Read(guest.Socket,token);
                    if(data.Length<2 || Interlocked.Exchange(ref guest.Waiting,1)!=0) return;
                    data[0]=id;
                    await host.Send(data);
                }
            }
            finally
            {
                guests.TryRemove(id,out _);
                if(!closed) await host.Send([(byte)(128+id)]);
            }
        }
        public async Task HostLoop(CancellationToken token)
        {
            while(true)
            {
                var data=await Read(host.Socket,token);
                if(guests.TryGetValue(data[0],out var guest))
                {
                    Interlocked.Exchange(ref guest.Waiting,0);
                    try { await guest.Send(data); }
                    catch(Exception ex) when(ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
                    { guest.Socket.Abort(); }
                }
            }
        }
    }
}

