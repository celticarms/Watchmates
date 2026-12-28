using Watchmates;
using System.Text.Json;

static class FrameTest
{
    static void Reject(WireFrames receiver,byte[] frame)
    {
        try { receiver.Decode(frame.AsSpan(4)); }
        catch(InvalidDataException){return;}
        throw new Exception("Malformed frame accepted");
    }
    internal static void Run()
    {
        Check(false);
        Check(true);
        var key=System.Security.Cryptography.RandomNumberGenerator.GetBytes(40);
        var sender=new Link.Route(key);
        var receiver=new Link.Route(key);
        var first=sender.Seal(false,[1]);
        var late=sender.Seal(false,[2]);
        var next=sender.Seal(false,[3]);
        var bad=next.ToArray();
        bad[^1]^=1;
        byte[] result=new byte[1];
        if(!receiver.Open(false,first,result) || receiver.Open(false,bad,result) ||
           receiver.Open(true,next,result) || !receiver.Open(false,next,result) || result[0]!=3 ||
           receiver.Open(false,late,result) || receiver.Open(false,next,result))
            throw new Exception("Invalid movement acceptance");
        Console.WriteLine("PASS UDP loss, reordering, authentication, direction and replay");
    }
    static void Check(bool continuous)
    {
        using var tx=new WireFrames(continuous);
        var rx=new WireFrames(continuous);
        byte[] water=new byte[32000];
        new Random(417).NextBytes(water);
        for(int i=1;i<=130;i++){
            water[i]++;
            var state=new Authority(i,i%5==0?[23,24]:[23],"identity",[],[new Flood(1,water[..(32000-i)])],
                Fires:i%4==1?[new FireCell(241,25,10,1,100)]:[],
                Work:i%4==1?[new HarvestWork(604,i*.02f)]:[]);
            var w=new WorldState(i,i*.05,i,2,3,4,5,1,2,3,true,[],[],[],i%2==1?state:null);
            var p=new Packet("fixture",[1],[2],[],1,w);
            var frame=tx.Encode(p);
            if(i==3){
                Reject(new WireFrames(continuous),frame);
                var wrong=(byte[])frame.Clone();
                wrong[12]^=1;
                Reject(rx,wrong);
                var huge=(byte[])frame.Clone();
                huge[13]=127;
                Reject(rx,huge);
                if(!continuous)Reject(rx,frame[..^1]);
            }
            if(i==121){rx.Dispose();rx=new WireFrames(continuous);}
            var received=rx.Decode(frame.AsSpan(4));
            if(JsonSerializer.Serialize(received)!=JsonSerializer.Serialize(p))throw new Exception("Inexact delta");
        }
        rx.Dispose();
        if(tx.Deltas!=63 || tx.WireBytes>=tx.RawBytes/3)throw new Exception("Delta compression regression");
        Console.WriteLine($"PASS exact codec roundtrip, truncation, bounds, baseline, keyframe and compression {tx.WireBytes}/{tx.RawBytes}");
    }
}
