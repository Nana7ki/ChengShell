using System.Runtime.InteropServices;

// Independent Win32 oracle for tests/Recovery.ps1. The fixture is a real
// resizable window and only ever changes its own bounds. It has no reference
// to the product, receives no shell messages from the watcher, and never
// repairs its own placement. The original rectangle must come back unaided.
sealed class StageWitness : Form
{
    [StructLayout(LayoutKind.Sequential)]
    struct Frame
    {
        public int Left,Top,Right,Bottom;
        public override string ToString()=>$"{Left},{Top},{Right},{Bottom}";
    }
    [DllImport("user32")] static extern bool GetWindowRect(nint window,out Frame rect);
    [DllImport("user32")] static extern bool SystemParametersInfoW(int action,int size,out Frame rect,int flags);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(nint window,int attr,out Frame rect,int size);
    protected override bool ShowWithoutActivation=>true;

    static Frame WorkArea()=>SystemParametersInfoW(48,0,out var area,0)
        ? area:throw new InvalidOperationException("Cannot read physical work area");
    Frame Outer()=>GetWindowRect(Handle,out var rect)
        ? rect:throw new InvalidOperationException("Missing witness");
    Frame VisibleFrame()=>DwmGetWindowAttribute(Handle,9,out var rect,16)==0
        ? rect:throw new InvalidOperationException("Missing DWM frame");

    [STAThread]
    static int Main(string[] args)
    {
        if(args.Length!=1) return 2;
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        var native=WorkArea();
        if(native.ToString()==args[0]) return 3;
        int width=native.Right-native.Left,height=native.Bottom-native.Top;
        using var form=new StageWitness {
            Text="ChengShell placement test",
            AutoScaleMode=AutoScaleMode.None,
            StartPosition=FormStartPosition.Manual,
            // Start inside the native top-left strip. An early restore against
            // the stage work area would clamp this position and lose the origin.
            Bounds=new(native.Left+width/60,native.Top+height/60,
                Math.Min(790,width/2),Math.Min(555,height/2))
        };
        using var poll=new System.Windows.Forms.Timer{Interval=50};
        long until=Environment.TickCount64+30000,stable=0;
        Frame original=default;
        int result=1;
        bool moved=false,measured=false;

        form.Shown+=(_,_)=>form.BeginInvoke(()=>{
            form.Hide();
            form.Show();
            form.SendToBack();
            original=form.Outer();
            Console.WriteLine($"ready={original}");
            poll.Start();
        });
        form.FormClosing+=(_,_)=>poll.Stop();
        poll.Tick+=(_,_)=>{
            if(!poll.Enabled || form.IsDisposed || form.Disposing) return;
            long now=Environment.TickCount64;
            if(now>until){ poll.Stop(); form.Close(); return; }
            var work=WorkArea();
            if(!moved)
            {
                if(work.ToString()!=args[0]) return;
                var frame=form.Outer();
                var visual=form.VisibleFrame();
                int left=work.Left-(visual.Left-frame.Left),top=work.Top-(visual.Top-frame.Top);
                form.SetBounds(left,top,work.Right-left+(frame.Right-visual.Right),
                    work.Bottom-top+(frame.Bottom-visual.Bottom));
                moved=true;
                return;
            }
            if(!measured)
            {
                if(form.VisibleFrame().ToString()!=args[0] || form.Outer().Equals(original)) return;
                measured=true;
                Console.WriteLine($"stage={form.VisibleFrame()}");
                return;
            }
            if(!work.Equals(native)||!form.Outer().Equals(original)) { stable=0; return; }
            if(stable==0) stable=now;
            if(now-stable<280) return;
            Console.WriteLine($"restored={form.Outer()}");
            result=0;
            poll.Stop();
            form.Close();
        };
        Application.Run(form);
        return result;
    }
}
