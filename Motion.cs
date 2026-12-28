using System;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

sealed partial class Mascot
{
    public Image Blink;
    public bool MotionEnabled=true, FocusedWork;
    internal long MotionTime, AlertAge;
    static bool EyesClosed(long t) {
        long phase=(t+1800)%4230;
        return phase>=45 && phase<155;
    }
    static float BadgeLift(long age) {
        float u=Math.Min(1f,Math.Max(0f,age/550f));
        return 1-(1-u)*(1-u)*(1-u);
    }
    internal static int MotionTest() {
        return !EyesClosed(0)&&EyesClosed(2500)&&EyesClosed(2560)&&!EyesClosed(2600)&&!EyesClosed(2800)
            &&BadgeLift(0)==0&&BadgeLift(250)>.5f&&BadgeLift(600)==1f?0:20;
    }
    void PaintPortrait(Graphics g) {
        float wave=MotionEnabled?(float)Math.Sin(MotionTime*(FocusedWork?0.00225:0.00176)):0f;
        float breath=1f+wave*.020f;
        var saved=g.Save();
        using(var circle=new GraphicsPath()) {
            circle.AddEllipse(2,2,76,76);g.SetClip(circle);
            g.TranslateTransform(40,43);
            if(FocusedWork&&MotionEnabled) g.RotateTransform(wave*1.25f);
            g.ScaleTransform(1+wave*.006f, breath);
            g.TranslateTransform(-40,-43+wave*.9f);
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            var dest=new RectangleF(2,2,76,76);
            // A blink is a single complete pose, never drawn over the open eyes.
            var pose = MotionEnabled && Blink!=null && EyesClosed(MotionTime) ? Blink : Portrait;
            g.DrawImage(pose,dest);
        }
        g.Restore(saved);
        if(!Alert) return;
        float lift=MotionEnabled?BadgeLift(AlertAge):1f;
        float y=72f-16f*lift;
        var plate=new RectangleF(45,y,33,21);
        using(var bg=GlassButton.Round(plate,7))
        using(var brush=new LinearGradientBrush(plate,Color.FromArgb(237,116,175),Color.FromArgb(155,41,125),LinearGradientMode.Vertical))
        using(var outline=new Pen(Color.White,1.3f)) {
            g.FillPath(brush,bg);g.DrawPath(outline,bg);
        }
        using(var f=new Font("Segoe UI",11f,FontStyle.Bold,GraphicsUnit.Pixel))
        using(var b=new SolidBrush(Color.White))
        using(var format=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center})
            g.DrawString("1ч!",f,b,plate,format);
    }
}

sealed partial class FocusWindow
{
    readonly Timer motionTimer=new Timer {Interval=40};
    long alertEpoch;
    bool captureMotion;
    void SetupMotion() {
        using(var stream=System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("Blink.png"))
            if(stream!=null) using(var raw=Image.FromStream(stream)) mascot.Blink=new Bitmap(raw);
        var motion=new CheckBox {Text="Анимация Леночки",Checked=true,ForeColor=muted,BackColor=Color.Transparent};
        Place(motion,21,319,165,24);
        hint.SetToolTip(motion,"Включить анимацию Леночки во время фокуса.");
        motion.CheckedChanged+=delegate {
            mascot.MotionEnabled=motion.Checked;
            motionTimer.Enabled=motion.Checked&&WindowState!=FormWindowState.Minimized;
            mascot.Invalidate();
        };
        motionTimer.Tick+=delegate {
            if(captureMotion) return;
            mascot.MotionTime=Now;
            mascot.AlertAge=Now-alertEpoch;
            mascot.Invalidate();
        };
        SizeChanged+=delegate {motionTimer.Enabled=motion.Checked&&WindowState!=FormWindowState.Minimized;};
        FormClosed+=delegate { motionTimer.Dispose(); if(mascot.Blink!=null) mascot.Blink.Dispose(); };
        motionTimer.Start();
    }
    internal void EnableAvatarPreview() {
        Shown+=delegate {
            captureMotion=true;
            var timer=new Timer {Interval=300};
            timer.Tick+=delegate {
                timer.Stop();
                Directory.CreateDirectory("motion-preview");
                mascot.FocusedWork=true;
                for(int i=0;i<96;i++){
                    mascot.MotionTime=i*40;
                    mascot.Alert=i>=80;
                    mascot.AlertAge=(i-80)*40;
                    using(var bmp=new Bitmap(mascot.Width,mascot.Height)){
                        mascot.DrawToBitmap(bmp,new Rectangle(Point.Empty,mascot.Size));
                        bmp.Save(Path.Combine("motion-preview",i.ToString("000")+".png"));
                    }
                }
                timer.Dispose(); Close();
            };
            timer.Start();
        };
    }
}
