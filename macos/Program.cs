using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;

sealed class FocusApp : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new FocusWindow(desktop.Args?.Contains("--test-alert") == true);
        base.OnFrameworkInitializationCompleted();
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains("--self-test"))
        {
            foreach (var test in new Func<int>[] { DashboardData.SelfTest, DashboardData.RemoteFocusTest,
                DashboardData.TeamFocusTest, McpProbe.SelfTest, McpProbe.InspectSelfTest })
            {
                int result = test();
                Console.WriteLine($"{test.Method.Name}: {result}");
                if (result != 0) return result;
            }
            return 0;
        }

        return AppBuilder.Configure<FocusApp>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }
}
