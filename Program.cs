using System;
using System.Windows;
using System.Threading;
using System.Runtime.InteropServices;

namespace PulseRoute;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--verify-install")
        {
            var settings = new SettingsStore().Load();
            System.IO.File.WriteAllText(args[1], System.Text.Json.JsonSerializer.Serialize(new { version = typeof(Program).Assembly.GetName().Version?.ToString(3), settings }, RemoteWire.Json)); return;
        }
        using var instance = new Mutex(true, @"Local\OkiemTestera.VARMixer", out var first);
        if (!first) { var handle = FindWindow(null, "VAR Mixer"); if (handle != IntPtr.Zero) { ShowWindow(handle, 9); SetForegroundWindow(handle); } return; }
        static void Log(Exception ex)
        {
            try { System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PulseRoute-startup.log"), $"{DateTime.Now:O}\n{ex}\n\n"); } catch { }
        }
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception ex) Log(ex); };
        app.DispatcherUnhandledException += (_, e) =>
        {
            System.Diagnostics.Trace.WriteLine(e.Exception);
            Log(e.Exception);
            e.Handled = true;
        };
        try
        {
            var window = new MainWindow();
            app.Run(window);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine(ex);
            Log(ex);
            MessageBox.Show("VAR Mixer nie może uruchomić interfejsu.\n\n" + ex.Message, "VAR Mixer", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? className, string title);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
}
