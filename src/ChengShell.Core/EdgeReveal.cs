namespace ChengShell.Core;

// All distances are in DIPs from the resting surface, never its animated bounds.
// A corridor is a proximity test only. It must never become an input region.
public sealed class EdgeReveal
{
    public const int ProtectionMs=680, LeaveMs=420, ReturnMs=360;
    long protectedUntil,catchUntil;
    long? outsideSince;
    public bool Visible {get;private set;}

    public void Reset()
    {
        Visible=false;
        protectedUntil=catchUntil=0;
        outsideSince=null;
    }

    // Convert once from the actual HWND's client-aligned screen rectangle.
    // The right and bottom bounds are exclusive in physical pixels.
    public bool SampleSurface(long now,bool upper,double xPixels,double yPixels,double widthPixels,double heightPixels,
        double scale,double shelfWidth,double iconSize,bool pressed=false)
    {
        if(!double.IsFinite(scale) || scale<=0 || widthPixels<=0 || heightPixels<=0)
        {Reset();return false;}
        double half=widthPixels/(2*scale);
        double span=upper?half:Math.Min(half,Math.Max(half*.52,shelfWidth/2+24));
        double x=xPixels/scale-half;
        double y=(upper?yPixels:heightPixels-1-yPixels)/scale;
        if(xPixels<0 || xPixels>=widthPixels || yPixels<0 || yPixels>=heightPixels) y=-1;
        return Sample(now,y,x,span,upper?48:iconSize+46,pressed);
    }

    public bool Sample(long now,double distance,double horizontal,double halfWidth,double depth,bool pressed=false)
    {
        bool inSpan=Math.Abs(horizontal)<=halfWidth;
        bool near=inSpan && distance>=0 && distance<=depth;
        if(!Visible)
        {
            bool edge=inSpan && distance is >=0 and <2;
            if(pressed || !(edge || now<catchUntil && near)) return false;
            Visible=true;
            protectedUntil=now+ProtectionMs;
            outsideSince=null;
        }
        if(near || now<protectedUntil) outsideSince=null;
        else if(now-(outsideSince??=now)>=LeaveMs)
        {
            Visible=false;
            catchUntil=now+ReturnMs;
        }
        return Visible;
    }
}
