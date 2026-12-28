using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.ServiceProcess;

namespace SystemMania;

/// <summary>
/// The background Windows service. It only keeps the timetable: when a job is due it starts a
/// windowless copy of System Mania in the signed-in user's session (with that user's ordinary
/// rights) to do the work, so results land in the user's own data and notifications can be seen.
/// </summary>
public class ManiaService : ServiceBase
{
    public const string Name = "SystemManiaService";
    public const string Switch = "--service";

    private static readonly TimeSpan SettleTime = TimeSpan.FromMinutes(5);   // let Windows finish starting
    private static readonly TimeSpan JobTimeout = TimeSpan.FromMinutes(20);
    private static readonly TimeSpan GoneFor = TimeSpan.FromMinutes(30);     // app missing this long = uninstalled

    private readonly ManualResetEventSlim _stop = new();
    private Thread? _worker;
    private DateTime? _appMissingSince;

    public ManiaService()
    {
        ServiceName = Name;
        CanStop = true;
        CanShutdown = true;
    }

    protected override void OnStart(string[] args)
    {
        _stop.Reset();
        _worker = new Thread(Loop) { IsBackground = true, Name = "System Mania timetable" };
        _worker.Start();
    }

    protected override void OnStop()
    {
        _stop.Set();
        _worker?.Join(TimeSpan.FromSeconds(10));
    }

    protected override void OnShutdown() => _stop.Set();

    private void Loop()
    {
        Log("Service started.");
        var started = DateTime.UtcNow;
        while (!_stop.Wait(TimeSpan.FromSeconds(60)))
        {
            try
            {
                if (DateTime.UtcNow - started < SettleTime) continue;
                if (Tick()) return;
            }
            catch (Exception ex)
            {
                Log("Problem: " + ex.Message);
            }
        }
        Log("Service stopped.");
    }

    /// <summary>One look at the timetable. Returns true when the service has removed itself.</summary>
    private bool Tick()
    {
        var settings = BackgroundSettings.Load();

        // If the app this service belongs to has been uninstalled, go too.
        if (settings.AppPath.Length > 0 && !File.Exists(settings.AppPath))
        {
            _appMissingSince ??= DateTime.UtcNow;
            if (DateTime.UtcNow - _appMissingSince > GoneFor)
            {
                RemoveSelf();
                return true;
            }
        }
        else _appMissingSince = null;

        if (!settings.AnyEnabled) return false;
        var state = BackgroundState.Load();
        foreach (var job in new[] { BackgroundSettings.Drivers, BackgroundSettings.Disks, BackgroundSettings.Benchmark })
        {
            if (_stop.IsSet) break;
            if (!state.IsDue(job, settings, DateTime.Now)) continue;
            // Speed measurements on battery are not comparable with the rest: wait for mains power.
            if (job != BackgroundSettings.Drivers && Benchmarks.OnBattery) continue;
            if (ActiveSession() is not uint session) continue; // nobody signed in: try again next minute

            string result;
            try
            {
                result = RunInSession(session, job);
            }
            catch (Exception ex)
            {
                result = "Could not start: " + ex.Message;
            }
            Log($"{job}: {result}");
            state = BackgroundState.Load();
            state.LastRunUtc[job] = DateTime.UtcNow;
            state.LastResult[job] = result;
            state.Save();
        }
        return false;
    }

    private static void Log(string line)
    {
        try
        {
            Directory.CreateDirectory(BackgroundSettings.Folder);
            var file = new FileInfo(BackgroundSettings.LogPath);
            if (file.Exists && file.Length > 200_000) file.Delete();
            File.AppendAllText(file.FullName, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}{Environment.NewLine}");
        }
        catch (Exception) { }
    }

