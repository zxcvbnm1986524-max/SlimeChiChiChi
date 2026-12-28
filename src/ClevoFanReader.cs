using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace SlimeChiChiChi
{
    // Clevo / Insyde EC fan telemetry.
    //
    // The DCHU bridge exposes telemetry through GetDCHU_Data_Buffer(id, buffer):
    //   id 12 = live telemetry, id 13 = fan configuration (fan count at byte 12)
    //   tachometer channels: big-endian u16 at offsets 2, 4, 6
    //   duty: offsets 16, 19, 22; temperature: offsets 18, 21, 24
    //   RPM = round(2156250 / raw_tach)
    //
    // We only call the read-only buffer API. Fan-mode and duty writes are
    // deliberately not used. The DLL is already installed by the Clevo ACPI
    // bridge driver / Control Center; we discover it from DriverStore without
    // depending on a WindowsApps package location (which is ACL-restricted).
    internal sealed class ClevoDchuFanReader : IDisposable
    {
        private const int TelemetryBufferId = 12;
        private const int FanConfigBufferId = 13;
        private const int BufferSize = 256;
        private const double TachConstant = 2156250.0;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int GetDchuDataBufferDelegate(int id, IntPtr buffer);

        private readonly byte[] _zeroBuffer = new byte[BufferSize];
        private IntPtr _library = IntPtr.Zero;
        private IntPtr _buffer = IntPtr.Zero;
        private GetDchuDataBufferDelegate _getBuffer;
        private bool _attempted;
        private DateTime _lastAttemptUtc = DateTime.MinValue;
        private int _fanCount = -1;
        private bool _disposed;

        public bool IsAvailable
        {
            get { return _getBuffer != null; }
        }

        public bool TryRead(out List<FanReading> fans)
        {
            fans = new List<FanReading>();
            if (_disposed) return false;
            EnsureInitialized();
            if (_getBuffer == null || _buffer == IntPtr.Zero) return false;

            try
            {
                ResetBuffer();
                int rc = _getBuffer(TelemetryBufferId, _buffer);
                if (rc <= 0) return false;

                byte[] data = new byte[32];
                Marshal.Copy(_buffer, data, 0, data.Length);

                if (_fanCount < 0)
                {
                    _fanCount = ReadFanCount();
                    if (_fanCount <= 0) _fanCount = InferFanCount(data);
                }
                int fanCount = Math.Max(1, Math.Min(3, _fanCount));
                bool hasTelemetry = false;

                for (int i = 0; i < fanCount; i++)
                {
                    int raw = (data[2 + i * 2] << 8) | data[2 + i * 2 + 1];
                    int rpm = raw > 0 ? (int)Math.Round(TachConstant / raw) : 0;
                    if (rpm > 12000) rpm = 0;
                    int duty = (int)Math.Round(data[16 + i * 3] / 255.0 * 100.0);
                    int tempC = data[18 + i * 3];
                    if (duty < 0 || duty > 100) duty = -1;
                    if (tempC <= 0 || tempC > 120) tempC = -1;
                    if (raw > 0 || duty > 0 || tempC > 0) hasTelemetry = true;

                    FanReading fan = new FanReading();
                    fan.Name = i == 0 ? "CPU 风扇" : (i == 1 ? "GPU 风扇" : "辅助风扇");
                    fan.SpeedRpm = rpm;
                    fan.HasRpm = true;
                    fan.DutyPercent = duty;
                    fan.TemperatureC = tempC;
                    fan.Source = "Clevo DCHU";
                    fans.Add(fan);
                }

                if (!hasTelemetry)
                {
                    fans.Clear();
                    return false;
                }
                return fans.Count > 0;
            }
            catch
            {
                fans.Clear();
                return false;
            }
        }

        private void EnsureInitialized()
        {
            if (_getBuffer != null || _disposed) return;
            if (_attempted && (DateTime.UtcNow - _lastAttemptUtc).TotalSeconds < 60.0) return;
            _attempted = true;
            _lastAttemptUtc = DateTime.UtcNow;
            if (!Environment.Is64BitProcess) return;

            try
            {
                foreach (string path in GetCandidatePaths())
                {
                    IntPtr library = NativeMethods.LoadLibraryW(path);
                    if (library == IntPtr.Zero) continue;
                    IntPtr proc = NativeMethods.GetProcAddress(library, "GetDCHU_Data_Buffer");
                    if (proc == IntPtr.Zero)
                    {
                        NativeMethods.FreeLibrary(library);
                        continue;
                    }
                    try
                    {
                        GetDchuDataBufferDelegate callback =
                            Marshal.GetDelegateForFunctionPointer(proc, typeof(GetDchuDataBufferDelegate))
                            as GetDchuDataBufferDelegate;
                        if (callback == null)
                        {
                            NativeMethods.FreeLibrary(library);
                            continue;
                        }
                        IntPtr buffer = Marshal.AllocHGlobal(BufferSize);
                        if (buffer == IntPtr.Zero)
                        {
                            NativeMethods.FreeLibrary(library);
                            continue;
                        }
                        _library = library;
                        _buffer = buffer;
                        _getBuffer = callback;
                        _fanCount = -1;
                        return;
                    }
                    catch
                    {
                        try { NativeMethods.FreeLibrary(library); } catch { }
                    }
                }
            }
            catch
            {
            }
        }

        private int ReadFanCount()
        {
            try
            {
                ResetBuffer();
                int rc = _getBuffer(FanConfigBufferId, _buffer);
                if (rc <= 0) return -1;
                int count = Marshal.ReadByte(_buffer, 12);
                if (count >= 1 && count <= 3) return count;
            }
            catch
            {
            }
            return -1;
        }

        private static int InferFanCount(byte[] data)
        {
            if (data[6] != 0 || data[7] != 0) return 3;
            if (data[4] != 0 || data[5] != 0) return 2;
            return 1;
        }

        private void ResetBuffer()
        {
            Marshal.Copy(_zeroBuffer, 0, _buffer, BufferSize);
        }

        private static List<string> GetCandidatePaths()
        {
            List<string> candidates = new List<string>();
            string overridePath = Environment.GetEnvironmentVariable("SLIME_DCHU_PATH");
            if (!string.IsNullOrEmpty(overridePath) && File.Exists(overridePath))
                candidates.Add(overridePath);

            string windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string repository = Path.Combine(windir, "System32", "DriverStore", "FileRepository");
            try
            {
                string[] directories = Directory.GetDirectories(repository, "acpibridge*.inf_*");
                Array.Sort(directories, StringComparer.OrdinalIgnoreCase);
                foreach (string directory in directories)
                {
                    string dll = Path.Combine(directory, "InsydeDCHU.dll");
                    if (File.Exists(dll)) candidates.Add(dll);
                }
            }
            catch
            {
            }

            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            if (!string.IsNullOrEmpty(pf86))
            {
                candidates.Add(Path.Combine(pf86, "ControlCenter", "DCHU", "InsydeDCHU.dll"));
                candidates.Add(Path.Combine(pf86, "ControlCenter", "DCHU", "x64", "InsydeDCHU.dll"));
                candidates.Add(Path.Combine(pf86, "ControlCenter3.0", "ControlCenter30", "InsydeDCHU.dll"));
                candidates.Add(Path.Combine(pf86, "CLEVO", "ControlCenter3.0", "ControlCenter30", "InsydeDCHU.dll"));
            }
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrEmpty(pf) && !string.Equals(pf, pf86, StringComparison.OrdinalIgnoreCase))
            {
                candidates.Add(Path.Combine(pf, "ControlCenter3.0", "ControlCenter30", "InsydeDCHU.dll"));
                candidates.Add(Path.Combine(pf, "CLEVO", "ControlCenter3.0", "ControlCenter30", "InsydeDCHU.dll"));
            }
            return candidates;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _getBuffer = null;
            if (_buffer != IntPtr.Zero)
            {
                try { Marshal.FreeHGlobal(_buffer); } catch { }
                _buffer = IntPtr.Zero;
            }
            if (_library != IntPtr.Zero)
            {
                try { NativeMethods.FreeLibrary(_library); } catch { }
                _library = IntPtr.Zero;
            }
        }
    }
}
