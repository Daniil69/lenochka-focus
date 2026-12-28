using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

sealed class GlassButton : Control, IButtonControl
{
    internal bool Primary;
    internal bool Selected;
    bool hover, down, isDefault, keyed;
    public DialogResult DialogResult {get;set;}
    internal static GraphicsPath Round(RectangleF r,float radius)
    {
        var p=new GraphicsPath();
        float d=Math.Min(Math.Min(r.Width,r.Height),radius*2);
        if(d<=1) {p.AddRectangle(r);return p;}
        p.AddArc(r.Left,r.Top,d,d,180,90); p.AddArc(r.Right-d,r.Top,d,d,270,90);
        p.AddArc(r.Right-d,r.Bottom-d,d,d,0,90); p.AddArc(r.Left,r.Bottom-d,d,d,90,90);
        p.CloseFigure(); return p;
    }
    public GlassButton() {
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|
            ControlStyles.Selectable|ControlStyles.StandardClick|ControlStyles.ResizeRedraw,true);
        SetStyle(ControlStyles.SupportsTransparentBackColor|ControlStyles.StandardDoubleClick,false);
        Cursor=Cursors.Hand; TabStop=true; AccessibleRole=AccessibleRole.PushButton;
    }
    public void NotifyDefault(bool value) {if(isDefault!=value) {isDefault=value;Invalidate();}}
    public void PerformClick() {
        if(!Enabled||!Visible||!CanSelect) return;
        OnClick(EventArgs.Empty);
        var form=FindForm();
        if(form!=null&&DialogResult!=DialogResult.None) form.DialogResult=DialogResult;
    }
    protected override void OnPaintBackground(PaintEventArgs e) {
        var window=Parent as FocusWindow;
        if(window!=null) {
            var state=e.Graphics.Save();
            e.Graphics.TranslateTransform(-Left,-Top);
            window.PaintGlassSurface(e.Graphics);
            e.Graphics.Restore(state);
        } else {
            using(var fill=new SolidBrush(Parent==null?Color.FromArgb(251,245,253):Parent.BackColor))
                e.Graphics.FillRectangle(fill,ClientRectangle);
        }
    }
    protected override bool IsInputKey(Keys keyData) {
        return (keyData&Keys.KeyCode)==Keys.Space || base.IsInputKey(keyData);
    }
    protected override void OnKeyDown(KeyEventArgs e) {
        base.OnKeyDown(e);
        if(e.KeyCode!=Keys.Space) return;
        keyed=down=true; e.SuppressKeyPress=true; Invalidate();
    }
    protected override void OnKeyUp(KeyEventArgs e) {
        base.OnKeyUp(e);
        if(e.KeyCode!=Keys.Space||!keyed) return;
        keyed=down=false; e.Handled=true; Invalidate(); PerformClick();
    }
    protected override void OnMouseEnter(EventArgs e) {base.OnMouseEnter(e); hover=true; Invalidate();}
    protected override void OnMouseLeave(EventArgs e) {base.OnMouseLeave(e); hover=down=false; Invalidate();}
    protected override void OnMouseDown(MouseEventArgs e) {base.OnMouseDown(e); if(e.Button==MouseButtons.Left){Focus();down=true;Invalidate();}}
    protected override void OnMouseUp(MouseEventArgs e) {base.OnMouseUp(e); down=false; Invalidate();}
    protected override void OnGotFocus(EventArgs e) {base.OnGotFocus(e); Invalidate();}
    protected override void OnLostFocus(EventArgs e) {base.OnLostFocus(e); keyed=down=false; Invalidate();}
    protected override void OnEnabledChanged(EventArgs e) {base.OnEnabledChanged(e); Invalidate();}
    protected override void OnTextChanged(EventArgs e) {base.OnTextChanged(e); Invalidate();}
    protected override void OnPaint(PaintEventArgs e)
    {
        if(Width<3||Height<3) return;
        var g=e.Graphics; g.SmoothingMode=SmoothingMode.AntiAlias;
        RectangleF bounds=new RectangleF(1,1,Width-2,Height-2);
        Color top=Color.FromArgb(252,250,255),bottom=Color.FromArgb(239,224,247),
             line=Color.FromArgb(224,195,231), text=Color.FromArgb(75,41,98);
        if(Primary&&Enabled) {top=Color.FromArgb(188,72,151);bottom=Color.FromArgb(136,47,146);line=Color.FromArgb(180,84,163);text=Color.White;}
        else if(Selected&&Enabled) {top=Color.FromArgb(252,219,239);bottom=Color.FromArgb(242,194,228);line=Color.FromArgb(221,152,196);text=Color.FromArgb(91,34,81);}
        if(!Enabled) {top=Color.FromArgb(248,241,249); bottom=Color.FromArgb(240,232,242);text=Color.FromArgb(142,126,150);line=Color.FromArgb(231,219,234);}
        else if(hover||down) {top=ControlPaint.Light(top,down?.10f:.18f); bottom=ControlPaint.Light(bottom,down?.03f:.18f);}
        using(var shape=Round(bounds,Height/2f))
        using(var fill=new LinearGradientBrush(bounds,top,bottom,LinearGradientMode.Vertical))
        using(var outline=new Pen(line)) {
            g.FillPath(fill,shape);g.DrawPath(outline,shape);
            if((Focused||isDefault)&&ShowFocusCues) using(var pen=new Pen(Color.FromArgb(135,67,148),1.25f)) g.DrawPath(pen,shape);
        }
        TextRenderer.DrawText(g,Text,Font,ClientRectangle,text,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPadding);
    }
}

