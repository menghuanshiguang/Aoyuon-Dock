using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.UI.Xaml;

namespace DockApp;

public partial class App : Application
{
    private Window? _window;
    private static Mutex? _mutex;
    private static readonly object LogLock = new();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? className, string? windowName);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    internal static void Log(string message)
    {
        try
        {
            lock (LogLock)
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AoyuonDock");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "dockapp.log"),
                    $"{DateTime.Now:HH:mm:ss.fff} {message}\r\n");
            }
        }
        catch
        {
        }
    }

    internal static void RestoreTaskbar()
    {
        try
        {
            var tray = FindWindow("Shell_TrayWnd", null);
            if (tray != IntPtr.Zero)
            {
                ShowWindow(tray, 9);
                ShowWindow(tray, 5);
            }
        }
        catch
        {
        }
    }

    private static void CaptureBackdrop()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "backdrop.png");

            var tray = FindWindow("Shell_TrayWnd", null);
            if (tray != IntPtr.Zero) ShowWindow(tray, 0);
            Thread.Sleep(220);

            using var bitmap = new Bitmap(1284, 96);
            using var graphics = Graphics.FromImage(bitmap);
            graphics.CopyFromScreen(638, 1338, 0, 0, new Size(1284, 96));
            Log("backdrop copied");
            var temp = path + ".new";
            using (var memory = new MemoryStream())
            {
                bitmap.Save(memory, ImageFormat.Png);
                File.WriteAllBytes(temp, memory.ToArray());
            }
            Log("backdrop saved temp");
            File.Move(temp, path, true);
            Log("backdrop captured: " + path);
        }
        catch (Exception ex)
        {
            Log("backdrop capture failed: " + ex.Message);
        }
    }

    public App()
    {
        Log("App ctor");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log("AppDomain unhandled: " + e.ExceptionObject);
            RestoreTaskbar();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => RestoreTaskbar();
        UnhandledException += (_, e) =>
        {
            Log("Xaml unhandled: " + e.Exception);
            e.Handled = true;
        };
        InitializeComponent();
        Log("App InitializeComponent done");
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Log("OnLaunched enter");

        _mutex = new Mutex(true, "AoyuonDock.SingleInstance", out var created);
        if (!created)
        {
            Log("second instance; exiting");
            Environment.Exit(0);
            return;
        }

        try
        {
            _window = new MainWindow();
            Log("MainWindow created");
            _window.Activate();
            Log("MainWindow activated");
        }
        catch (Exception ex)
        {
            Log("OnLaunched exception: " + ex.ToString());
            RestoreTaskbar();
            throw;
        }
    }
}
