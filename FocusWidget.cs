using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Media;
using System.Windows.Forms;

sealed class FocusSession
{
    public string Task { get; private set; }
    public bool Paused { get; private set; }
    public bool Alerted { get; private set; }
    readonly long threshold;
    long started, carried;
    public FocusSession(long thresholdMs) { threshold = thresholdMs; }
    public void Start(string task, long now) { Task = task; started = now; carried = 0; Paused = Alerted = false; }
    public void Stop() { Task = null; carried = 0; Paused = Alerted = false; }
    public long Elapsed(long now) { return Task == null ? 0 : carried + (Paused ? 0 : Math.Max(0, now - started)); }
    public bool CheckAlert(long now)
    {
        if (Task == null || Paused || Alerted || Elapsed(now) < threshold) return false;
        Alerted = true;
        return true;
    }
    public void TogglePause(long now) { if (Task == null) return; if (Paused) started = now; else carried = Elapsed(now); Paused = !Paused; }
}

sealed partial class Mascot : Control
{
    public bool Alert;
    public Image Portrait;
    public void SetTransparentForGlass() { SetStyle(ControlStyles.SupportsTransparentBackColor,true); }
    public Mascot() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true); }
    static void Oval(Graphics g, Color c, float x, float y, float w, float h) { using (var b = new SolidBrush(c)) g.FillEllipse(b, x, y, w, h); }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.ScaleTransform(Width / 80f, Height / 80f);
        Color purple = Color.FromArgb(110, 63, 180), ink = Color.FromArgb(51, 35, 83);
        Oval(g, Alert ? Color.FromArgb(255, 219, 201) : Color.FromArgb(252, 216, 240), 2, 2, 76, 76);
        if(Portrait!=null) { PaintPortrait(g); return; }
        Oval(g, purple, 16, 13, 48, 47);
        Oval(g, Color.FromArgb(255, 216, 199), 22, 23, 36, 34);
        Oval(g, purple, 22, 16, 37, 15);
        Oval(g, purple, 21, 21, 19, 12);
        Oval(g, Color.FromArgb(228, 122, 161), 25, 43, 8, 4);
        Oval(g, Color.FromArgb(228, 122, 161), 47, 43, 8, 4);
        using (var p = new Pen(ink, 1.65f)) {
            g.DrawEllipse(p, 26, 33, 12, 9); g.DrawEllipse(p, 42, 33, 12, 9);
            g.DrawLine(p, 38, 37, 42, 37); g.DrawArc(p, 37, 43, 7, 6, 8, 164);
        }
        Oval(g, ink, 31, 36, 3, 3); Oval(g, ink, 46, 36, 3, 3);
        if (Alert)
        {
            using (var b = new SolidBrush(Color.White)) g.FillRectangle(b, 23, 55, 34, 17);
            using (var p = new Pen(purple, 1.5f)) g.DrawRectangle(p, 23, 55, 34, 17);
            using (var b = new SolidBrush(purple)) using (var f = new Font("Segoe UI", 9, FontStyle.Bold)) g.DrawString("1ч!", f, b, 29, 55);
        }
        else Oval(g, purple, 27, 56, 26, 13);
    }
}

sealed partial class FocusWindow : Form
{
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly FocusSession session;
    readonly Timer ticker = new Timer { Interval = 200 };
    readonly bool trial;
    readonly Color ink = Color.FromArgb(36, 24, 58), muted = Color.FromArgb(97, 77, 128),
        accent = Color.FromArgb(104, 58, 174), darkAmber = Color.FromArgb(131, 72, 10);
    readonly Mascot mascot = new Mascot();
    readonly Label title = new Label(), time = new Label(), status = new Label(), eyebrow = new Label();
    readonly TextBox input = new TextBox();
    readonly GlassButton start = new GlassButton(), pause = new GlassButton(), stop = new GlassButton();
    readonly CheckBox sound = new CheckBox();
    readonly ToolTip hint = new ToolTip();

