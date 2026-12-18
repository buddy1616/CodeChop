using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Themes.Fluent;
using CODE.Compiler;

namespace CODE.IDE;

class App : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        Styles.Add(new StyleInclude(new Uri("avares://CODE.IDE/"))
        {
            Source = new Uri("avares://AvaloniaEdit/Themes/Fluent/AvaloniaEdit.xaml")
        });
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            desktop.MainWindow = window;
            if (desktop.Args is [var file]) window.Open(Path.GetFullPath(file));
        }
        base.OnFrameworkInitializationCompleted();
    }

    [STAThread]
    static void Main(string[] args)
    {
        var builder = AppBuilder.Configure<App>();
        if (args is ["--smoke"])
        {
            builder.UseHeadless(new AvaloniaHeadlessPlatformOptions()).SetupWithoutStarting();
            var root = Directory.CreateTempSubdirectory().FullName;
            try
            {
                var window = new MainWindow(false);
                window.Show();
                var solution = Project.Create(Path.Combine(root, "Smoke.codeproj"), false);
                window.Open(solution);
                window.Edit(Path.Combine(root, "Program.code")).Text = Project.Template.Replace("World", "IDE");
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                var test = window.VerifyRun("Hello, IDE!");
                void Wait(Task task)
                {
                    while (!task.IsCompleted)
                    {
                        timeout.Token.ThrowIfCancellationRequested();
                        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                        Thread.Sleep(10);
                    }
                    task.GetAwaiter().GetResult();
                }
                Wait(test);
                window.Open(Project.Create(Path.Combine(root, "Free", "Demo.codeproj"), true));
                Wait(window.VerifyRun("Hello, World!"));
                var slnx = Path.Combine(root, "Demo.slnx");
                var cs = Path.Combine(root, "Program.cs");
                File.WriteAllText(slnx, """<Solution><Project Path="Demo.csproj" /></Solution>""");
                File.WriteAllText(Path.Combine(root, "Demo.csproj"),
                    """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup></Project>""");
                File.WriteAllText(cs, "System.Console.WriteLine(1);");
                window.Open(slnx);
                window.Edit(cs).Text = "System.Console.WriteLine(42);";
                Wait(window.VerifyRun("42"));
                window.Close();
                Console.WriteLine("PASS Avalonia editor, Standard, Freeball and C# solution run");
            }
            finally { Directory.Delete(root, true); }
            return;
        }
        builder.UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }
}