    /// <summary>Deletes the service and its files once the app has gone.</summary>
    private void RemoveSelf()
    {
        Log("System Mania is no longer installed; removing the background service.");
        Tool.Run("sc.exe", "delete", Name);
        string folder = AppContext.BaseDirectory.TrimEnd('\\');
        try
        {
            // The files are in use until this process ends, so a short-lived helper removes them.
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                $"/c ping -n 8 127.0.0.1 >nul & rmdir /s /q \"{folder}\" & rmdir /s /q \"{BackgroundSettings.Folder}\"")
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory,
            });
        }
        catch (Exception) { }
        Stop();
    }

    // ---------- Starting the work in the user's session ----------

    private const uint InfiniteWait = 0xFFFFFFFF, WaitTimeout = 0x102;
    private const int WtsActive = 0, TokenPrimary = 1, SecurityImpersonation = 2;
    private const uint CreateUnicodeEnvironment = 0x400, CreateNoWindow = 0x08000000, MaximumAllowed = 0x02000000;

    [StructLayout(LayoutKind.Sequential)]
    private struct SessionInfo
    {
        public uint SessionId;
        public IntPtr StationName;
        public int State;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int cb;
        public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr hProcess, hThread;
        public uint dwProcessId, dwThreadId;
    }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSEnumerateSessionsW(IntPtr server, int reserved, int version, out IntPtr sessions, out int count);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSQueryUserToken(uint session, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attributes, int impersonation, int type, out IntPtr duplicate);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool CreateEnvironmentBlock(out IntPtr environment, IntPtr token, bool inherit);

    [DllImport("userenv.dll")]
    private static extern bool DestroyEnvironmentBlock(IntPtr environment);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessAsUserW(IntPtr token, string? application, System.Text.StringBuilder commandLine,
        IntPtr processAttributes, IntPtr threadAttributes, bool inherit, uint flags, IntPtr environment,
        string? directory, ref StartupInfo startup, out ProcessInformation information);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(IntPtr process, out uint code);

    [DllImport("kernel32.dll")]
    private static extern bool TerminateProcess(IntPtr process, uint code);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>The session of the person using the PC now, or null when nobody is signed in.</summary>
    private static uint? ActiveSession()
    {
        if (!WTSEnumerateSessionsW(IntPtr.Zero, 0, 1, out var sessions, out int count)) return null;
        try
        {
            int size = Marshal.SizeOf<SessionInfo>();
            for (int i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<SessionInfo>(sessions + i * size);
                if (info.State == WtsActive && info.SessionId != 0) return info.SessionId;
            }
        }
        finally
        {
            WTSFreeMemory(sessions);
        }
        return null;
    }

    /// <summary>Runs one job as the user of that session and waits for it. Returns how it went.</summary>
    private string RunInSession(uint session, string job)
    {
        if (!WTSQueryUserToken(session, out var userToken)) throw new Win32Exception(Marshal.GetLastWin32Error());
        IntPtr token = IntPtr.Zero, environment = IntPtr.Zero;
        var process = new ProcessInformation();
        try
        {
            if (!DuplicateTokenEx(userToken, MaximumAllowed, IntPtr.Zero, SecurityImpersonation, TokenPrimary, out token))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!CreateEnvironmentBlock(out environment, token, false)) environment = IntPtr.Zero;

            string exe = Environment.ProcessPath!;
            var command = new System.Text.StringBuilder($"\"{exe}\" {Program.NoAdminSwitch} {BackgroundJobs.Switch} {job}");
            var startup = new StartupInfo { cb = Marshal.SizeOf<StartupInfo>(), lpDesktop = @"winsta0\default" };
            if (!CreateProcessAsUserW(token, null, command, IntPtr.Zero, IntPtr.Zero, false,
                    CreateUnicodeEnvironment | CreateNoWindow, environment, Path.GetDirectoryName(exe), ref startup, out process))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            var clock = Stopwatch.StartNew();
            while (WaitForSingleObject(process.hProcess, 2000) == WaitTimeout)
            {
                if (_stop.IsSet || clock.Elapsed > JobTimeout)
                {
                    TerminateProcess(process.hProcess, 99);
                    return _stop.IsSet ? "Stopped because the service was stopping" : "Stopped after taking too long";
                }
            }
            GetExitCodeProcess(process.hProcess, out uint code);
            return code == 0 ? "Completed" : "Failed (see background-log.txt in the user's SystemManiaData folder)";
        }
        finally
        {
            if (process.hThread != IntPtr.Zero) CloseHandle(process.hThread);
            if (process.hProcess != IntPtr.Zero) CloseHandle(process.hProcess);
            if (environment != IntPtr.Zero) DestroyEnvironmentBlock(environment);
            if (token != IntPtr.Zero) CloseHandle(token);
            CloseHandle(userToken);
        }
    }
}