    public FocusWindow(bool trial)
    {
        this.trial = trial;
        session = new FocusSession(trial ? 5000 : 3600000);
        Text = trial ? "Леночка · проверка (5 секунд)" : "Леночка · фокус";
        Font = new Font("Segoe UI", 9f);
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.None;
        ClientSize = new Size(374, 377);
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(253, 240, 250);
        DoubleBuffered=true;
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        Location = new Point(area.Left, area.Top);
        Shown += delegate { Location = new Point(Math.Max(area.Left,area.Right-Width-18), area.Top+18); compact=ClientSize; Invalidate(); };
        Place(eyebrow, 100, 19, 195, 23);
        eyebrow.Font = new Font("Segoe UI Semibold", 10f);
        eyebrow.ForeColor = accent;
        eyebrow.Text = trial ? "ПРОВЕРКА · 5 СЕКУНД" : "ЛЕНОЧКА   /   ФОКУС";
        Place(mascot, 19, 15, 70, 70);
        using(var stream=System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("Portrait.png"))
            if(stream!=null) using(var raw=Image.FromStream(stream)) mascot.Portrait=new Bitmap(raw);
        Place(title, 100, 47, 243, 43);
        title.AutoEllipsis = true;
        title.Font = new Font("Segoe UI Semibold", 14f);
        title.ForeColor = ink;
        time.Text = "00:00:00";
        Place(status, 21, 166, 325, 22);
        status.TextAlign = ContentAlignment.MiddleLeft;
        status.Font = new Font("Segoe UI Semibold",10f);
        var taskCaption=new Label {Text="ТЕКУЩАЯ ЗАДАЧА",ForeColor=muted,BackColor=Color.Transparent,Font=new Font("Segoe UI Semibold",7.5f)};
        Place(taskCaption,22,185,220,15);
        Place(input, 24, 209, 326, 25);
        input.MaxLength = 180;
        input.AccessibleName = "Название задачи";
        input.Font = new Font("Segoe UI", 11f);
        input.BorderStyle=BorderStyle.None; input.BackColor=Color.White;
        input.TextChanged += delegate { start.Enabled = !RemoteMode && !String.IsNullOrWhiteSpace(input.Text); };
        Configure(start, "Начать", 18, 245, 131, true);
        Configure(pause, "Пауза", 155, 245, 99, false);
        Configure(stop, "Завершить", 260, 245, 96, false);
        Place(sound, 21, 290, 162, 26);
        sound.Text = "Звук сигнала"; sound.Checked = true;
        sound.ForeColor = muted;
        SetupGlass();
        SetupDashboard();
        SetupMotion();
        SetupRemoteFocus();
        hint.ShowAlways=true;
        hint.AutoPopDelay=10000;
        hint.SetToolTip(eyebrow,"Перетащите заголовок, чтобы переместить виджет.");
        hint.SetToolTip(taskCaption,"Название задачи для ручного таймера.");
        hint.SetToolTip(input,"Введите название задачи и нажмите Enter или «Начать».");
        hint.SetToolTip(start,"Начать новую ручную сессию фокуса.");
        hint.SetToolTip(pause,"Приостановить или продолжить текущую сессию.");
        hint.SetToolTip(stop,"Завершить ручную сессию и сбросить таймер.");
        hint.SetToolTip(sound,"Воспроизвести системный сигнал после часа фокуса.");
        hint.SetToolTip(status,"Текущее состояние сессии фокуса.");
        hint.SetToolTip(mascot,"Леночка показывает, когда пора сделать перерыв.");
        start.Click += delegate {
            if(RemoteMode)return;
            string value = input.Text.Trim();
            if (value.Length == 0) return;
            session.Start(value, Now);
            input.Clear();
            hint.SetToolTip(title, value);
            Render();
        };
        pause.Click += delegate { if(RemoteMode)return; long now = Now; NotifyIfDue(now); session.TogglePause(now); Render(); };
        stop.Click += delegate { if(RemoteMode)return; session.Stop(); hint.SetToolTip(title, null); Render(); };
        AcceptButton = start;
        ticker.Tick += delegate { NotifyIfDue(Now); Render(); };
        FormClosed += delegate { ticker.Dispose(); hint.Dispose(); if(mascot.Portrait!=null) mascot.Portrait.Dispose(); };
        Render();
        ticker.Start();
    }
    long Now { get { return clock.ElapsedMilliseconds; } }
    void Place(Control c, int x, int y, int w, int h) { c.SetBounds(x, y, w, h); Controls.Add(c); }
    void Configure(GlassButton b, string caption, int x, int y, int w, bool primary)
    {
        Place(b,x,y,w,33);
        b.Text=caption; b.Primary=primary;
        b.Font=new Font(Font,FontStyle.Bold);
    }
    void NotifyIfDue(long now)
    {
        if(RemoteMode&&(remoteSessionKey==null||now-lastRemoteConfirmation>35000))return;
        if (!session.CheckAlert(now)) return;
        bool play=!RemoteMode||remoteAlerted.Add(remoteSessionKey);
        if (play&&sound.Checked) try { SystemSounds.Exclamation.Play(); } catch (InvalidOperationException) {}
    }
    void Render()
    {
        bool active = session.Task != null;
        SetText(title, session.Task ?? (RemoteMode ? "Жду таймер WEEEK" : "Что делаем сейчас?"));
        TimeSpan elapsed = TimeSpan.FromMilliseconds(session.Elapsed(Now));
        string clockText=String.Format("{0:00}:{1:00}:{2:00}", (long)elapsed.TotalHours, elapsed.Minutes, elapsed.Seconds);
        if(time.Text!=clockText) {SetText(time,clockText); Invalidate(Rectangle.Union(BarBounds,ClockBounds));}
        SetText(status, session.Paused ? (session.Alerted ? "Пауза · час прошёл" : "На паузе") :
            session.Alerted ? (trial ? "Проверка сработала!" : "Уже час за задачей") : active ? "В работе" : "Задача не выбрана");
        status.ForeColor = session.Alerted ? darkAmber : muted;
        if(mascot.Alert != session.Alerted) Invalidate(BarBounds);
        SetText(start, active ? "Сменить задачу" : "Начать");
        SetText(pause, session.Paused ? "Продолжить" : "Пауза");
        input.Enabled = !RemoteMode;
        start.Enabled = !RemoteMode && !String.IsNullOrWhiteSpace(input.Text);
        pause.Enabled = stop.Enabled = active && !RemoteMode;
        if (mascot.Alert != session.Alerted) { mascot.Alert = session.Alerted; mascot.AlertAge=0; alertEpoch=Now; mascot.Invalidate(); }
        mascot.FocusedWork=active&&!session.Paused;
    }
    static void SetText(Control c, string text) { if (c.Text != text) c.Text = text; }