sealed partial class FocusWindow
{
    bool dragging;
    Point dragMouse,dragWindow;
    readonly GlassButton hideWindow=new GlassButton(),exitWindow=new GlassButton();

    int S(int n) {return (int)Math.Round(n*(compact.Width>0?compact.Width/374.0:1.0));}
    Rectangle ClockBounds {get {return new Rectangle(S(20),S(87),S(334),S(61));}}
    Rectangle BarBounds {get {return new Rectangle(S(20),S(151),S(331),S(8));}}
    void SetupGlass() {
        mascot.SetTransparentForGlass();
        foreach(Control c in new Control[]{title,status,eyebrow,sound,mascot}) c.BackColor=Color.Transparent;
        Configure(hideWindow,"–",304,14,24,false); hideWindow.Height=24;
        Configure(exitWindow,"×",332,14,24,false); exitWindow.Height=24;
        hideWindow.AccessibleName="Свернуть окно"; exitWindow.AccessibleName="Закрыть окно";
        hint.SetToolTip(hideWindow,"Свернуть окно Windows. Таймер продолжит работу.");
        hint.SetToolTip(exitWindow,"Закрыть виджет и завершить текущую сессию.");
        hideWindow.Click+=delegate {WindowState=FormWindowState.Minimized;};
        exitWindow.Click+=delegate {Close();};
        MakeDraggable(this); MakeDraggable(eyebrow); MakeDraggable(title); MakeDraggable(mascot);
        SizeChanged+=delegate {if(WindowState!=FormWindowState.Minimized) Invalidate();};
    }
    void MakeDraggable(Control c) {
        c.MouseDown+=delegate(object sender,MouseEventArgs e){
            if(e.Button!=MouseButtons.Left) return;
            dragging=true; dragMouse=Cursor.Position; dragWindow=Location; c.Capture=true;
        };
        c.MouseMove+=delegate {
            if(dragging&&c.Capture) {
                Point now=Cursor.Position;
                Location=new Point(dragWindow.X+now.X-dragMouse.X,dragWindow.Y+now.Y-dragMouse.Y);
            }
        };
        c.MouseUp+=delegate {dragging=false; c.Capture=false;};
    }
    protected override void OnPaintBackground(PaintEventArgs e) { PaintGlassSurface(e.Graphics); }
    internal void PaintGlassSurface(Graphics g) {
        if(ClientSize.Width<2||ClientSize.Height<2) return;
        var r=ClientRectangle; g.SmoothingMode=SmoothingMode.AntiAlias;
        using(var b=new LinearGradientBrush(r,Color.FromArgb(255,232,247),Color.FromArgb(227,228,251),37f)) g.FillRectangle(b,r);
        using(var orb=new GraphicsPath()){
            orb.AddEllipse(-S(130),-S(148),S(550),S(470));
            using(var glow=new PathGradientBrush(orb)) {
                glow.CenterColor=Color.FromArgb(218,255,255,255); glow.SurroundColors=new[]{Color.FromArgb(0,255,255,255)};
                g.FillPath(glow,orb);
            }
        }
        var slab=new RectangleF(S(8),S(8),S(358),Math.Max(S(112),ClientSize.Height-S(16)));
        using(var p=GlassButton.Round(slab,S(21)))
        using(var b=new LinearGradientBrush(slab,Color.FromArgb(194,255,255,255),Color.FromArgb(120,255,248,255),LinearGradientMode.Vertical))
        using(var pen=new Pen(Color.FromArgb(217,255,255,255))) {g.FillPath(b,p);g.DrawPath(pen,p);}
        var field=new RectangleF(S(18),S(200),S(338),S(36));
        using(var p=GlassButton.Round(field,S(12)))
        using(var b=new SolidBrush(Color.White))
        using(var pen=new Pen(Color.FromArgb(231,201,233))) {g.FillPath(b,p);g.DrawPath(pen,p);}
        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using(var digits=new Font("Segoe UI",S(40),FontStyle.Regular,GraphicsUnit.Pixel))
        using(var b=new SolidBrush(ink)) {
            var c=ClockBounds;
            using(var card=GlassButton.Round(new RectangleF(c.Left-S(3),c.Top,c.Width+S(5),S(78)),S(12)))
            using(var soft=new SolidBrush(Color.FromArgb(248,239,250))) g.FillPath(soft,card);
            g.DrawString(time.Text,digits,b,c.Left+S(5),c.Top-S(3));
        }
        var bar=BarBounds;
        using(var p=GlassButton.Round(bar,S(4))) using(var b=new SolidBrush(Color.FromArgb(231,200,226))) g.FillPath(b,p);
        if(session.Task!=null&&session.Elapsed(Now)>0) {
            float ratio=Math.Min(1,session.Elapsed(Now)/(trial?5000f:3600000f));
            var filled=new RectangleF(bar.X,bar.Y,Math.Max(S(8),bar.Width*ratio),bar.Height);
            using(var p=GlassButton.Round(filled,S(4)))
            using(var b=new LinearGradientBrush(filled,Color.FromArgb(224,122,184),Color.FromArgb(164,81,191),LinearGradientMode.Horizontal)) g.FillPath(b,p);
        }
    }
    internal void EnableUiPreview(string[] args) {
        Shown+=delegate {
            if(!expanded) expand.PerformClick(); preview.PerformClick();
            session.Start("Собрать презентацию", Now-1422000);
            Render();
            if(Array.IndexOf(args,"--save-ui")>=0) {
                var t=new Timer {Interval=900};
                t.Tick+=delegate {
                    t.Stop();
                    using(var bmp=new Bitmap(Width,Height)){DrawToBitmap(bmp,new Rectangle(0,0,Width,Height)); bmp.Save("widget-preview.png");}
                    t.Dispose(); Close();
                };
                t.Start();
            }
        };
    }
}

