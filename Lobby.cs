using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace Watchmates;

partial class Link
{


    
    public volatile string Code="";
    public volatile int InRoom=1;

    public static Link Lobby(Uri endpoint,string code,Action<string> log)
    {
        if(endpoint.Scheme!="wss" && !(endpoint.IsLoopback && endpoint.Scheme=="ws"))
            throw new ArgumentException("Use a secure relay address.");
        var link=new Link(new Settings(code=="",IPAddress.Loopback,"",""),log){relayed=true};
        _=Task.Run(()=>link.RoomLoop(endpoint,code));
        return link;
    }
    async Task RoomLoop(Uri endpoint,string code)
    {
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        var ct=lifetime.Token;
        using var socket=new ClientWebSocket();
        socket.Options.KeepAliveInterval=TimeSpan.FromSeconds(15);
        socket.Options.KeepAliveTimeout=TimeSpan.FromSeconds(15);
        using var cancel=ct.Register(socket.Abort);
        var peers=new Dictionary<byte,Peer>();
        async Task SendBytes(byte[] bytes)=>await socket.SendAsync(bytes.AsMemory(),WebSocketMessageType.Binary,true,ct);
        var buffer=new byte[131073];
        async Task<int> Receive()
        {
            int n=0;
            while(n<buffer.Length)
            {
                var r=await socket.ReceiveAsync(buffer.AsMemory(n),ct);
                if(r.MessageType!=WebSocketMessageType.Binary || r.Count==0) throw new IOException("Room closed.");
                n+=r.Count;
                if(r.EndOfMessage) return n;
            }
            throw new IOException("Oversize message.");
        }
        async Task SendPacket(byte id,Packet packet)
        {
            var data=JsonSerializer.SerializeToUtf8Bytes(packet);
            byte[] bytes=new byte[data.Length+1];
            bytes[0]=id;
            data.CopyTo(bytes,1);
            await SendBytes(bytes);
        }
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            await socket.ConnectAsync(endpoint,timeout.Token);
            await SendBytes(Encoding.ASCII.GetBytes(Host?"host":code));
            int count=await Receive().WaitAsync(timeout.Token);
            var ack=Encoding.ASCII.GetString(buffer,0,count);
            if(!ack.StartsWith('+')) throw new IOException(ack=="-Room full"?"Room full.":"Room not found.");
            Code=Host?ack[1..]:code;
            Status=Host?"Hosting":"Joined";
            var outgoing=System.Threading.Channels.Channel.CreateBounded<(byte Id,Exchange Call)>(16);
            async Task ReplyLoop()
            {
                try
                {
                    if(!Host) await SendPacket(1,await ready.Task.WaitAsync(ct));
                    await foreach(var item in outgoing.Reader.ReadAllAsync(ct))
                    {
                        try
                        {
                            var packet=await item.Call.Reply.Task.WaitAsync(ct);
                            if(!item.Call.Peer.Closed) await SendPacket(item.Id,packet);
                        }
                        catch(OperationCanceledException) when(item.Call.Peer.Closed && !ct.IsCancellationRequested) {}
                        catch(InvalidDataException) when(Host) {await SendBytes([item.Id]);}
                    }
                }
                catch(Exception ex) when(!ct.IsCancellationRequested) {failure=ex.GetBaseException().Message; lifetime.Cancel();}
                catch(Exception) when(ct.IsCancellationRequested) {}
            }
            _=ReplyLoop();
            while(true)
            {
                int n=await Receive();
                byte id=buffer[0];
                if(n==1 && Host)
                {
                    if(id>128 && peers.Remove((byte)(id-128),out var left)) left.Closed=true;
                    else if(id is >0 and <128 && peers.Count<7) peers.TryAdd(id,new Peer());
                    InRoom=1+peers.Count;
                    continue;
                }
                if(!Host) id=1;
                if(!peers.TryGetValue(id,out var peer))
                {
                    if(Host) continue;
                    peers[id]=peer=new Peer();
                }
                if(n==1) throw new InvalidDataException("Different crew, schedules or build.");
                var packet=JsonSerializer.Deserialize<Packet>(buffer.AsSpan(1,n-1));
                if(packet?.Now==null || packet.Before==null || packet.Orders==null ||
                    packet.Orders.Length>32 || packet.Orders.Any(o=>o==null)) throw new IOException("Invalid packet.");
                var response=new TaskCompletionSource<Packet>(TaskCreationOptions.RunContinuationsAsynchronously);
                var call=new Exchange(peer,packet,response);
                if(!outgoing.Writer.TryWrite((id,call))) throw new IOException("Too many queued orders.");
                pending.Enqueue(call);
            }
        }
        catch(Exception e) when(!ct.IsCancellationRequested) {failure=e.GetBaseException().Message;}
        catch(Exception) when(ct.IsCancellationRequested) {}
        finally {lifetime.Cancel();foreach(var p in peers.Values)p.Closed=true;}
    }
}




