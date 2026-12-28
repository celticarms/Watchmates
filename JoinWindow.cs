namespace Watchmates;

// Only for the first interactive load. A background client already playing
// must still be able to recover without waiting for another focus change.
internal sealed class JoinWindow
{
    int width,height;
    long since,last;
    internal bool Waiting {get;private set;}

    internal bool Ready(long now,bool focused,int w,int h)
    {
        if(!focused || w<=0 || h<=0){
            Waiting=true;
            width=0;
            return false;
        }
        // A long gap may mean the event loop was stopped during a drag.
        if(width!=w || height!=h || now-last>250){
            width=w;
            height=h;
            since=now;
        }
        last=now;
        Waiting=now-since<350;
        return !Waiting;
    }
}
