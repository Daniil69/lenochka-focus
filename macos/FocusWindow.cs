using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;

sealed class FocusWindow : Window
{
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly FocusSession manual;
    readonly long alertThreshold;
    readonly HashSet<string> alerted = new();
    readonly DispatcherTimer display = new() { Interval = TimeSpan.FromMilliseconds(200) };
    readonly DispatcherTimer sync = new() { Interval = TimeSpan.FromMinutes(1) };
    readonly DispatcherTimer live = new() { Interval = TimeSpan.FromSeconds(12) };
    readonly TextBox taskName = new() { Watermark = "Название задачи", MaxLength = 180 };
    readonly TextBox tokenField = new() { Watermark = "Ключ API WEEEK", PasswordChar = '●' };
    readonly TextBlock title = Label("Нет активной задачи", 17);
    readonly TextBlock elapsed = Label("00:00:00", 44);
    readonly TextBlock focusStatus = Label("Ручной режим");
    readonly TextBlock connection = Label("WEEEK не подключён");
    readonly TextBlock listStatus = Label("");
    readonly TextBlock teamStatus = Label("");
    readonly CheckBox sound = new() { Content = "Звук", IsChecked = true };
    readonly CheckBox animation = new() { Content = "Анимация", IsChecked = true };
    readonly CheckBox useRemote = new() { Content = "Таймер WEEEK" };
    readonly ComboBox projects = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly ComboBox[] colleagues = { new() { MinWidth = 160 }, new() { MinWidth = 160 } };
    readonly ListBox tasks = new();
    readonly TabControl tabs = new();
    readonly Border panel;
    readonly Border avatar;
    readonly TextBlock avatarLabel = Label("", 18);
    readonly Button start, pause, stop;
    readonly Button connect;
    Session session;
    bool demo, connecting, closed;
    int connectionVersion;

    sealed class Session(string key, DashboardData.Account account)
    {
        public readonly string Key = key;
        public readonly DashboardData.Account Account = account;
        public DashboardData.LiveScan Own;
        public DashboardData.LiveScan[] Team = Array.Empty<DashboardData.LiveScan>();
        public DashboardData.LiveTimer Current;
        public List<DashboardData.Row> Rows = new();
        public bool Partial, Loading, Polling;
        public int Project, Scope;
        public DateTimeOffset RetryAt;
        public string RemoteStatus = "Ожидание данных WEEEK";
    }

    sealed record TaskItem(string Label, long Id) { public override string ToString() => Label; }