    static int DashboardTest() { return DashboardData.SelfTest(); }

    [STAThread] static int Main(string[] args)
    {
        if (Array.IndexOf(args, "--self-test") >= 0)
        {
            var s = new FocusSession(3600000);
            s.Start("A", 0);
            if (s.CheckAlert(3599999)) return 1;
            s.TogglePause(3599999);
            if (s.CheckAlert(7200000) || s.Elapsed(7200000) != 3599999) return 2;
            s.TogglePause(7200000);
            if (!s.CheckAlert(7200001) || s.CheckAlert(8000000)) return 3;
            s.Start("B", 8000000);
            if (s.Elapsed(8000000) != 0 || s.Alerted || s.CheckAlert(8000000)) return 4;
            if (!s.CheckAlert(11600000)) return 5;
            s.Stop();
            return s.Elapsed(20000000) == 0 && !s.CheckAlert(20000000) ? 0 : 6;
        }
        if (Array.IndexOf(args, "--test-dashboard") >= 0) return DashboardTest();
        if (Array.IndexOf(args, "--test-motion") >= 0) return Mascot.MotionTest();
        if (Array.IndexOf(args, "--test-mcp") >= 0) return McpProbe.SelfTest();
        if (Array.IndexOf(args, "--test-inspection") >= 0) return McpProbe.InspectSelfTest();
        if (Array.IndexOf(args, "--test-remote-focus") >= 0) return DashboardData.RemoteFocusTest();
        if (Array.IndexOf(args, "--test-team") >= 0) return DashboardData.TeamFocusTest();
        // This legacy WinForms executable must not fall back to TLS 1.0.
        System.Net.ServicePointManager.SecurityProtocol = (System.Net.SecurityProtocolType)3072;
        if (Array.IndexOf(args, "--check-network") >= 0) {
            Console.WriteLine(DashboardData.CheckNetwork());
            return 0;
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var window=new FocusWindow(Array.IndexOf(args, "--test") >= 0);
        if(Array.IndexOf(args,"--preview-ui")>=0) window.EnableUiPreview(args);
        if(Array.IndexOf(args,"--avatar-preview")>=0) window.EnableAvatarPreview();
        Application.Run(window);
        return 0;
    }
}
