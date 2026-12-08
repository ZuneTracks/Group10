using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Security.ExchangeActiveSyncProvisioning;
using Windows.Storage;
using Windows.System.Profile;
using Windows.UI.Xaml;

namespace Group10
{
    public static class Diagnostics
    {
        public const string FileName = "diagnostics.log";
        private const string PendingCrashKey = "Diagnostics.PendingCrash";
        private const long MaximumLogBytes = 256 * 1024;
        private static readonly object Gate = new object();

        public static string LogPath
        {
            get { return Path.Combine(ApplicationData.Current.LocalFolder.Path, FileName); }
        }

        public static bool HasPendingCrash
        {
            get
            {
                var value = ApplicationData.Current.LocalSettings.Values[PendingCrashKey];
                return value is bool && (bool)value;
            }
        }

        public static void Initialize(Application application)
        {
            application.UnhandledException += (sender, e) =>
            {
                Write("CRASH", "Unhandled exception: " + e.Message, e.Exception);
                ApplicationData.Current.LocalSettings.Values[PendingCrashKey] = true;
            };
            TaskScheduler.UnobservedTaskException += (sender, e) =>
            {
                Write("ERROR", "Unobserved task exception", e.Exception);
                e.SetObserved();
            };
            Write("INFO", "Launch " + DescribeEnvironment(), null);
        }

        public static void Info(string message)
        {
            Write("INFO", message, null);
        }

        public static void Error(string context, Exception exception)
        {
            Write("ERROR", context, exception);
        }

        public static string ReadLog()
        {
            lock (Gate)
            {
                return File.Exists(LogPath) ? File.ReadAllText(LogPath) : string.Empty;
            }
        }

        public static void AcknowledgeCrash()
        {
            ApplicationData.Current.LocalSettings.Values[PendingCrashKey] = false;
        }

        public static void Clear()
        {
            lock (Gate)
            {
                if (File.Exists(LogPath)) File.Delete(LogPath);
            }
            AcknowledgeCrash();
        }

        private static void Write(string level, string message, Exception exception)
        {
            try
            {
                var entry = new StringBuilder();
                entry.Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture));
                entry.Append(" [").Append(level).Append("] ").AppendLine(message);
                if (exception != null) entry.AppendLine(exception.ToString());

                lock (Gate)
                {
                    TrimIfNeeded();
                    File.AppendAllText(LogPath, entry.ToString());
                }
            }
            catch
            {
                // Diagnostics must never become a second source of crashes.
            }
        }

        private static void TrimIfNeeded()
        {
            var file = new FileInfo(LogPath);
            if (!file.Exists || file.Length < MaximumLogBytes) return;
            var text = File.ReadAllText(LogPath);
            File.WriteAllText(LogPath, "[log trimmed]" + Environment.NewLine + text.Substring(text.Length / 2));
        }

        private static string DescribeEnvironment()
        {
            var version = Package.Current.Id.Version;
            var device = new EasClientDeviceInformation();
            var osBuild = ulong.Parse(AnalyticsInfo.VersionInfo.DeviceFamilyVersion, CultureInfo.InvariantCulture);
            return string.Format(
                CultureInfo.InvariantCulture,
                "Group10 {0}.{1}.{2}.{3}; {4} {5}.{6}.{7}.{8}; {9} {10}",
                version.Major, version.Minor, version.Build, version.Revision,
                AnalyticsInfo.VersionInfo.DeviceFamily,
                (osBuild >> 48) & 0xFFFF, (osBuild >> 32) & 0xFFFF, (osBuild >> 16) & 0xFFFF, osBuild & 0xFFFF,
                device.SystemManufacturer, device.SystemProductName);
        }
    }
}
