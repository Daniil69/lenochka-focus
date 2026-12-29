using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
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
    readonly ProgressBar progress = new() { Height = 5, Minimum = 0, Maximum = 1 };
    readonly TextBlock focusStatus = Label("Ручной режим");
    readonly TextBlock connection = Label("WEEEK не подключён");
    readonly TextBlock listStatus = Label("");
    readonly TextBlock teamStatus = Label("");
    readonly CheckBox sound = new() { Content = "Звук", IsChecked = true };
    readonly CheckBox animation = new() { Content = "Анимация", IsChecked = true };
    readonly CheckBox useRemote = new() { Content = "Таймер WEEEK" };
    readonly ComboBox projects = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly ComboBox[] colleagues = { new() { MinWidth = 160 }, new() { MinWidth = 160 } };
    static readonly string[] Groups = { "Просрочено", "Поставил я · сегодня", "Мне · сегодня", "Дальше", "Без срока" };
    readonly ComboBox taskFilter = new() { ItemsSource = new[] { "Все сроки" }.Concat(Groups), SelectedIndex = 0 };
    readonly ListBox tasks = new() { Background = Brushes.Transparent };
    readonly TabControl tabs = new();
    readonly Border panel;
    readonly Border avatar;
    readonly TextBlock avatarLabel = Label("", 18);
    readonly Button start, pause, stop;
    readonly Button connect;
    readonly Button trackTask;
    Session session;
    bool demo, connecting, closed, changingTimer;
    readonly bool trial;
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

    sealed record TaskItem(string Title, long Id, string Group, string Project, string Due, string Role);

    public FocusWindow(bool trial)
    {
        this.trial = trial;
        Title = trial ? "Фокус · проверка сигнала" : "Фокус";
        const double compactMinimum = 370;
        const double wideMinimum = 800;
        double compactWidth = 380, workspaceWidth = 930;
        Width = compactWidth;
        Height = 490;
        MinWidth = compactMinimum;
        MinHeight = 390;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        RequestedThemeVariant = ThemeVariant.Default;
        alertThreshold = trial ? 5000 : 3600000;
        manual = new FocusSession(alertThreshold);

        var root = new Grid { ColumnDefinitions = new ColumnDefinitions("*,0"), Margin = new Thickness(12) };
        var focus = new StackPanel { Spacing = 11 };
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 12 };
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
        title.FontWeight = FontWeight.SemiBold;
        title.MaxLines = 2;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.Bind(ToolTip.TipProperty, new Binding(nameof(TextBlock.Text)) { Source = title });
        header.Children.Add(Help(avatar, "Индикатор фокуса. Меняет цвет при достижении порога напоминания."));
        Grid.SetColumn(title, 1);
        header.Children.Add(title);
        focus.Children.Add(header);
        elapsed.FontWeight = FontWeight.Light;
        elapsed.FontFamily = new FontFamily("Menlo, Consolas, monospace");
        var timerCard = Card(new StackPanel { Spacing = 5, Children = {
            Help(elapsed, "Прошедшее время текущей сессии фокуса."),
            Help(progress, "Прогресс до напоминания о перерыве."),
            Help(focusStatus, "Режим таймера, состояние подключения или напоминание о перерыве.")
        } });
        focus.Children.Add(timerCard);
        focus.Children.Add(Help(taskName, "Введите название задачи и нажмите Enter или «Начать». Поле доступно в ручном режиме."));
        start = Button("Начать", StartManual);
        pause = Button("Пауза", () => { Render(); manual.TogglePause(clock.ElapsedMilliseconds); Render(); });
        stop = Button("Завершить", () => { manual.Stop(); Render(); });
        start.Classes.Add("accent");
        focus.Children.Add(Strip(
            Help(start, "Запустить новую ручную сессию. Сначала введите название задачи."),
            Help(pause, "Приостановить или продолжить текущую ручную сессию."),
            Help(stop, "Завершить ручную сессию и сбросить таймер.")));
        focus.Children.Add(Strip(
            Help(sound, "Подать системный звуковой сигнал после часа фокуса."),
            Help(animation, "Включить мягкую пульсацию аватара во время активной сессии.")));
        focus.Children.Add(Help(useRemote, "Показывать таймер, запущенный в WEEEK под вашим аккаунтом."));
        var toggle = new ToggleButton { Content = "Рабочий стол", CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        focus.Children.Add(Help(toggle, "Открыть задачи, фильтры и таймеры команды WEEEK. Сочетание на Mac: ⌘B."));
        var focusCard = Card(new ScrollViewer { Content = focus });
        root.Children.Add(focusCard);

        connect = Button("Подключить", () => _ = Connect());
        var disconnect = Button("Отключить", Disconnect);
        var report = Button("Диагностика", () => _ = Diagnostics());
        var sample = Button("Пример", () => { demo = true; tabs.SelectedIndex = 0; taskFilter.SelectedIndex = 0; RenderTasks(); });
        var refresh = Button("Обновить", () => { demo = false; RenderTasks(); _ = Refresh(); });
        connect.Classes.Add("accent");
        var taskLayout = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*"), RowSpacing = 7 };
        trackTask = Button("Старт WEEEK", () => _ = ChangeSelectedTimer());
        trackTask.Classes.Add("accent");
        taskLayout.Children.Add(Strip(
            Help(trackTask, "Запустить или остановить ваш таймер WEEEK для выбранной реальной задачи."),
            Help(taskFilter, "Показывать задачи только из выбранной группы по сроку и роли."),
            Help(listStatus, "Количество задач, состояние обновления или предупреждение о частичной загрузке.")));
        var columnLabels = TaskColumns(Label("Задача", 12), Label("Проект", 12), Label("Дедлайн", 12), Label("Роль", 12));
        columnLabels.Opacity = 0.72;
        Grid.SetRow(columnLabels, 1);
        taskLayout.Children.Add(columnLabels);
        tasks.ItemTemplate = new FuncDataTemplate<TaskItem>((item, _) =>
        {
            if (item == null) return null;
            var name = Label(item.Title);
            name.MaxLines = 2;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var project = Label(item.Project, 12);
            project.MaxLines = 2;
            project.TextTrimming = TextTrimming.CharacterEllipsis;
            var row = TaskColumns(name, project, Label(item.Due, 12), Label(item.Role, 12));
            return Help(row, $"{item.Title}\nПроект: {item.Project}\n{item.Group} · {item.Due} · {item.Role}");
        });
        Grid.SetRow(tasks, 2);
        taskLayout.Children.Add(tasks);
        tabs.Items.Add(Help(new TabItem { Header = "Мои задачи", Content = taskLayout }, "Незавершённые задачи, где вы автор или исполнитель."));
        tabs.Items.Add(Help(new TabItem { Header = "Менеджмент" }, "Доступные задачи с названием «Менеджмент проекта»."));
        var team = new StackPanel { Spacing = 10, Margin = new Thickness(6) };
        team.Children.Add(Label("Выберите до двух коллег"));
        team.Children.Add(Strip(
            Help(colleagues[0], "Первый коллега для просмотра доступного таймера."),
            Help(colleagues[1], "Второй коллега для просмотра доступного таймера.")));
        team.Children.Add(Help(teamStatus, "Видимый таймер или состояние поиска. Доступ к данным зависит от WEEEK."));
        tabs.Items.Add(Help(new TabItem { Header = "Команда", Content = team }, "Таймеры двух выбранных коллег."));
        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 9 };
        var settings = new StackPanel { Spacing = 7 };
        var heading = Label("Рабочий стол", 23);
        heading.FontWeight = FontWeight.SemiBold;
        settings.Children.Add(heading);
        settings.Children.Add(Help(tokenField, "Ключ из настроек API пространства WEEEK. Хранится в памяти текущего сеанса."));
        settings.Children.Add(Strip(
            Help(connect, "Подключить пространство по введённому ключу."),
            Help(disconnect, "Очистить ключ и задачи текущего сеанса."),
            Help(sample, "Показать вымышленные задачи для знакомства с панелью.")));
        settings.Children.Add(Help(connection, "Состояние подключения к API WEEEK."));
        settings.Children.Add(Help(projects, "Ограничить задачи и поиск таймеров выбранным проектом."));
        settings.Children.Add(Strip(
            Help(refresh, "Обновить список задач WEEEK или выйти из примера."),
            Help(report, "Проверить сеть и MCP. Если выделена реальная задача, показать структуру её таймера.")));
        body.Children.Add(settings);
        Grid.SetRow(tabs, 1);
        body.Children.Add(tabs);
        panel = Card(body);
        panel.IsVisible = false;
        panel.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(panel, 1);
        root.Children.Add(panel);
        Content = root;

        void ApplyTheme()
        {
            bool dark = ActualThemeVariant == ThemeVariant.Dark;
            focusCard.Background = panel.Background = new SolidColorBrush(Color.Parse(dark ? "#20242D" : "#FAFBFE"));
            focusCard.BorderBrush = panel.BorderBrush = new SolidColorBrush(Color.Parse(dark ? "#414753" : "#DCE2ED"));
            timerCard.Background = new SolidColorBrush(Color.Parse(dark ? "#292F3D" : "#EEF2FA"));
            timerCard.BorderBrush = Brushes.Transparent;
        }
        ActualThemeVariantChanged += (_, _) => ApplyTheme();
        ApplyTheme();

        toggle.IsCheckedChanged += (_, _) =>
        {
            bool show = toggle.IsChecked == true;
            if (show) compactWidth = Width;
            else workspaceWidth = Width;
            var screen = Screens.ScreenFromWindow(this);
            double available = screen == null ? double.PositiveInfinity : screen.WorkingArea.Width / screen.Scaling;
            double target = Math.Min(show ? workspaceWidth : compactWidth, available);
            MinWidth = Math.Min(show ? wideMinimum : compactMinimum, target);
            root.ColumnDefinitions[0].Width = show ? new GridLength(Math.Min(344, target * 0.43)) : GridLength.Star;
            root.ColumnDefinitions[1].Width = show ? GridLength.Star : new GridLength(0);
            panel.IsVisible = show;
            Width = target;
            if (show && screen != null)
            {
                int rightmost = screen.WorkingArea.Right - (int)Math.Ceiling(target * screen.Scaling);
                if (Position.X > rightmost)
                    Position = new PixelPoint(Math.Max(screen.WorkingArea.X, rightmost), Position.Y);
            }
            toggle.Content = show ? "Свернуть рабочий стол" : "Рабочий стол";
            ToolTip.SetTip(toggle, show ? "Скрыть правую панель. Таймер продолжит работу."
                : "Открыть задачи, фильтры и таймеры команды WEEEK. Сочетание на Mac: ⌘B.");
            if (!show) return;
            _ = Refresh();
            _ = Poll();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.B || e.KeyModifiers != (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control)) return;
            toggle.IsChecked = toggle.IsChecked != true;
            e.Handled = true;
        };
        taskFilter.SelectionChanged += (_, _) => RenderTasks();
        tasks.SelectionChanged += (_, _) => UpdateTrackingButton();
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
        RenderTasks();
    }

    static T Help<T>(T control, string text) where T : Control
    {
        ToolTip.SetTip(control, new TextBlock { Text = text, MaxWidth = 320, TextWrapping = TextWrapping.Wrap });
        ToolTip.SetShowOnDisabled(control, true);
        return control;
    }

    static Border Card(Control child) => new()
    {
        Child = child, Padding = new Thickness(14), CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1)
    };

    static Grid TaskColumns(Control task, Control project, Control due, Control role)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("1.45*,*,76,86"), ColumnSpacing = 7, Margin = new Thickness(6, 3) };
        Grid.SetColumn(project, 1);
        Grid.SetColumn(due, 2);
        Grid.SetColumn(role, 3);
        row.Children.Add(task);
        row.Children.Add(project);
        row.Children.Add(due);
        row.Children.Add(role);
        return row;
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
        progress.Value = Math.Clamp((double)ms / alertThreshold, 0, 1);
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
        DashboardData.ElapsedMs(DateTimeOffset.UtcNow, timer.Started);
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
        if (changingTimer || current?.Own == null || current.Polling || DateTimeOffset.UtcNow < current.RetryAt || (!own && !team)) return;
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
                if (session != current || current.Own != scan || changingTimer) return;
                if (result.Timer != null || scan.KnownTask == 0) current.Current = result.Timer;
                current.RemoteStatus = Status(result);
                UpdateTrackingButton();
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
            if (own) current.Current = null;
            current.RemoteStatus = Error(ex);
            UpdateTrackingButton();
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
            new() { ProjectIds = new[] { 1 }, Title = "Проверить макеты", Due = now.AddDays(-1), Assigned = true },
            new() { ProjectIds = new[] { 2 }, Title = "Подготовить черновик", Due = now, Authored = true },
            new() { ProjectIds = new[] { 1 }, Title = "Обновить заметки", Due = now, Assigned = true },
            new() { ProjectIds = new[] { 1, 2 }, Title = "Менеджмент проекта", Due = now.AddDays(2), Assigned = true, Management = true },
            new() { ProjectIds = new[] { 1 }, Title = "Собрать вопросы", Assigned = true }
        } : session?.Rows ?? new List<DashboardData.Row>();
        var catalog = demo ? DashboardData.ExampleProjects : session?.Account.Projects;
        int group = taskFilter.SelectedIndex - 1;
        var selected = tasks.SelectedItem as TaskItem;
        var visible = rows.Where(r => (tabs.SelectedIndex == 1 ? r.Management : r.IsMine) && (group < 0 || r.Group(now) == group))
            .OrderBy(r => r.Group(now)).ThenBy(r => r.Due)
            .Select(r => new TaskItem(r.Title, long.TryParse(r.Id, out long id) ? id : 0,
                Groups[r.Group(now)], DashboardData.ProjectCaption(r, catalog), r.Due?.ToString("dd.MM.yyyy") ?? "Без срока",
                r.Authored && r.Assigned ? "Автор / мне" : r.Authored ? "Автор" : r.Assigned ? "Исполнитель" : "Общая")).ToList();
        tasks.ItemsSource = visible;
        if (selected?.Id > 0) tasks.SelectedItem = visible.Find(item => item.Id == selected.Id);
        UpdateTrackingButton();
        listStatus.Text = demo ? "Пример панели" : session == null ? "Подключите WEEEK или откройте пример"
            : session.Partial ? "Показана часть задач" : visible.Count == 0 ? "Нет задач" : $"Задачи: {visible.Count}";
    }

    void UpdateTrackingButton()
    {
        if (trackTask == null) return;
        var row = tasks.SelectedItem as TaskItem;
        trackTask.IsEnabled = !trial && !changingTimer && !demo && session != null && row?.Id > 0;
        trackTask.Content = row?.Id > 0 && session?.Current?.TaskId == row.Id ? "Стоп WEEEK" : "Старт WEEEK";
    }

    async Task ChangeSelectedTimer()
    {
        var current = session;
        if (!trackTask.IsEnabled || current == null || tasks.SelectedItem is not TaskItem row) return;
        bool startTimer = current.Current?.TaskId != row.Id;
        if (startTimer && current.Current != null)
        {
            connection.Text = "Сначала остановите текущий таймер WEEEK.";
            return;
        }

        changingTimer = true;
        UpdateTrackingButton();
        connection.Text = startTimer ? "Запускаю таймер WEEEK…" : "Останавливаю таймер WEEEK…";
        try
        {
            var timer = await Task.Run(() => DashboardData.ChangeTimer(current.Key, current.Account.UserId, row.Id, row.Title, startTimer));
            if (session != current) return;
            current.Own = new DashboardData.LiveScan { ProjectId = current.Project, UserId = current.Account.UserId,
                KnownTask = timer?.TaskId ?? 0, WaitingForStartUntil = DateTimeOffset.UtcNow.AddSeconds(24) };
            current.Current = timer;
            current.RetryAt = default;
            current.RemoteStatus = startTimer ? "Таймер WEEEK" : "Таймер WEEEK остановлен";
            useRemote.IsChecked = true;
            connection.Text = startTimer ? "Таймер WEEEK запущен." : "Таймер WEEEK остановлен.";
            Render();
        }
        catch (Exception ex) { if (session == current) connection.Text = Error(ex); }
        finally
        {
            changingTimer = false;
            UpdateTrackingButton();
            _ = Poll();
        }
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
