using System;
using System.IO;
using System.Threading.Tasks;
using Serilog;
using UIKit;

namespace Ohrbob.App.iOS;

public class Application
{
    // This is the main entry point of the application.
    static void Main(string[] args)
    {
        string logPath;
        try
        {
            var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            var logDirectory = Path.Combine(documents, "logs");
            Directory.CreateDirectory(logDirectory);
            logPath = Path.Combine(logDirectory, "ios-app.log");
        }
        catch
        {
            logPath = Path.Combine(Path.GetTempPath(), "ohrbob-ios.log");
        }

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}")
            .WriteTo.File(logPath, outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}", shared: true)
            .CreateLogger();
        SoundFlow.Utils.Log.OnLog += entry =>
            Log.Warning("SoundFlow {Caller} ({Level}): {Message}", entry.Caller, entry.Level, entry.Message);

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log.Fatal(e.ExceptionObject as Exception, "Unhandled exception");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error(e.Exception, "Unobserved task exception");
            e.SetObserved();
        };

        try
        {
            Log.Information("Starting Ohrbob on iOS (log: {LogPath})", logPath);
            // if you want to use a different Application Delegate class from "AppDelegate"
            // you can specify it here.
            UIApplication.Main(args, null, typeof(AppDelegate));
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Fatal startup error");
            throw;
        }
        finally
        {
            Log.CloseAndFlush();
        }
    }
}
