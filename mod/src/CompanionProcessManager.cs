using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using BepInEx.Logging;

namespace StationeersAiMod
{
    public class CompanionProcessManager
    {
        private Process _process;
        private IntPtr _jobHandle = IntPtr.Zero;
        private ManualLogSource _log;

        private const int JobObjectExtendedLimitInformation = 9;
        private const uint JobObjectLimitKillOnJobClose = 0x00002000;

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public IntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetInformationJobObject(
            IntPtr hJob,
            int infoType,
            ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpJobObjectInfo,
            uint cbJobObjectInfoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        public void StartIfNeeded(string companionUrl, string configuredPath, string pluginDir, ManualLogSource log)
        {
            _log = log;

            if (!Uri.TryCreate(companionUrl, UriKind.Absolute, out var uri))
            {
                log.LogWarning($"Auto-start skipped: CompanionUrl '{companionUrl}' is not a valid URL.");
                return;
            }

            if (!string.Equals(uri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase))
            {
                log.LogInfo($"Auto-start skipped: CompanionUrl host '{uri.Host}' is not localhost.");
                return;
            }

            int port = uri.IsDefaultPort ? 8765 : uri.Port;
            if (IsPortListening("127.0.0.1", port))
            {
                log.LogInfo($"Companion already listening on 127.0.0.1:{port}; reusing existing process.");
                return;
            }

            string exePath = !string.IsNullOrWhiteSpace(configuredPath)
                ? configuredPath.Trim()
                : Path.Combine(pluginDir, "stationeers-ai.exe");

            if (!File.Exists(exePath))
            {
                log.LogWarning($"Auto-start skipped: companion executable not found at '{exePath}'.");
                return;
            }

            string pediaPath = Path.Combine(pluginDir, "stationpedia.json");
            string scriptsDirArg = "";
            try
            {
                var scriptsDir = StationSaveUtils.GetSavePathScriptsSubDir();
                if (scriptsDir != null && !string.IsNullOrWhiteSpace(scriptsDir.FullName))
                {
                    scriptsDirArg = $" --scripts-dir \"{scriptsDir.FullName}\"";
                }
            }
            catch
            {
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = $"serve --host 127.0.0.1 --port {port} --stationpedia-file \"{pediaPath}\"{scriptsDirArg}",
                WorkingDirectory = pluginDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            };

            try
            {
                _process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
                _process.ErrorDataReceived += (sender, args) =>
                {
                    if (!string.IsNullOrWhiteSpace(args.Data))
                    {
                        _log?.LogWarning($"[companion] {args.Data}");
                    }
                };
                _process.Start();
                _process.BeginErrorReadLine();
                AttachKillOnCloseJob(_process, log);
                log.LogInfo($"Started companion process (pid {_process.Id}): {exePath}");
            }
            catch (Exception e)
            {
                log.LogError($"Failed to start companion executable '{exePath}': {e.Message}");
                _process = null;
            }
        }

        private void AttachKillOnCloseJob(Process process, ManualLogSource log)
        {
            try
            {
                IntPtr job = CreateJobObject(IntPtr.Zero, null);
                if (job == IntPtr.Zero)
                {
                    log?.LogWarning($"CreateJobObject failed (win32 error {Marshal.GetLastWin32Error()}).");
                    return;
                }

                var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
                {
                    BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
                    {
                        LimitFlags = JobObjectLimitKillOnJobClose
                    }
                };

                uint length = (uint)Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
                if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref info, length))
                {
                    log?.LogWarning($"SetInformationJobObject failed (win32 error {Marshal.GetLastWin32Error()}).");
                    CloseHandle(job);
                    return;
                }

                if (!AssignProcessToJobObject(job, process.Handle))
                {
                    log?.LogWarning($"AssignProcessToJobObject failed (win32 error {Marshal.GetLastWin32Error()}).");
                    CloseHandle(job);
                    return;
                }

                _jobHandle = job;
            }
            catch (Exception e)
            {
                log?.LogWarning($"Could not attach kill-on-close Job Object: {e.Message}");
            }
        }

        public void Stop()
        {
            if (_process != null)
            {
                try
                {
                    if (!_process.HasExited)
                    {
                        _process.Kill();
                        _process.WaitForExit(2000);
                        _log?.LogInfo("Stopped companion process.");
                    }
                }
                catch (Exception e)
                {
                    _log?.LogWarning($"Error stopping companion process: {e.Message}");
                }
                finally
                {
                    _process.Dispose();
                    _process = null;
                }
            }

            if (_jobHandle != IntPtr.Zero)
            {
                try
                {
                    CloseHandle(_jobHandle);
                }
                catch
                {
                }
                finally
                {
                    _jobHandle = IntPtr.Zero;
                }
            }
        }

        private static bool IsPortListening(string host, int port)
        {
            try
            {
                using (var client = new TcpClient())
                {
                    var result = client.BeginConnect(host, port, null, null);
                    bool connected = result.AsyncWaitHandle.WaitOne(TimeSpan.FromMilliseconds(150));
                    if (!connected) return false;
                    client.EndConnect(result);
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }
    }
}