    public FocusWindow(bool trial)
    {
        Title = trial ? "Фокус · проверка сигнала" : "Фокус";
        Width = 380;
        Height = 455;
        MinWidth = 370;
        MinHeight = 400;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        RequestedThemeVariant = ThemeVariant.Default;
        alertThreshold = trial ? 5000 : 3600000;
        manual = new FocusSession(alertThreshold);

        var root = new Grid { ColumnDefinitions = new ColumnDefinitions("350,*"), Margin = new Thickness(14) };
        var focus = new StackPanel { Spacing = 11, Margin = new Thickness(8, 8, 8, 8) };
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        var glyph = new Canvas { Width = 28, Height = 25 };
        var head = new Avalonia.Controls.Shapes.Ellipse { Width = 10, Height = 10, Fill = Brushes.White };
        Canvas.SetLeft(head, 9);
        glyph.Children.Add(head);
        var shoulders = new Border { Width = 23, Height = 11, CornerRadius = new CornerRadius(8, 8, 4, 4), Background = Brushes.White };
        Canvas.SetLeft(shoulders, 2.5);
        Canvas.SetTop(shoulders, 13);
        glyph.Children.Add(shoulders);
        avatarLabel.Foreground = Brushes.White;
        avatarLabel.HorizontalAlignment = HorizontalAlignment.Center;
        avatarLabel.VerticalAlignment = VerticalAlignment.Center;
        avatar = new Border { Width = 50, Height = 50, CornerRadius = new CornerRadius(25), Child = new Grid { Children = { glyph, avatarLabel } } };
        header.Children.Add(avatar);
        header.Children.Add(title);
        focus.Children.Add(header);
        elapsed.FontWeight = FontWeight.Light;
        focus.Children.Add(elapsed);
        focus.Children.Add(focusStatus);
        focus.Children.Add(taskName);
        start = Button("Начать", StartManual);
        pause = Button("Пауза", () => { Render(); manual.TogglePause(clock.ElapsedMilliseconds); Render(); });
        stop = Button("Завершить", () => { manual.Stop(); Render(); });
        focus.Children.Add(Strip(start, pause, stop));
        focus.Children.Add(Strip(sound, animation));
        focus.Children.Add(useRemote);
        var toggle = Button("Показать WEEEK", () => { });
        focus.Children.Add(toggle);
        root.Children.Add(focus);

        connect = Button("Подключить", () => _ = Connect());
        var disconnect = Button("Отключить", Disconnect);
        var report = Button("Диагностика", () => _ = Diagnostics());
        var sample = Button("Пример", () => { demo = true; RenderTasks(); });
        var refresh = Button("Обновить", () => { demo = false; RenderTasks(); _ = Refresh(); });
        var taskLayout = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        taskLayout.Children.Add(listStatus);
        Grid.SetRow(tasks, 1);
        taskLayout.Children.Add(tasks);
        tabs.Items.Add(new TabItem { Header = "Мои задачи", Content = taskLayout });
        tabs.Items.Add(new TabItem { Header = "Менеджмент" });
        var team = new StackPanel { Spacing = 10, Margin = new Thickness(6) };
        team.Children.Add(Label("Выберите до двух коллег"));
        team.Children.Add(Strip(colleagues[0], colleagues[1]));
        team.Children.Add(teamStatus);
        tabs.Items.Add(new TabItem { Header = "Команда", Content = team });
        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        var settings = new StackPanel { Spacing = 7 };
        settings.Children.Add(tokenField);
        settings.Children.Add(Strip(connect, disconnect, sample));
        settings.Children.Add(connection);
        settings.Children.Add(projects);
        settings.Children.Add(Strip(refresh, report));
        body.Children.Add(settings);
        Grid.SetRow(tabs, 1);
        body.Children.Add(tabs);
        panel = new Border { Child = body, IsVisible = false, Margin = new Thickness(10, 4, 0, 0), Padding = new Thickness(12, 0, 0, 0),
            BorderBrush = Brushes.Gray, BorderThickness = new Thickness(0.5, 0, 0, 0) };
        Grid.SetColumn(panel, 1);
        root.Children.Add(panel);
        Content = root;

        toggle.Click += (_, _) =>
        {
            panel.IsVisible = !panel.IsVisible;
            MinWidth = panel.IsVisible ? 780 : 370;
            Width = panel.IsVisible ? 835 : 380;
            toggle.Content = panel.IsVisible ? "Скрыть WEEEK" : "Показать WEEEK";
            if (panel.IsVisible) _ = Refresh();
        };
        useRemote.IsCheckedChanged += (_, _) => { Render(); _ = Poll(); };
        taskName.TextChanged += (_, _) => Render();
        taskName.KeyDown += (_, e) => { if (e.Key == Key.Enter && start.IsEnabled) StartManual(); };
        tokenField.KeyDown += (_, e) => { if (e.Key == Key.Enter) _ = Connect(); };
        projects.SelectionChanged += (_, _) => { if (session != null) ChangeScope(); };
        foreach (var picker in colleagues)
            picker.SelectionChanged += (_, _) => { if (session != null) ChangeScope(); };
        tabs.SelectionChanged += (_, e) => { if (ReferenceEquals(e.Source, tabs)) SelectTab(taskLayout); };
        display.Tick += (_, _) => Render();
        sync.Tick += (_, _) => { if (panel.IsVisible) _ = Refresh(); };
        live.Tick += (_, _) => _ = Poll();
        Closed += (_, _) => { closed = true; Disconnect(); display.Stop(); sync.Stop(); live.Stop(); };
        display.Start();
        sync.Start();
        live.Start();
        Render();
    }

