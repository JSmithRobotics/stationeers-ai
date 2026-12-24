using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using BepInEx.Logging;

namespace StationeersAiMod
{
    public class CompanionProcessManager
    {
        private Process _process;
        private ManualLogSource _log;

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
            var startInfo = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = $"serve --host 127.0.0.1 --port {port} --stationpedia-file \"{pediaPath}\"",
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
                log.LogInfo($"Started companion process (pid {_process.Id}): {exePath}");
            }
            catch (Exception e)
            {
                log.LogError($"Failed to start companion executable '{exePath}': {e.Message}");
                _process = null;
            }
        }

        public void Stop()
        {
            if (_process == null) return;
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