sealed class GlassField : Panel
{
    internal bool Active;
    public GlassField() {DoubleBuffered=true;BackColor=Color.FromArgb(251,245,253);}
    protected override void OnPaintBackground(PaintEventArgs e) {
        base.OnPaintBackground(e);
        if(Width<3||Height<3) return;
        var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
        RectangleF box=new RectangleF(1,1,Width-2,Height-2);
        using(var path=GlassButton.Round(box,Height/2f))
        using(var brush=new SolidBrush(Color.FromArgb(255,251,255)))
        using(var pen=new Pen(Active?Color.FromArgb(177,85,157):Color.FromArgb(223,192,226),Active?1.5f:1f)) {
            g.FillPath(brush,path);g.DrawPath(pen,path);
        }
    }
}

sealed class GlassMenuColors : ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground {get{return Color.FromArgb(255,246,253);}}
    public override Color MenuBorder {get{return Color.FromArgb(224,195,231);}}
    public override Color MenuItemSelected {get{return Color.FromArgb(248,216,237);}}
    public override Color MenuItemBorder {get{return Color.FromArgb(224,172,212);}}
    public override Color ImageMarginGradientBegin {get{return ToolStripDropDownBackground;}}
    public override Color ImageMarginGradientMiddle {get{return ToolStripDropDownBackground;}}
    public override Color ImageMarginGradientEnd {get{return ToolStripDropDownBackground;}}
}