    static TextBlock Label(string text, int size = 13) => new() { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    static Button Button(string label, Action click)
    {
        var button = new Button { Content = label, CornerRadius = new CornerRadius(8) };
        button.Click += (_, _) => click();
        return button;
    }

    static StackPanel Strip(params Control[] controls)
    {
        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        foreach (var control in controls) strip.Children.Add(control);
        return strip;
    }

    void StartManual()
    {
        if (useRemote.IsChecked == true || string.IsNullOrWhiteSpace(taskName.Text)) return;
        manual.Start(taskName.Text.Trim(), clock.ElapsedMilliseconds);
        taskName.Text = "";
        Render();
    }

    void Render()
    {
        bool remote = useRemote.IsChecked == true;
        var current = remote ? session?.Current : null;
        long ms = remote ? Duration(current) : manual.Elapsed(clock.ElapsedMilliseconds);
        bool due = remote ? current != null && ms >= alertThreshold : manual.Alerted || ms >= alertThreshold && !manual.Paused;
        bool notify = remote ? due && alerted.Add(current.SessionKey) : manual.CheckAlert(clock.ElapsedMilliseconds);
        if (notify && sound.IsChecked == true && OperatingSystem.IsMacOS()) NSBeep();
        title.Text = (remote ? current?.Title : manual.Task) ?? "Нет активной задачи";
        elapsed.Text = Format(ms);
        focusStatus.Text = due ? (alertThreshold == 5000 ? "Проверка сигнала" : "Час фокуса. Пора сделать перерыв.")
            : remote ? session?.RemoteStatus ?? "Подключите WEEEK" : manual.Paused ? "Пауза" : "Ручной режим";
        avatar.Background = due ? Brushes.DarkOrange : Brushes.SlateBlue;
        avatarLabel.Text = due ? (alertThreshold == 5000 ? "5с" : "1ч") : "";
        ((Grid)avatar.Child).Children[0].IsVisible = !due;
        avatar.Opacity = animation.IsChecked == true && ms > 0 && (remote || !manual.Paused)
            ? 0.88 + 0.12 * Math.Cos(clock.Elapsed.TotalSeconds * 2) : 1;
        start.IsEnabled = !remote && !string.IsNullOrWhiteSpace(taskName.Text);
        pause.IsEnabled = stop.IsEnabled = !remote && manual.Task != null;
        taskName.IsEnabled = !remote;
        pause.Content = manual.Paused ? "Продолжить" : "Пауза";
    }

    [DllImport("/System/Library/Frameworks/AppKit.framework/AppKit")]
    static extern void NSBeep();

    static long Duration(DashboardData.LiveTimer timer) => timer == null ? 0 :
        Math.Max(0, DashboardData.CorrectedElapsedMs(DateTimeOffset.UtcNow, timer.Started));
    static string Format(long ms)
    {
        var time = TimeSpan.FromMilliseconds(ms);
        return $"{(long)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}";
    }

    async Task Connect()
    {
        if (connecting || string.IsNullOrWhiteSpace(tokenField.Text)) return;
        string key = tokenField.Text.Trim();
        int version = ++connectionVersion;
        connecting = true;
        connect.IsEnabled = false;
        connection.Text = "Подключение…";
        try
        {
            var account = await Task.Run(() => DashboardData.Login(key));
            if (closed || version != connectionVersion) return;
            Disconnect();
            session = new Session(key, account);
            tokenField.Text = "";
            connection.Text = "WEEEK подключён";
            projects.ItemsSource = new[] { new DashboardData.Project { Name = "Все доступные проекты" } }.Concat(account.Projects);
            projects.SelectedIndex = 0;
            _ = LoadMembers(session);
        }
        catch (Exception ex) { if (!closed && version == connectionVersion) connection.Text = Error(ex); }
        finally { connecting = false; connect.IsEnabled = true; }
    }

    void Disconnect()
    {
        connectionVersion++;
        session = null;
        alerted.Clear();
        demo = false;
        tokenField.Text = "";
        projects.ItemsSource = null;
        foreach (var picker in colleagues) picker.ItemsSource = null;
        useRemote.IsChecked = false;
        connection.Text = "WEEEK не подключён";
        teamStatus.Text = "";
        RenderTasks();
    }

    async Task LoadMembers(Session current)
    {
        try
        {
            var members = await Task.Run(() => DashboardData.FindMembers(current.Key, current.Account.UserId));
            if (session != current) return;
            foreach (var picker in colleagues)
            {
                picker.ItemsSource = new[] { new DashboardData.Member { FullName = "Не выбран" } }.Concat(members);
                picker.SelectedIndex = 0;
            }
        }
        catch (Exception ex) { if (session == current) teamStatus.Text = Error(ex); }
    }

    void ChangeScope()
    {
        var current = session;
        int project = (projects.SelectedItem as DashboardData.Project)?.Id ?? 0;
        if (current.Own == null || current.Project != project)
        {
            current.Scope++;
            current.Project = project;
            current.Own = new DashboardData.LiveScan { ProjectId = project, UserId = current.Account.UserId };
            current.Rows.Clear();
            current.Partial = false;
            current.Current = null;
            current.RemoteStatus = "Ожидание данных WEEEK";
            demo = false;
            RenderTasks();
            _ = Refresh();
        }
        current.Team = colleagues.Select(c => c.SelectedItem as DashboardData.Member)
            .Where(m => !string.IsNullOrEmpty(m?.UserId)).DistinctBy(m => m.UserId)
            .Select(m => DashboardData.ForColleague(m.UserId, project)).ToArray();
        teamStatus.Text = "";
        _ = Poll();
    }

    async Task Refresh()
    {
        var current = session;
        if (current == null || demo || current.Loading) return;
        int scope = current.Scope, project = current.Project;
        current.Loading = true;
        listStatus.Text = "Обновление…";
        try
        {
            var result = await Task.Run(() => {
                var rows = DashboardData.Load(current.Key, current.Account.UserId, project, out bool partial);
                return (rows, partial);
            });
            if (session != current || current.Scope != scope) return;
            (current.Rows, current.Partial) = result;
            RenderTasks();
        }
        catch (Exception ex) { if (session == current && current.Scope == scope) listStatus.Text = Error(ex); }
        finally
        {
            current.Loading = false;
            if (session == current && current.Scope != scope) _ = Refresh();
        }
    }

    async Task Poll()
    {
        var current = session;
        bool own = useRemote.IsChecked == true;
        bool team = panel.IsVisible && tabs.SelectedIndex == 2;
        if (current?.Own == null || current.Polling || DateTimeOffset.UtcNow < current.RetryAt || (!own && !team)) return;
        var scan = current.Own;
        var teamScans = current.Team;
        var names = colleagues.Select(c => c.SelectedItem as DashboardData.Member)
            .Where(m => !string.IsNullOrEmpty(m?.UserId)).DistinctBy(m => m.UserId).Select(m => m.FullName).ToArray();
        current.Polling = true;
        try
        {
            if (own)
            {
                var result = await Task.Run(() => DashboardData.PollLive(current.Key, scan));
                if (session != current || current.Own != scan) return;
                current.Current = result.Timer;
                current.RemoteStatus = Status(result);
                Render();
            }
            if (team && teamScans.Length > 0 && session == current)
            {
                var results = await Task.Run(() => teamScans.Select(s => DashboardData.PollLive(current.Key, s)).ToArray());
                if (session == current && current.Team == teamScans)
                    teamStatus.Text = string.Join("\n\n", results.Select((r, i) => $"{names[i]}\n{(r.Timer == null ? Status(r) : r.Timer.Title + " · " + Format(Duration(r.Timer)))}"));
            }
        }
        catch (Exception ex)
        {
            if (session != current || current.Own != scan) return;
            current.RetryAt = DateTimeOffset.UtcNow.AddSeconds(60);
            current.Current = null;
            current.RemoteStatus = Error(ex);
            if (team) teamStatus.Text = Error(ex);
        }
        finally { current.Polling = false; }
    }

    static string Status(DashboardData.LiveResult result) => result.Timer != null ? "Таймер WEEEK" :
        result.UnknownTime ? "Время старта недоступно" : result.Searching ? "Поиск активного таймера…" : "Нет видимого таймера";
    static string Error(Exception ex) => ex is System.IO.InvalidDataException ? ex.Message : "Не удалось получить данные WEEEK.";

    void SelectTab(Control taskLayout)
    {
        foreach (var item in tabs.Items.OfType<TabItem>().Take(2))
            if (ReferenceEquals(item.Content, taskLayout)) item.Content = null;
        if (tabs.SelectedIndex is 0 or 1)
            ((TabItem)tabs.Items[tabs.SelectedIndex]).Content = taskLayout;
        RenderTasks();
        _ = Poll();
    }

    void RenderTasks()
    {
        var now = DateTime.Today;
        var rows = demo ? new List<DashboardData.Row> {
            new() { Title = "Проверить макеты", Due = now.AddDays(-1), Assigned = true },
            new() { Title = "Подготовить черновик", Due = now, Authored = true },
            new() { Title = "Обновить заметки", Due = now, Assigned = true },
            new() { Title = "Менеджмент проекта", Due = now.AddDays(2), Assigned = true, Management = true },
            new() { Title = "Собрать вопросы", Assigned = true }
        } : session?.Rows ?? new List<DashboardData.Row>();
        string[] groups = { "Просрочено", "Поставил я · сегодня", "Мне · сегодня", "Дальше", "Без срока" };
        var visible = rows.Where(r => tabs.SelectedIndex == 1 ? r.Management : r.IsMine)
            .OrderBy(r => r.Group(now)).ThenBy(r => r.Due)
            .Select(r => new TaskItem($"{groups[r.Group(now)]}  ·  {r.Title}", long.TryParse(r.Id, out long id) ? id : 0)).ToList();
        tasks.ItemsSource = visible;
        listStatus.Text = demo ? "Пример панели" : session == null ? "Подключите WEEEK или откройте пример"
            : session.Partial ? "Показана часть задач" : visible.Count == 0 ? "Нет задач" : $"Задачи: {visible.Count}";
    }

    async Task Diagnostics()
    {
        var current = session;
        var row = tasks.SelectedItem as TaskItem;
        var content = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(14), Text = "Проверка…" };
        var dialog = new Window { Title = "Диагностика WEEEK", Width = 580, Height = 420, Content = content,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var opened = dialog.ShowDialog(this);
        content.Text = await Task.Run(() => {
            var report = DashboardData.CheckNetwork();
            if (current == null) return report;
            try { return report + "\n\n" + (row?.Id > 0
                ? McpProbe.InspectSelected(current.Key, row.Id) : McpProbe.Run(current.Key)); }
            catch (Exception ex) { return report + "\n\n" + Error(ex); }
        });
        await opened;
    }
}
