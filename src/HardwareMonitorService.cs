using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace SlimeChiChiChi
{
    internal sealed class GpuSnapshot
    {
        public string Name = "未知显卡";
        public string DriverVersion = "";
        public string PState = "";
        public bool IsNvidia;
        public bool IsVirtual;
        public bool HasLiveClocks;
        public double CoreClockMhz;
        public double MaxCoreClockMhz;
        public double MemoryClockMhz;
        public double MaxMemoryClockMhz;
        public double SmClockMhz;
        public double UsagePercent;
        public double MemoryUsagePercent;
        public double TemperatureC;
        public bool HasTemperature;
        public double PowerWatts;
        public double PowerLimitWatts;
        public bool HasPower;
        public double FanPercent;
        public bool HasFan;
        public uint FanRpm;
        public bool HasFanRpm;
        public int FanCount;
        public ulong VramUsedBytes;
        public ulong VramTotalBytes;
        public double PeakCoreClockMhz;
    }

    internal sealed class FanReading
    {
        public string Name = "";
        public double SpeedRpm;
        public bool HasRpm;
        public bool ActiveCooling;
        public int DutyPercent = -1;
        public int TemperatureC = -1;
        public string Source = "Win32_Fan";
    }

    internal sealed class RamModuleInfo
    {
        public string Manufacturer = "";
        public string PartNumber = "";
        public uint SpeedMhz;
        public ulong CapacityBytes;
    }

    internal sealed class HardwareSnapshot
    {
        public DateTime Timestamp = DateTime.Now;
        public bool StaticInfoReady;

        // System identity
        public string Motherboard = "检测中…";
        public string OsName = Environment.OSVersion.VersionString;
        public TimeSpan Uptime;

        // CPU
        public string CpuName = "检测中…";
        public int CpuCores;
        public int CpuThreads;
        public double CpuBaseClockMhz;
        public double CpuCurrentClockMhz;
        public double CpuPeakClockMhz;
        public double CpuPerformancePercent;
        public double CpuUsagePercent;
        public double CpuTempC;
        public bool HasCpuTemp;
        public uint ProcessCount;
        public uint ThreadCount;
        public uint HandleCount;
        public float[] CoreLoads = new float[0];
        public float[] CorePeaks = new float[0];

        // GPUs
        public readonly List<GpuSnapshot> Gpus = new List<GpuSnapshot>();

        // Memory
        public MemorySnapshot Memory = new MemorySnapshot();
        public readonly List<RamModuleInfo> RamModules = new List<RamModuleInfo>();
        public string RamSummary = "";

        // Disks
        public string DiskModelSummary = "检测中…";
        public double DiskReadBytesPerSec;
        public double DiskWriteBytesPerSec;
        public double DiskActivePercent;
        public readonly List<CleanupDriveInfo> Drives = new List<CleanupDriveInfo>();

        // Network
        public string ActiveNicName = "无活动网络";
        public double NetDownloadBytesPerSec;
        public double NetUploadBytesPerSec;

        // Battery / Power
        public bool HasBattery;
        public int BatteryPercent;
        public bool IsPluggedIn;
        public string PowerStatusText = "交流电源";
        public BatteryDetail Battery = new BatteryDetail();

        // System cooling devices exposed by Win32_Fan (not all machines implement this).
        public readonly List<FanReading> SystemFans = new List<FanReading>();

        // History ring buffers (60 samples)
        public float[] CpuUsageHistory = new float[60];
        public float[] CpuClockHistory = new float[60];
        public float[] GpuUsageHistory = new float[60];
        public float[] GpuClockHistory = new float[60];
        public float[] MemUsageHistory = new float[60];
        public float[] NetDownHistory = new float[60];
    }

    internal sealed class HardwareMonitorService : IDisposable
    {
        private const int HistoryLength = 60;

        private readonly object _lock = new object();
        private readonly object _lifecycleLock = new object();
        private HardwareSnapshot _latest = new HardwareSnapshot();
        private readonly Queue<float> _cpuUsageHist = new Queue<float>();
        private readonly Queue<float> _cpuClockHist = new Queue<float>();
        private readonly Queue<float> _gpuUsageHist = new Queue<float>();
        private readonly Queue<float> _gpuClockHist = new Queue<float>();
        private readonly Queue<float> _memUsageHist = new Queue<float>();
        private readonly Queue<float> _netDownHist = new Queue<float>();

        // Static WMI info
        private bool _staticLoaded;
        private string _cpuName = "检测中…";
        private int _cpuCores;
        private int _cpuThreads = Environment.ProcessorCount;
        private double _cpuBaseMhz = 2400;
        private string _motherboard = "未知主板";
        private string _osName = "";
        private string _diskModel = "";
        private string _ramSummary = "";
        private readonly List<RamModuleInfo> _ramModules = new List<RamModuleInfo>();
        private readonly List<GpuSnapshot> _staticGpus = new List<GpuSnapshot>();

        // Dynamic tracking
        private double _cpuPeakClockMhz;
        private float[] _corePeaks = new float[0];
        private readonly Dictionary<string, double> _gpuPeakClocks = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        private DateTime _lastThermalPollUtc = DateTime.MinValue;
        private double _cachedThermalC;
        private bool _hasThermalC;
        private DateTime _lastDrivePollUtc = DateTime.MinValue;
        private List<CleanupDriveInfo> _cachedDrives = new List<CleanupDriveInfo>();
        private DateTime _lastSystemFanPollUtc = DateTime.MinValue;
        private List<FanReading> _cachedSystemFans = new List<FanReading>();
        private readonly ClevoDchuFanReader _clevoFanReader = new ClevoDchuFanReader();
        private readonly BatteryMonitor _batteryMonitor = new BatteryMonitor();
        private DateTime _lastNetPollUtc = DateTime.MinValue;
        private long _lastNetRxBytes;
        private long _lastNetTxBytes;
        private bool _netPrimed;
        private DateTime _lastSmiPollUtc = DateTime.MinValue;

        // PDH handles
        private IntPtr _pdhQuery = IntPtr.Zero;
        private IntPtr _cCpuPerf = IntPtr.Zero;
        private IntPtr _cCpuUtil = IntPtr.Zero;
        private IntPtr _cCpuTime = IntPtr.Zero;
        private IntPtr _cCpuCores = IntPtr.Zero;
        private IntPtr _cDiskRead = IntPtr.Zero;
        private IntPtr _cDiskWrite = IntPtr.Zero;
        private IntPtr _cDiskTime = IntPtr.Zero;
        private IntPtr _cGpu3d = IntPtr.Zero;
        private bool _pdhReady;
        private bool _pdhPrimed;

        // NVML
        private NvmlClient _nvml;
        private bool _nvmlInitialized;
        private bool _nvmlAttempted;

        // Polling thread
        private System.Threading.Timer _pollTimer;
        private int _polling;
        private bool _historySeeded;
        private bool _disposed;

        public HardwareMonitorService()
        {
            _latest.Memory = MemorySnapshot.Capture();
            _osName = GetFriendlyOsName();
            _latest.OsName = _osName;
            InitPdh();
        }

        public void Start()
        {
            if (_disposed) return;
            ThreadPool.QueueUserWorkItem(delegate { LoadStaticHardwareInfo(); });
            _pollTimer = new System.Threading.Timer(delegate { PollTick(); }, null, 120, 1000);
        }

        public HardwareSnapshot GetSnapshot()
        {
            lock (_lock)
            {
                return _latest;
            }
        }

        public void ForceSampleOnce()
        {
            if (!_staticLoaded) LoadStaticHardwareInfo();
            PollTick();
            Thread.Sleep(220);
            PollTick();
        }

        private void InitPdh()
        {
            try
            {
                uint status = NativeMethods.PdhOpenQueryW(null, IntPtr.Zero, out _pdhQuery);
                if (status != 0 || _pdhQuery == IntPtr.Zero) return;

                NativeMethods.PdhAddEnglishCounterW(_pdhQuery, "\\Processor Information(_Total)\\% Processor Performance", IntPtr.Zero, out _cCpuPerf);
                NativeMethods.PdhAddEnglishCounterW(_pdhQuery, "\\Processor Information(_Total)\\% Processor Utility", IntPtr.Zero, out _cCpuUtil);
                NativeMethods.PdhAddEnglishCounterW(_pdhQuery, "\\Processor(_Total)\\% Processor Time", IntPtr.Zero, out _cCpuTime);
                NativeMethods.PdhAddEnglishCounterW(_pdhQuery, "\\Processor Information(*)\\% Processor Time", IntPtr.Zero, out _cCpuCores);
                NativeMethods.PdhAddEnglishCounterW(_pdhQuery, "\\PhysicalDisk(_Total)\\Disk Read Bytes/sec", IntPtr.Zero, out _cDiskRead);
                NativeMethods.PdhAddEnglishCounterW(_pdhQuery, "\\PhysicalDisk(_Total)\\Disk Write Bytes/sec", IntPtr.Zero, out _cDiskWrite);
                NativeMethods.PdhAddEnglishCounterW(_pdhQuery, "\\PhysicalDisk(_Total)\\% Disk Time", IntPtr.Zero, out _cDiskTime);
                NativeMethods.PdhAddEnglishCounterW(_pdhQuery, "\\GPU Engine(*engtype_3D)\\Utilization Percentage", IntPtr.Zero, out _cGpu3d);

                NativeMethods.PdhCollectQueryData(_pdhQuery);
                _pdhReady = true;
            }
            catch
            {
                _pdhReady = false;
            }
        }

        private void LoadStaticHardwareInfo()
        {
            if (_disposed) return;
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed FROM Win32_Processor"))
                {
                    foreach (ManagementObject o in s.Get())
                    {
                        _cpuName = CleanString(Convert.ToString(o["Name"]));
                        _cpuCores = Convert.ToInt32(o["NumberOfCores"]);
                        _cpuThreads = Convert.ToInt32(o["NumberOfLogicalProcessors"]);
                        double maxClk = Convert.ToDouble(o["MaxClockSpeed"]);
                        if (maxClk > 100) _cpuBaseMhz = maxClk;
                        break;
                    }
                }
            }
            catch { }

            List<GpuSnapshot> gpus = new List<GpuSnapshot>();
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT Name, AdapterRAM, DriverVersion FROM Win32_VideoController"))
                {
                    foreach (ManagementObject o in s.Get())
                    {
                        string name = CleanString(Convert.ToString(o["Name"]));
                        if (string.IsNullOrEmpty(name)) continue;
                        bool isVirt = name.IndexOf("Virtual", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                      name.IndexOf("GameViewer", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                      name.IndexOf("Parsec", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                      name.IndexOf("Basic Display", StringComparison.OrdinalIgnoreCase) >= 0;
                        bool isNv = name.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0;
                        ulong vram = 0;
                        try
                        {
                            object ar = o["AdapterRAM"];
                            if (ar != null) vram = Convert.ToUInt64(ar);
                        }
                        catch { }
                        gpus.Add(new GpuSnapshot
                        {
                            Name = name,
                            DriverVersion = CleanString(Convert.ToString(o["DriverVersion"])),
                            IsNvidia = isNv,
                            IsVirtual = isVirt,
                            VramTotalBytes = vram
                        });
                    }
                }
            }
            catch { }

            // Sort: NVIDIA discrete first, then real integrated, then virtual adapters
            gpus.Sort((a, b) =>
            {
                int ra = a.IsNvidia ? 0 : (a.IsVirtual ? 2 : 1);
                int rb = b.IsNvidia ? 0 : (b.IsVirtual ? 2 : 1);
                return ra.CompareTo(rb);
            });

            lock (_lock)
            {
                _staticGpus.Clear();
                _staticGpus.AddRange(gpus);
            }

            try
            {
                List<RamModuleInfo> mods = new List<RamModuleInfo>();
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT Manufacturer, PartNumber, Speed, ConfiguredClockSpeed, Capacity FROM Win32_PhysicalMemory"))
                {
                    foreach (ManagementObject o in s.Get())
                    {
                        RamModuleInfo m = new RamModuleInfo();
                        m.Manufacturer = CleanString(Convert.ToString(o["Manufacturer"]));
                        m.PartNumber = CleanString(Convert.ToString(o["PartNumber"]));
                        try
                        {
                            object cfg = o["ConfiguredClockSpeed"];
                            object spd = o["Speed"];
                            m.SpeedMhz = cfg != null ? Convert.ToUInt32(cfg) : (spd != null ? Convert.ToUInt32(spd) : 0);
                        }
                        catch { }
                        try
                        {
                            object cap = o["Capacity"];
                            if (cap != null) m.CapacityBytes = Convert.ToUInt64(cap);
                        }
                        catch { }
                        mods.Add(m);
                    }
                }
                lock (_lock)
                {
                    _ramModules.Clear();
                    _ramModules.AddRange(mods);
                    if (mods.Count > 0)
                    {
                        uint spd = mods[0].SpeedMhz;
                        string typeLabel = spd >= 4000 ? "DDR5" : (spd >= 2133 ? "DDR4" : "DDR");
                        string mfg = ShortenBrand(mods[0].Manufacturer);
                        _ramSummary = typeLabel + "-" + spd.ToString() + (mods.Count > 1 ? (" · " + mods.Count + " 插槽") : " · 单通道")
                            + (string.IsNullOrEmpty(mfg) ? "" : (" · " + mfg));
                    }
                }
            }
            catch { }

            try
            {
                List<string> models = new List<string>();
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT Model, Size FROM Win32_DiskDrive"))
                {
                    foreach (ManagementObject o in s.Get())
                    {
                        string model = CleanString(Convert.ToString(o["Model"]));
                        if (!string.IsNullOrEmpty(model)) models.Add(model);
                    }
                }
                _diskModel = models.Count > 0 ? string.Join(" + ", models.ToArray()) : "未知磁盘";
            }
            catch { }

            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT Manufacturer, Product FROM Win32_BaseBoard"))
                {
                    foreach (ManagementObject o in s.Get())
                    {
                        string mf = CleanString(Convert.ToString(o["Manufacturer"]));
                        string pr = CleanString(Convert.ToString(o["Product"]));
                        _motherboard = (mf + " " + pr).Trim();
                        break;
                    }
                }
            }
            catch { }

            _staticLoaded = true;
        }

        private void EnsureNvml()
        {
            if (_nvmlAttempted) return;
            _nvmlAttempted = true;
            try
            {
                _nvml = new NvmlClient();
                _nvmlInitialized = _nvml.Initialize();
            }
            catch
            {
                _nvmlInitialized = false;
            }
        }

        private void PollTick()
        {
            // Serialize the whole poll against Dispose. Timer.Dispose() does not
            // wait for a callback that is already running; freeing NVML/DCHU/PDH
            // handles under a live poll can otherwise crash when the app closes.
            lock (_lifecycleLock)
            {
                PollTickCore();
            }
        }

        private void PollTickCore()
        {
            if (_disposed) return;
            if (Interlocked.Exchange(ref _polling, 1) == 1) return;
            try
            {
                HardwareSnapshot snap = new HardwareSnapshot();
                snap.Timestamp = DateTime.Now;
                snap.StaticInfoReady = _staticLoaded;
                snap.OsName = _osName;
                snap.Motherboard = _motherboard;
                snap.DiskModelSummary = string.IsNullOrEmpty(_diskModel) ? "检测中…" : _diskModel;
                snap.CpuName = _cpuName;
                snap.CpuCores = _cpuCores;
                snap.CpuThreads = _cpuThreads;
                snap.CpuBaseClockMhz = _cpuBaseMhz;
                snap.RamSummary = _ramSummary;

                try
                {
                    snap.Uptime = TimeSpan.FromMilliseconds(NativeMethods.GetTickCount64());
                }
                catch { }

                // Memory & system counts
                snap.Memory = MemorySnapshot.Capture();
                NativeMethods.PERFORMANCE_INFORMATION perf;
                if (NativeMethods.GetPerformanceInfo(out perf, (uint)Marshal.SizeOf(typeof(NativeMethods.PERFORMANCE_INFORMATION))))
                {
                    snap.ProcessCount = perf.ProcessCount;
                    snap.ThreadCount = perf.ThreadCount;
                    snap.HandleCount = perf.HandleCount;
                }

                // PDH metrics
                double cpuPerfPct = 100.0;
                double cpuUsage = 0.0;
                double gpu3dTotal = 0.0;
                float[] coreLoads = new float[Math.Max(1, _cpuThreads)];

                if (_pdhReady)
                {
                    try
                    {
                        NativeMethods.PdhCollectQueryData(_pdhQuery);
                        if (_pdhPrimed)
                        {
                            double val;
                            if (TryReadPdhDouble(_cCpuPerf, out val) && val > 10 && val < 350)
                                cpuPerfPct = val;

                            if (TryReadPdhDouble(_cCpuUtil, out val) && val >= 0)
                                cpuUsage = Math.Min(100.0, val);
                            else if (TryReadPdhDouble(_cCpuTime, out val) && val >= 0)
                                cpuUsage = Math.Min(100.0, val);

                            if (TryReadPdhDouble(_cDiskRead, out val) && val >= 0)
                                snap.DiskReadBytesPerSec = val;
                            if (TryReadPdhDouble(_cDiskWrite, out val) && val >= 0)
                                snap.DiskWriteBytesPerSec = val;
                            if (TryReadPdhDouble(_cDiskTime, out val) && val >= 0)
                                snap.DiskActivePercent = Math.Min(100.0, val);

                            coreLoads = ReadCoreLoads(_cpuThreads);
                            gpu3dTotal = ReadPdhSum(_cGpu3d);
                        }
                        else
                        {
                            _pdhPrimed = true;
                        }
                    }
                    catch { }
                }

                snap.CpuPerformancePercent = cpuPerfPct;
                snap.CpuCurrentClockMhz = _cpuBaseMhz * (cpuPerfPct / 100.0);
                if (snap.CpuCurrentClockMhz > _cpuPeakClockMhz) _cpuPeakClockMhz = snap.CpuCurrentClockMhz;
                snap.CpuPeakClockMhz = _cpuPeakClockMhz;
                snap.CpuUsagePercent = cpuUsage;
                snap.CoreLoads = coreLoads;

                if (_corePeaks.Length != coreLoads.Length) _corePeaks = new float[coreLoads.Length];
                for (int i = 0; i < coreLoads.Length; i++)
                {
                    if (coreLoads[i] > _corePeaks[i]) _corePeaks[i] = coreLoads[i];
                }
                snap.CorePeaks = (float[])_corePeaks.Clone();

                // Thermal zone (throttled every 3s)
                if ((DateTime.UtcNow - _lastThermalPollUtc).TotalSeconds >= 3.0)
                {
                    _lastThermalPollUtc = DateTime.UtcNow;
                    PollThermalZone();
                }
                snap.HasCpuTemp = _hasThermalC;
                snap.CpuTempC = _cachedThermalC;

                // Drives (throttled every 5s)
                if ((DateTime.UtcNow - _lastDrivePollUtc).TotalSeconds >= 5.0 || _cachedDrives.Count == 0)
                {
                    _lastDrivePollUtc = DateTime.UtcNow;
                    _cachedDrives = DiskCleanupService.GetFixedDrives();
                }
                snap.Drives.AddRange(_cachedDrives);

                // Fan telemetry: Clevo's DCHU/EC bridge is polled live every tick. Generic
                // Win32_Fan devices are slower to query and are cached for 5 seconds.
                if ((DateTime.UtcNow - _lastSystemFanPollUtc).TotalSeconds >= 5.0)
                {
                    _lastSystemFanPollUtc = DateTime.UtcNow;
                    _cachedSystemFans = PollSystemFans();
                }
                List<FanReading> clevoFans;
                if (_clevoFanReader.TryRead(out clevoFans)) snap.SystemFans.AddRange(clevoFans);
                snap.SystemFans.AddRange(_cachedSystemFans);

                // RAM modules copy
                lock (_lock)
                {
                    snap.RamModules.AddRange(_ramModules);
                }

                // GPUs
                List<GpuSnapshot> gpus = new List<GpuSnapshot>();
                lock (_lock)
                {
                    foreach (GpuSnapshot sg in _staticGpus)
                    {
                        gpus.Add(new GpuSnapshot
                        {
                            Name = sg.Name,
                            DriverVersion = sg.DriverVersion,
                            IsNvidia = sg.IsNvidia,
                            IsVirtual = sg.IsVirtual,
                            VramTotalBytes = sg.VramTotalBytes
                        });
                    }
                }

                if (!_nvmlAttempted) EnsureNvml();
                bool nvPopulated = false;
                if (_nvmlInitialized)
                {
                    nvPopulated = _nvml.PollGpus(gpus);
                }
                if (!nvPopulated)
                {
                    // Fallback to nvidia-smi every 2s if NVIDIA GPU is present but NVML failed
                    GpuSnapshot nv = gpus.FirstOrDefault(g => g.IsNvidia);
                    if (nv != null && (DateTime.UtcNow - _lastSmiPollUtc).TotalSeconds >= 2.0)
                    {
                        _lastSmiPollUtc = DateTime.UtcNow;
                        TryPollNvidiaSmi(nv);
                    }
                }

                // Assign PDH 3D utilization to integrated GPU or non-NVML GPU if needed
                foreach (GpuSnapshot g in gpus)
                {
                    if (!g.HasLiveClocks && !g.IsVirtual)
                    {
                        g.UsagePercent = Math.Min(100.0, gpu3dTotal);
                    }
                    double prevPeak;
                    if (!_gpuPeakClocks.TryGetValue(g.Name, out prevPeak)) prevPeak = 0;
                    if (g.CoreClockMhz > prevPeak)
                    {
                        prevPeak = g.CoreClockMhz;
                        _gpuPeakClocks[g.Name] = prevPeak;
                    }
                    g.PeakCoreClockMhz = prevPeak;
                }
                // Filter out pure virtual display adapters from main GPU tabs unless it's the only GPU
                List<GpuSnapshot> displayGpus = gpus.Where(g => !g.IsVirtual).ToList();
                if (displayGpus.Count > 0) snap.Gpus.AddRange(displayGpus);
                else snap.Gpus.AddRange(gpus);

                // Network
                PollNetwork(snap);

                // Battery / Power (charge state every second, detailed WMI values cached).
                BatteryDetail battery = _batteryMonitor.Poll();
                snap.Battery = battery;
                snap.HasBattery = battery.HasBattery;
                snap.BatteryPercent = battery.HasBattery ? battery.Percent : 0;
                snap.IsPluggedIn = battery.IsPluggedIn;
                snap.PowerStatusText = battery.HasBattery
                    ? battery.StatusText
                    : (battery.IsPluggedIn ? "交流电源供电" : "无电池");

                // Update ring buffers (seed baseline on first primed sample to avoid cliff jump from 0)
                GpuSnapshot primaryGpu = snap.Gpus.FirstOrDefault();
                float gpuUsageVal = primaryGpu != null ? (float)primaryGpu.UsagePercent : 0f;
                float gpuClkVal = primaryGpu != null ? (float)primaryGpu.CoreClockMhz : 0f;
                float memPctVal = (float)(snap.Memory.UsedRatio * 100.0);
                float netKbVal = (float)(snap.NetDownloadBytesPerSec / 1024.0);

                if (!_historySeeded && _pdhPrimed)
                {
                    _historySeeded = true;
                    SeedHistory(_cpuUsageHist, (float)snap.CpuUsagePercent);
                    SeedHistory(_cpuClockHist, (float)snap.CpuCurrentClockMhz);
                    SeedHistory(_gpuUsageHist, gpuUsageVal);
                    SeedHistory(_gpuClockHist, gpuClkVal);
                    SeedHistory(_memUsageHist, memPctVal);
                    SeedHistory(_netDownHist, netKbVal);
                }
                else
                {
                    PushHistory(_cpuUsageHist, (float)snap.CpuUsagePercent);
                    PushHistory(_cpuClockHist, (float)snap.CpuCurrentClockMhz);
                    PushHistory(_gpuUsageHist, gpuUsageVal);
                    PushHistory(_gpuClockHist, gpuClkVal);
                    PushHistory(_memUsageHist, memPctVal);
                    PushHistory(_netDownHist, netKbVal);
                }

                snap.CpuUsageHistory = _cpuUsageHist.ToArray();
                snap.CpuClockHistory = _cpuClockHist.ToArray();
                snap.GpuUsageHistory = _gpuUsageHist.ToArray();
                snap.GpuClockHistory = _gpuClockHist.ToArray();
                snap.MemUsageHistory = _memUsageHist.ToArray();
                snap.NetDownHistory = _netDownHist.ToArray();

                lock (_lock)
                {
                    _latest = snap;
                }
            }
            catch
            {
            }
            finally
            {
                Interlocked.Exchange(ref _polling, 0);
            }
        }

        private void PollThermalZone()
        {
            try
            {
                double maxTemp = 0;
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT HighPrecisionTemperature, Temperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation"))
                {
                    foreach (ManagementObject o in s.Get())
                    {
                        double tempC = 0;
                        object hp = o["HighPrecisionTemperature"];
                        object t = o["Temperature"];
                        if (hp != null)
                        {
                            double k10 = Convert.ToDouble(hp);
                            if (k10 > 2000 && k10 < 4500) tempC = k10 / 10.0 - 273.15;
                        }
                        if (tempC <= 0 && t != null)
                        {
                            double k = Convert.ToDouble(t);
                            if (k > 200 && k < 450) tempC = k - 273.15;
                        }
                        if (tempC > maxTemp && tempC < 130) maxTemp = tempC;
                    }
                }
                if (maxTemp > 10)
                {
                    _cachedThermalC = maxTemp;
                    _hasThermalC = true;
                }
            }
            catch { }
        }

        private static List<FanReading> PollSystemFans()
        {
            List<FanReading> fans = new List<FanReading>();
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher(
                    "SELECT Name, DesiredSpeed, ActiveCooling FROM Win32_Fan"))
                {
                    foreach (ManagementObject o in s.Get())
                    {
                        try
                        {
                            string name = CleanString(Convert.ToString(o["Name"]));
                            object speedValue = o["DesiredSpeed"];
                            if (speedValue == null) continue;
                            double rpm = Convert.ToDouble(speedValue, CultureInfo.InvariantCulture);
                            if (rpm <= 0 || rpm > 100000) continue;
                            FanReading fan = new FanReading();
                            fan.Name = string.IsNullOrEmpty(name) ? "系统风扇" : name;
                            fan.SpeedRpm = rpm;
                            fan.HasRpm = true;
                            fan.Source = "Win32_Fan";
                            try
                            {
                                object active = o["ActiveCooling"];
                                if (active != null) fan.ActiveCooling = Convert.ToBoolean(active, CultureInfo.InvariantCulture);
                            }
                            catch { }
                            fans.Add(fan);
                        }
                        catch { }
                        finally
                        {
                            try { o.Dispose(); } catch { }
                        }
                    }
                }
            }
            catch { }
            return fans;
        }

        private void PollNetwork(HardwareSnapshot snap)
        {
            try
            {
                long rx = 0;
                long tx = 0;
                string activeName = "";
                long bestRx = -1;

                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                foreach (NetworkInterface nic in nics)
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    try
                    {
                        IPv4InterfaceStatistics stats = nic.GetIPv4Statistics();
                        rx += stats.BytesReceived;
                        tx += stats.BytesSent;
                        if (stats.BytesReceived > bestRx)
                        {
                            bestRx = stats.BytesReceived;
                            activeName = nic.Name;
                        }
                    }
                    catch { }
                }

                if (!string.IsNullOrEmpty(activeName)) snap.ActiveNicName = activeName;
                DateTime now = DateTime.UtcNow;
                if (_netPrimed)
                {
                    double dt = (now - _lastNetPollUtc).TotalSeconds;
                    if (dt > 0.1)
                    {
                        snap.NetDownloadBytesPerSec = Math.Max(0, (rx - _lastNetRxBytes) / dt);
                        snap.NetUploadBytesPerSec = Math.Max(0, (tx - _lastNetTxBytes) / dt);
                    }
                }
                _lastNetRxBytes = rx;
                _lastNetTxBytes = tx;
                _lastNetPollUtc = now;
                _netPrimed = true;
            }
            catch { }
        }

        private bool TryReadPdhDouble(IntPtr counter, out double value)
        {
            value = 0;
            if (counter == IntPtr.Zero) return false;
            uint type;
            NativeMethods.PDH_FMT_COUNTERVALUE v;
            uint status = NativeMethods.PdhGetFormattedCounterValue(counter, NativeMethods.PDH_FMT_DOUBLE, out type, out v);
            if (status == 0 && (v.CStatus == 0 || v.CStatus == 1))
            {
                value = v.DoubleValue;
                return true;
            }
            return false;
        }

        private float[] ReadCoreLoads(int fallbackCount)
        {
            if (_cCpuCores == IntPtr.Zero) return new float[Math.Max(1, fallbackCount)];
            uint bufSize = 0;
            uint itemCount = 0;
            uint status = NativeMethods.PdhGetFormattedCounterArrayW(_cCpuCores, NativeMethods.PDH_FMT_DOUBLE, ref bufSize, out itemCount, IntPtr.Zero);
            if (status != NativeMethods.PDH_MORE_DATA || bufSize == 0) return new float[Math.Max(1, fallbackCount)];

            IntPtr buffer = Marshal.AllocHGlobal((int)bufSize);
            try
            {
                status = NativeMethods.PdhGetFormattedCounterArrayW(_cCpuCores, NativeMethods.PDH_FMT_DOUBLE, ref bufSize, out itemCount, buffer);
                if (status != 0) return new float[Math.Max(1, fallbackCount)];

                SortedDictionary<int, float> ordered = new SortedDictionary<int, float>();
                int stride = Marshal.SizeOf(typeof(NativeMethods.PDH_FMT_COUNTERVALUE_ITEM));
                for (int i = 0; i < itemCount; i++)
                {
                    IntPtr ptr = new IntPtr(buffer.ToInt64() + i * stride);
                    NativeMethods.PDH_FMT_COUNTERVALUE_ITEM item = (NativeMethods.PDH_FMT_COUNTERVALUE_ITEM)
                        Marshal.PtrToStructure(ptr, typeof(NativeMethods.PDH_FMT_COUNTERVALUE_ITEM));
                    string name = item.SzName != IntPtr.Zero ? Marshal.PtrToStringUni(item.SzName) : "";
                    if (string.IsNullOrEmpty(name) || name.IndexOf("_Total", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    int comma = name.IndexOf(',');
                    int idx;
                    if (comma >= 0 && int.TryParse(name.Substring(comma + 1), out idx))
                    {
                        float val = (float)Math.Max(0.0, Math.Min(100.0, item.FmtValue.DoubleValue));
                        ordered[idx] = val;
                    }
                }
                if (ordered.Count > 0) return ordered.Values.ToArray();
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
            return new float[Math.Max(1, fallbackCount)];
        }

        private double ReadPdhSum(IntPtr counter)
        {
            if (counter == IntPtr.Zero) return 0;
            uint bufSize = 0;
            uint itemCount = 0;
            uint status = NativeMethods.PdhGetFormattedCounterArrayW(counter, NativeMethods.PDH_FMT_DOUBLE, ref bufSize, out itemCount, IntPtr.Zero);
            if (status != NativeMethods.PDH_MORE_DATA || bufSize == 0) return 0;

            IntPtr buffer = Marshal.AllocHGlobal((int)bufSize);
            try
            {
                status = NativeMethods.PdhGetFormattedCounterArrayW(counter, NativeMethods.PDH_FMT_DOUBLE, ref bufSize, out itemCount, buffer);
                if (status != 0) return 0;
                double sum = 0;
                int stride = Marshal.SizeOf(typeof(NativeMethods.PDH_FMT_COUNTERVALUE_ITEM));
                for (int i = 0; i < itemCount; i++)
                {
                    IntPtr ptr = new IntPtr(buffer.ToInt64() + i * stride);
                    NativeMethods.PDH_FMT_COUNTERVALUE_ITEM item = (NativeMethods.PDH_FMT_COUNTERVALUE_ITEM)
                        Marshal.PtrToStructure(ptr, typeof(NativeMethods.PDH_FMT_COUNTERVALUE_ITEM));
                    if (item.FmtValue.CStatus == 0 || item.FmtValue.CStatus == 1)
                        sum += Math.Max(0.0, item.FmtValue.DoubleValue);
                }
                return sum;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        private static bool _nvidiaSmiSearched;
        private static string _nvidiaSmiPath;

        // nvidia-smi is usually in System32 on current DCH drivers, but older installs keep it
        // (and nvml.dll) under Program Files\NVIDIA Corporation\NVSMI. Look there explicitly
        // instead of relying on PATH, which is often minimal for a GUI process.
        private static string FindNvidiaSmi()
        {
            if (_nvidiaSmiSearched) return _nvidiaSmiPath;
            _nvidiaSmiSearched = true;
            List<string> candidates = new List<string>();
            try { candidates.Add(System.IO.Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe")); } catch { }
            try { candidates.Add(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe")); } catch { }
            try
            {
                string pf = Environment.GetEnvironmentVariable("ProgramW6432");
                if (!string.IsNullOrEmpty(pf)) candidates.Add(System.IO.Path.Combine(pf, "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe"));
            }
            catch { }
            foreach (string candidate in candidates)
            {
                try
                {
                    if (System.IO.File.Exists(candidate))
                    {
                        _nvidiaSmiPath = candidate;
                        return _nvidiaSmiPath;
                    }
                }
                catch { }
            }
            _nvidiaSmiPath = "nvidia-smi";
            return _nvidiaSmiPath;
        }

        private static void TryPollNvidiaSmi(GpuSnapshot gpu)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(FindNvidiaSmi(),
                    "--query-gpu=clocks.current.graphics,clocks.max.graphics,clocks.current.memory,clocks.max.memory,temperature.gpu,utilization.gpu,utilization.memory,memory.used,memory.total,power.draw,power.limit,pstate,fan.speed --format=csv,noheader,nounits");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    if (p == null) return;
                    // Wait before reading so a hung driver query can never block the hardware poll thread.
                    if (!p.WaitForExit(1800))
                    {
                        try { p.Kill(); } catch { }
                        return;
                    }
                    string line = p.StandardOutput.ReadLine();
                    if (string.IsNullOrEmpty(line)) return;
                    string[] parts = line.Split(',');
                    if (parts.Length < 10) return;

                    double v;
                    if (TryParseD(parts[0], out v)) { gpu.CoreClockMhz = v; gpu.HasLiveClocks = true; }
                    if (TryParseD(parts[1], out v)) gpu.MaxCoreClockMhz = v;
                    if (TryParseD(parts[2], out v)) gpu.MemoryClockMhz = v;
                    if (TryParseD(parts[3], out v)) gpu.MaxMemoryClockMhz = v;
                    if (TryParseD(parts[4], out v)) { gpu.TemperatureC = v; gpu.HasTemperature = true; }
                    if (TryParseD(parts[5], out v)) gpu.UsagePercent = v;
                    if (TryParseD(parts[6], out v)) gpu.MemoryUsagePercent = v;
                    if (TryParseD(parts[7], out v)) gpu.VramUsedBytes = (ulong)(v * 1024.0 * 1024.0);
                    if (TryParseD(parts[8], out v)) gpu.VramTotalBytes = (ulong)(v * 1024.0 * 1024.0);
                    if (TryParseD(parts[9], out v)) { gpu.PowerWatts = v; gpu.HasPower = true; }
                    if (parts.Length > 10 && TryParseD(parts[10], out v)) gpu.PowerLimitWatts = v;
                    if (parts.Length > 11) gpu.PState = parts[11].Trim();
                    if (parts.Length > 12 && TryParseD(parts[12], out v)) { gpu.FanPercent = v; gpu.HasFan = true; }
                }
            }
            catch { }
        }

        private static bool TryParseD(string s, out double val)
        {
            return double.TryParse((s ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out val);
        }

        private static void SeedHistory(Queue<float> q, float value)
        {
            q.Clear();
            for (int i = 0; i < HistoryLength; i++) q.Enqueue(value);
        }

        private static void PushHistory(Queue<float> q, float value)
        {
            q.Enqueue(value);
            while (q.Count > HistoryLength) q.Dequeue();
        }

        public static string BuildReportText(HardwareSnapshot s)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("=== 史莱姆吃吃吃 · 硬件检测快照 ===");
            sb.AppendLine("时间: " + s.Timestamp.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("系统: " + s.OsName);
            sb.AppendLine("主板: " + s.Motherboard);
            sb.AppendLine("运行时间: " + FormatUptime(s.Uptime));
            sb.AppendLine();
            sb.AppendLine("[CPU] " + s.CpuName);
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "  规格: {0} 核 {1} 线程 | 基准 {2:0} MHz | 实时 {3:0} MHz ({4:0}%) | 使用率 {5:0.0}%",
                s.CpuCores, s.CpuThreads, s.CpuBaseClockMhz, s.CpuCurrentClockMhz, s.CpuPerformancePercent, s.CpuUsagePercent));
            if (s.HasCpuTemp)
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  系统热区温度: {0:0.0} °C", s.CpuTempC));
            sb.AppendLine();
            foreach (GpuSnapshot g in s.Gpus)
            {
                sb.AppendLine("[GPU] " + g.Name + " (驱动 " + g.DriverVersion + ")");
                if (g.HasLiveClocks)
                {
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  核心频率: {0:0}/{1:0} MHz | 显存频率: {2:0}/{3:0} MHz | 使用率: {4:0}%",
                        g.CoreClockMhz, g.MaxCoreClockMhz, g.MemoryClockMhz, g.MaxMemoryClockMhz, g.UsagePercent));
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  温度: {0:0.0} °C | 功耗: {1:0.0} W | 显存: {2} / {3}",
                        g.TemperatureC, g.PowerWatts,
                        MemoryService.FormatBytes((long)g.VramUsedBytes),
                        MemoryService.FormatBytes((long)g.VramTotalBytes)));
                }
                else
                {
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  3D 使用率: {0:0}% | 显存: {1}", g.UsagePercent, MemoryService.FormatBytes((long)g.VramTotalBytes)));
                }
                if (g.HasFanRpm || g.HasFan)
                {
                    sb.Append("  风扇:");
                    if (g.HasFanRpm) sb.Append(" " + g.FanRpm.ToString(CultureInfo.InvariantCulture) + " RPM");
                    if (g.HasFan) sb.Append(" | 占空比: " + g.FanPercent.ToString("0", CultureInfo.InvariantCulture) + "%");
                    if (g.FanCount > 0) sb.Append(" | 风扇数: " + g.FanCount.ToString(CultureInfo.InvariantCulture));
                    sb.AppendLine();
                }
            }
            if (s.SystemFans.Count > 0)
            {
                sb.Append("[系统风扇]");
                foreach (FanReading fan in s.SystemFans)
                {
                    sb.Append(" " + fan.Name + ": ");
                    if (fan.HasRpm) sb.Append(fan.SpeedRpm.ToString("0", CultureInfo.InvariantCulture) + " RPM");
                    else sb.Append("—");
                    if (fan.DutyPercent >= 0) sb.Append(" / 占空比 " + fan.DutyPercent.ToString(CultureInfo.InvariantCulture) + "%");
                    if (fan.TemperatureC >= 0) sb.Append(" / " + fan.TemperatureC.ToString(CultureInfo.InvariantCulture) + " °C");
                    if (!string.IsNullOrEmpty(fan.Source)) sb.Append(" [" + fan.Source + "]");
                    sb.Append(";");
                }
                sb.AppendLine();
            }
            sb.AppendLine();
            sb.AppendLine("[RAM] " + MemoryService.FormatBytes((long)s.Memory.UsedPhysical) + " / " +
                MemoryService.FormatBytes((long)s.Memory.TotalPhysical) +
                (string.IsNullOrEmpty(s.RamSummary) ? "" : (" (" + s.RamSummary + ")")));
            sb.AppendLine("[DISK] " + s.DiskModelSummary);
            foreach (CleanupDriveInfo d in s.Drives)
            {
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  {0} ({1}) 可用 {2} / 总共 {3}",
                    d.Name, d.Label, MemoryService.FormatBytes(d.FreeBytes), MemoryService.FormatBytes(d.TotalBytes)));
            }
            if (s.Battery != null)
            {
                BatteryDetail b = s.Battery;
                sb.AppendLine();
                sb.AppendLine("[电池] " + (b.HasBattery ? b.StatusText : "未检测到电池"));
                if (b.HasBattery)
                {
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  电量: {0}% | 当前容量: {1} | 满充容量: {2} | 设计容量: {3}",
                        b.Percent,
                        b.CurrentCapacityMWh > 0 ? (b.CurrentCapacityMWh / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " Wh" : "—",
                        b.FullChargeCapacityMWh > 0 ? (b.FullChargeCapacityMWh / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " Wh" : "—",
                        b.DesignCapacityMWh > 0 ? (b.DesignCapacityMWh / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " Wh" : "—"));
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  健康度: {0} | 循环次数: {1} | 电压: {2} V | 充电功率: {3} W | 放电功率: {4} W",
                        b.HasHealth ? b.HealthPercent.ToString("0.0", CultureInfo.InvariantCulture) + "%" : "—",
                        b.CycleCount >= 0 ? b.CycleCount.ToString(CultureInfo.InvariantCulture) + " 次" : "—",
                        b.VoltageVolts > 0 ? b.VoltageVolts.ToString("0.000", CultureInfo.InvariantCulture) : "—",
                        b.HasChargeRate ? b.ChargeRateWatts.ToString("0.00", CultureInfo.InvariantCulture) : "—",
                        b.HasDischargeRate ? b.DischargeRateWatts.ToString("0.00", CultureInfo.InvariantCulture) : "—"));
                    string extra = "";
                    if (b.DeviceName.Length > 0) extra += "设备: " + b.DeviceName;
                    if (b.Chemistry.Length > 0) extra += (extra.Length > 0 ? " | " : "") + "化学类型: " + b.Chemistry;
                    if (b.TimeRemaining.HasValue) extra += (extra.Length > 0 ? " | " : "") + "预计剩余: " + SystemToolsService.FormatEstimate(b.TimeRemaining.Value);
                    if (b.TimeToFull.HasValue) extra += (extra.Length > 0 ? " | " : "") + "预计充满: " + SystemToolsService.FormatEstimate(b.TimeToFull.Value);
                    if (extra.Length > 0) sb.AppendLine("  " + extra);
                }
            }
            return sb.ToString();
        }

        public static string FormatSpeed(double bytesPerSec)
        {
            if (bytesPerSec >= 1024.0 * 1024.0 * 1024.0)
                return (bytesPerSec / (1024.0 * 1024.0 * 1024.0)).ToString("0.00", CultureInfo.InvariantCulture) + " GB/s";
            if (bytesPerSec >= 1024.0 * 1024.0)
                return (bytesPerSec / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture) + " MB/s";
            if (bytesPerSec >= 1024.0)
                return (bytesPerSec / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB/s";
            return bytesPerSec.ToString("0", CultureInfo.InvariantCulture) + " B/s";
        }

        public static string FormatUptime(TimeSpan t)
        {
            if (t.TotalDays >= 1)
                return ((int)t.TotalDays).ToString() + "天 " + t.Hours.ToString() + "小时 " + t.Minutes.ToString() + "分";
            if (t.TotalHours >= 1)
                return t.Hours.ToString() + "小时 " + t.Minutes.ToString() + "分";
            return Math.Max(0, t.Minutes).ToString() + "分 " + t.Seconds.ToString() + "秒";
        }

        private static string GetFriendlyOsName()
        {
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT Caption, BuildNumber FROM Win32_OperatingSystem"))
                {
                    foreach (ManagementObject o in s.Get())
                    {
                        string cap = CleanString(Convert.ToString(o["Caption"])).Replace("Microsoft ", "");
                        string bld = CleanString(Convert.ToString(o["BuildNumber"]));
                        return string.IsNullOrEmpty(bld) ? cap : (cap + " (Build " + bld + ")");
                    }
                }
            }
            catch { }
            return Environment.OSVersion.VersionString;
        }

        private static string ShortenBrand(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (s.IndexOf("Micron", StringComparison.OrdinalIgnoreCase) >= 0) return "Micron";
            if (s.IndexOf("Samsung", StringComparison.OrdinalIgnoreCase) >= 0) return "Samsung";
            if (s.IndexOf("Hynix", StringComparison.OrdinalIgnoreCase) >= 0) return "SK Hynix";
            if (s.IndexOf("Kingston", StringComparison.OrdinalIgnoreCase) >= 0) return "Kingston";
            if (s.IndexOf("Crucial", StringComparison.OrdinalIgnoreCase) >= 0) return "Crucial";
            return s;
        }

        private static string CleanString(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\r", " ").Replace("\n", " ").Trim();
        }

        public void Dispose()
        {
            lock (_lifecycleLock)
            {
                if (_disposed) return;
                _disposed = true;
                if (_pollTimer != null)
                {
                    try { _pollTimer.Dispose(); } catch { }
                    _pollTimer = null;
                }
                if (_pdhQuery != IntPtr.Zero)
                {
                    try { NativeMethods.PdhCloseQuery(_pdhQuery); } catch { }
                    _pdhQuery = IntPtr.Zero;
                }
                if (_nvml != null)
                {
                    try { _nvml.Dispose(); } catch { }
                    _nvml = null;
                }
                try { _clevoFanReader.Dispose(); } catch { }
            }
        }
    }

    // Direct dynamic wrapper around nvml.dll (zero console spawning, safe on non-NVIDIA systems).
    internal sealed class NvmlClient : IDisposable
    {
        private const int NVML_CLOCK_GRAPHICS = 0;
        private const int NVML_CLOCK_SM = 1;
        private const int NVML_CLOCK_MEM = 2;
        private const int NVML_TEMPERATURE_GPU = 0;
        private const uint NVML_FAN_SPEED_INFO_VERSION_1 = 0x0100000Cu;

        [StructLayout(LayoutKind.Sequential)]
        private struct nvmlUtilization_t
        {
            public uint gpu;
            public uint memory;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct nvmlMemory_t
        {
            public ulong total;
            public ulong free;
            public ulong used;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct nvmlFanSpeedInfo_t
        {
            public uint version;
            public uint fan;
            public uint speed;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DInit();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DShutdown();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DGetDeviceCount(out uint count);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DGetHandleByIndex(uint index, out IntPtr device);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DGetName(IntPtr device, StringBuilder name, uint length);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DGetClockInfo(IntPtr device, int type, out uint clock);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DGetMaxClockInfo(IntPtr device, int type, out uint clock);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DGetTemperature(IntPtr device, int sensorType, out uint temp);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DGetUtilizationRates(IntPtr device, out nvmlUtilization_t util);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DGetMemoryInfo(IntPtr device, out nvmlMemory_t memory);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DGetPowerUsage(IntPtr device, out uint milliwatts);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DGetEnforcedPowerLimit(IntPtr device, out uint milliwatts);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DGetFanSpeed(IntPtr device, out uint speed);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DGetFanSpeedV2(IntPtr device, uint fan, out uint speed);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DGetFanSpeedRpm(IntPtr device, ref nvmlFanSpeedInfo_t fanSpeed);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DGetNumFans(IntPtr device, out uint numFans);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DGetPerformanceState(IntPtr device, out int pstate);

        private IntPtr _lib = IntPtr.Zero;
        private bool _inited;
        private DShutdown _shutdown;
        private DGetDeviceCount _getDeviceCount;
        private DGetHandleByIndex _getHandle;
        private DGetName _getName;
        private DGetClockInfo _getClock;
        private DGetMaxClockInfo _getMaxClock;
        private DGetTemperature _getTemp;
        private DGetUtilizationRates _getUtil;
        private DGetMemoryInfo _getMem;
        private DGetPowerUsage _getPower;
        private DGetEnforcedPowerLimit _getPowerLimit;
        private DGetFanSpeed _getFan;
        private DGetFanSpeedV2 _getFanV2;
        private DGetFanSpeedRpm _getFanRpm;
        private DGetNumFans _getNumFans;
        private DGetPerformanceState _getPState;

        private T Load<T>(string name) where T : class
        {
            IntPtr p = NativeMethods.GetProcAddress(_lib, name);
            if (p == IntPtr.Zero) return null;
            return Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
        }

        public bool Initialize()
        {
            List<string> candidates = new List<string>();
            candidates.Add("nvml.dll");
            try { candidates.Add(System.IO.Path.Combine(Environment.SystemDirectory, "nvml.dll")); } catch { }
            try { candidates.Add(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvml.dll")); } catch { }
            try
            {
                string pf = Environment.GetEnvironmentVariable("ProgramW6432");
                if (!string.IsNullOrEmpty(pf)) candidates.Add(System.IO.Path.Combine(pf, "NVIDIA Corporation", "NVSMI", "nvml.dll"));
            }
            catch { }
            foreach (string candidate in candidates)
            {
                _lib = NativeMethods.LoadLibraryW(candidate);
                if (_lib != IntPtr.Zero) break;
            }
            if (_lib == IntPtr.Zero) return false;

            DInit init = Load<DInit>("nvmlInit_v2") ?? Load<DInit>("nvmlInit");
            _shutdown = Load<DShutdown>("nvmlShutdown");
            _getDeviceCount = Load<DGetDeviceCount>("nvmlDeviceGetCount_v2") ?? Load<DGetDeviceCount>("nvmlDeviceGetCount");
            _getHandle = Load<DGetHandleByIndex>("nvmlDeviceGetHandleByIndex_v2") ?? Load<DGetHandleByIndex>("nvmlDeviceGetHandleByIndex");
            _getName = Load<DGetName>("nvmlDeviceGetName");
            _getClock = Load<DGetClockInfo>("nvmlDeviceGetClockInfo");
            _getMaxClock = Load<DGetMaxClockInfo>("nvmlDeviceGetMaxClockInfo");
            _getTemp = Load<DGetTemperature>("nvmlDeviceGetTemperature");
            _getUtil = Load<DGetUtilizationRates>("nvmlDeviceGetUtilizationRates");
            _getMem = Load<DGetMemoryInfo>("nvmlDeviceGetMemoryInfo");
            _getPower = Load<DGetPowerUsage>("nvmlDeviceGetPowerUsage");
            _getPowerLimit = Load<DGetEnforcedPowerLimit>("nvmlDeviceGetEnforcedPowerLimit");
            _getFan = Load<DGetFanSpeed>("nvmlDeviceGetFanSpeed");
            _getFanV2 = Load<DGetFanSpeedV2>("nvmlDeviceGetFanSpeed_v2");
            _getFanRpm = Load<DGetFanSpeedRpm>("nvmlDeviceGetFanSpeedRPM");
            _getNumFans = Load<DGetNumFans>("nvmlDeviceGetNumFans");
            _getPState = Load<DGetPerformanceState>("nvmlDeviceGetPerformanceState");

            if (init == null || _getDeviceCount == null || _getHandle == null) return false;
            if (init() != 0) return false;
            _inited = true;
            return true;
        }

        public bool PollGpus(List<GpuSnapshot> targetList)
        {
            if (!_inited) return false;
            try
            {
                uint count;
                if (_getDeviceCount(out count) != 0 || count == 0) return false;

                bool updated = false;
                for (uint i = 0; i < count; i++)
                {
                    IntPtr dev;
                    if (_getHandle(i, out dev) != 0 || dev == IntPtr.Zero) continue;

                    string nvName = "";
                    if (_getName != null)
                    {
                        StringBuilder sb = new StringBuilder(128);
                        if (_getName(dev, sb, 128) == 0) nvName = sb.ToString().Trim();
                    }

                    GpuSnapshot target = null;
                    foreach (GpuSnapshot g in targetList)
                    {
                        if (!g.IsNvidia) continue;
                        if (string.IsNullOrEmpty(nvName) || g.Name.IndexOf(nvName, StringComparison.OrdinalIgnoreCase) >= 0 || nvName.IndexOf(g.Name, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            target = g;
                            break;
                        }
                    }
                    if (target == null)
                    {
                        target = new GpuSnapshot { Name = string.IsNullOrEmpty(nvName) ? "NVIDIA GPU" : nvName, IsNvidia = true };
                        targetList.Insert(0, target);
                    }

                    uint val;
                    if (_getClock != null)
                    {
                        if (_getClock(dev, NVML_CLOCK_GRAPHICS, out val) == 0) { target.CoreClockMhz = val; target.HasLiveClocks = true; }
                        if (_getClock(dev, NVML_CLOCK_MEM, out val) == 0) target.MemoryClockMhz = val;
                        if (_getClock(dev, NVML_CLOCK_SM, out val) == 0) target.SmClockMhz = val;
                    }
                    if (_getMaxClock != null)
                    {
                        if (_getMaxClock(dev, NVML_CLOCK_GRAPHICS, out val) == 0) target.MaxCoreClockMhz = val;
                        if (_getMaxClock(dev, NVML_CLOCK_MEM, out val) == 0) target.MaxMemoryClockMhz = val;
                    }
                    if (_getTemp != null && _getTemp(dev, NVML_TEMPERATURE_GPU, out val) == 0)
                    {
                        target.TemperatureC = val;
                        target.HasTemperature = true;
                    }
                    if (_getUtil != null)
                    {
                        nvmlUtilization_t util;
                        if (_getUtil(dev, out util) == 0)
                        {
                            target.UsagePercent = util.gpu;
                            target.MemoryUsagePercent = util.memory;
                        }
                    }
                    if (_getMem != null)
                    {
                        nvmlMemory_t mem;
                        if (_getMem(dev, out mem) == 0)
                        {
                            target.VramUsedBytes = mem.used;
                            target.VramTotalBytes = mem.total;
                        }
                    }
                    if (_getPower != null && _getPower(dev, out val) == 0)
                    {
                        target.PowerWatts = val / 1000.0;
                        target.HasPower = true;
                    }
                    if (_getPowerLimit != null && _getPowerLimit(dev, out val) == 0)
                    {
                        target.PowerLimitWatts = val / 1000.0;
                    }
                    uint fanCount = 1;
                    uint detectedFans;
                    if (_getNumFans != null && _getNumFans(dev, out detectedFans) == 0 && detectedFans > 0)
                    {
                        fanCount = Math.Min(detectedFans, 8u);
                        target.FanCount = (int)Math.Min(detectedFans, 32u);
                    }
                    if (_getFanV2 != null && fanCount > 0)
                    {
                        uint bestPercent = 0;
                        bool gotPercent = false;
                        for (uint fanIndex = 0; fanIndex < fanCount; fanIndex++)
                        {
                            if (_getFanV2(dev, fanIndex, out val) == 0 && val <= 100)
                            {
                                if (val > bestPercent) bestPercent = val;
                                gotPercent = true;
                            }
                        }
                        if (gotPercent)
                        {
                            target.FanPercent = bestPercent;
                            target.HasFan = true;
                        }
                    }
                    if (!target.HasFan && _getFan != null && _getFan(dev, out val) == 0 && val <= 100)
                    {
                        target.FanPercent = val;
                        target.HasFan = true;
                    }
                    if (_getFanRpm != null && fanCount > 0)
                    {
                        uint bestRpm = 0;
                        bool gotRpm = false;
                        for (uint fanIndex = 0; fanIndex < fanCount; fanIndex++)
                        {
                            nvmlFanSpeedInfo_t fanInfo = new nvmlFanSpeedInfo_t();
                            fanInfo.version = NVML_FAN_SPEED_INFO_VERSION_1;
                            fanInfo.fan = fanIndex;
                            if (_getFanRpm(dev, ref fanInfo) == 0 && fanInfo.speed > 0 && fanInfo.speed < 100000)
                            {
                                if (fanInfo.speed > bestRpm) bestRpm = fanInfo.speed;
                                gotRpm = true;
                            }
                        }
                        if (gotRpm)
                        {
                            target.FanRpm = bestRpm;
                            target.HasFanRpm = true;
                        }
                    }
                    int pstate;
                    if (_getPState != null && _getPState(dev, out pstate) == 0 && pstate >= 0 && pstate <= 15)
                    {
                        target.PState = "P" + pstate.ToString();
                    }
                    updated = true;
                }
                return updated;
            }
            catch
            {
                return false;
            }
        }

        public void Dispose()
        {
            if (_inited && _shutdown != null)
            {
                try { _shutdown(); } catch { }
                _inited = false;
            }
            if (_lib != IntPtr.Zero)
            {
                try { NativeMethods.FreeLibrary(_lib); } catch { }
                _lib = IntPtr.Zero;
            }
        }
    }
}
