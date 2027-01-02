using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;

namespace LanWebcam.VirtualCamera
{
    /// <summary>One Android device reported by adb.</summary>
    public sealed class ScrcpyDevice
    {
        public string Serial;
        public string Model;
        public string State;

        public string Display
        {
            get
            {
                if (string.IsNullOrEmpty(Model)) return Serial;
                return Model + " (" + Serial + ")";
            }
        }
    }

    /// <summary>
    /// Runs scrcpy for a USB-connected Android phone and puts its window inside
    /// a host control. scrcpy (https://github.com/Genymobile/scrcpy) is bundled
    /// in the "scrcpy" folder next to the program.
    /// </summary>
    public sealed class ScrcpyController : IDisposable
    {
        private const string WindowTitle = "LanToolsScrcpy";
        private readonly string _scrcpyDir;
        private Process _process;
        private IntPtr _embeddedWindow = IntPtr.Zero;
        private IntPtr _hostHandle = IntPtr.Zero;
        private Size _hostSize = new Size(1, 1);
        private bool _disposed;

        public ScrcpyController()
        {
            _scrcpyDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "scrcpy");
        }

        public string ScrcpyExe
        {
            get { return Path.Combine(_scrcpyDir, "scrcpy.exe"); }
        }

        public string AdbExe
        {
            get { return Path.Combine(_scrcpyDir, "adb.exe"); }
        }

        public bool IsAvailable
        {
            get { return File.Exists(ScrcpyExe) && File.Exists(AdbExe); }
        }

        public bool IsRunning
        {
            get
            {
                Process process = _process;
                if (process == null) return false;
                try
                {
                    return !process.HasExited;
                }
                catch
                {
                    return false;
                }
            }
        }

        public bool IsEmbedded
        {
            get { return _embeddedWindow != IntPtr.Zero; }
        }

        /// <summary>Returns the devices that adb reports. Empty when adb fails.</summary>
        public List<ScrcpyDevice> ListDevices()
        {
            List<ScrcpyDevice> devices = new List<ScrcpyDevice>();
            if (!IsAvailable) return devices;
            try
            {
                ProcessStartInfo info = new ProcessStartInfo(AdbExe, "devices -l");
                info.UseShellExecute = false;
                info.CreateNoWindow = true;
                info.RedirectStandardOutput = true;
                info.RedirectStandardError = true;
                info.WorkingDirectory = _scrcpyDir;
                using (Process process = Process.Start(info))
                {
                    if (process == null) return devices;
                    string output = process.StandardOutput.ReadToEnd();
                    process.WaitForExit(5000);
                    foreach (string raw in output.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        string line = raw.Trim();
                        if (line.Length == 0) continue;
                        if (line.StartsWith("List of devices")) continue;
                        if (line.StartsWith("*")) continue;
                        int tab = line.IndexOf('\t');
                        if (tab <= 0) continue;
                        string serial = line.Substring(0, tab).Trim();
                        string rest = line.Substring(tab + 1).Trim();
                        string[] tokens = rest.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        if (tokens.Length == 0) continue;
                        string state = tokens[0];
                        string model = "";
                        for (int i = 1; i < tokens.Length; i++)
                        {
                            if (tokens[i].StartsWith("model:"))
                            {
                                model = tokens[i].Substring("model:".Length).Replace('_', ' ');
                            }
                        }
                        ScrcpyDevice device = new ScrcpyDevice();
                        device.Serial = serial;
                        device.Model = model;
                        device.State = state;
                        devices.Add(device);
                    }
                }
            }
            catch
            {
            }
            return devices;
        }

        /// <summary>Starts scrcpy for the given device. The window is embedded later by Poll().</summary>
        public bool Start(IntPtr hostHandle, Size hostSize, string serial, out string error)
        {
            error = null;
            if (_disposed)
            {
                error = "Компонент экрана недоступен.";
                return false;
            }
            if (!File.Exists(ScrcpyExe))
            {
                error = "Не найден scrcpy: " + ScrcpyExe;
                return false;
            }

            Stop();

            string args = "--no-audio --stay-awake --window-borderless" +
                " --window-title \"" + WindowTitle + "\"" +
                " --window-x -30000 --window-y -30000";
            if (!string.IsNullOrEmpty(serial)) args += " -s \"" + serial + "\"";

            ProcessStartInfo info = new ProcessStartInfo(ScrcpyExe, args);
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.WorkingDirectory = _scrcpyDir;

            try
            {
                _process = Process.Start(info);
            }
            catch (Exception ex)
            {
                _process = null;
                error = "Не удалось запустить scrcpy: " + ex.Message;
                return false;
            }
            if (_process == null)
            {
                error = "Не удалось запустить scrcpy.";
                return false;
            }

            _hostHandle = hostHandle;
            _hostSize = new Size(Math.Max(1, hostSize.Width), Math.Max(1, hostSize.Height));
            _embeddedWindow = IntPtr.Zero;
            return true;
        }

        /// <summary>Keeps the embedded window inside the host area. Call on host resize.</summary>
        public void UpdateHostSize(Size size)
        {
            _hostSize = new Size(Math.Max(1, size.Width), Math.Max(1, size.Height));
            if (_embeddedWindow != IntPtr.Zero)
            {
                NativeMethods.SetWindowPos(
                    _embeddedWindow,
                    IntPtr.Zero,
                    0,
                    0,
                    _hostSize.Width,
                    _hostSize.Height,
                    NativeMethods.SwpNoZOrder | NativeMethods.SwpShowWindow);
            }
        }

        /// <summary>
        /// Looks for the scrcpy window of the running process and moves it into the
        /// host control. Returns true when the window is embedded.
        /// </summary>
        public bool Poll()
        {
            Process process = _process;
            if (process == null) return false;
            try
            {
                if (process.HasExited) return false;
                if (_embeddedWindow == IntPtr.Zero && _hostHandle != IntPtr.Zero)
                {
                    process.Refresh();
                    IntPtr hwnd = process.MainWindowHandle;
                    if (hwnd != IntPtr.Zero)
                    {
                        Embed(hwnd);
                    }
                }
            }
            catch
            {
            }
            return _embeddedWindow != IntPtr.Zero;
        }

        private void Embed(IntPtr hwnd)
        {
            IntPtr style = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlStyle);
            long value = style.ToInt64();
            value &= ~((long)NativeMethods.WsPopup
                | (long)NativeMethods.WsCaption
                | (long)NativeMethods.WsThickFrame
                | (long)NativeMethods.WsBorder);
            value |= (long)NativeMethods.WsChild | (long)NativeMethods.WsVisible;
            NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GwlStyle, new IntPtr(value));
            NativeMethods.SetParent(hwnd, _hostHandle);
            NativeMethods.SetWindowPos(
                hwnd,
                IntPtr.Zero,
                0,
                0,
                _hostSize.Width,
                _hostSize.Height,
                NativeMethods.SwpNoZOrder | NativeMethods.SwpFrameChanged | NativeMethods.SwpShowWindow);
            _embeddedWindow = hwnd;
        }

        /// <summary>Stops scrcpy and closes its window.</summary>
        public void Stop()
        {
            Process process = _process;
            _process = null;
            _embeddedWindow = IntPtr.Zero;
            if (process != null)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill();
                        process.WaitForExit(3000);
                    }
                }
                catch
                {
                }
                try
                {
                    process.Dispose();
                }
                catch
                {
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
        }
    }
}
