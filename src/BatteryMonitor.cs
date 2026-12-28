using System;
using System.Globalization;
using System.Management;
using System.Windows.Forms;

namespace SlimeChiChiChi
{
    internal sealed class BatteryDetail
    {
        public bool HasBattery;
        public int Percent = -1;
        public bool IsPluggedIn;
        public bool IsCharging;
        public bool IsDischarging;
        public string StatusText = "未检测到电池";

        public string DeviceName = "";
        public string DeviceId = "";
        public string Chemistry = "";

        public int DesignCapacityMWh;
        public int FullChargeCapacityMWh;
        public int CurrentCapacityMWh;
        public int CycleCount = -1;
        public double VoltageVolts;
        public double ChargeRateWatts;
        public double DischargeRateWatts;
        public bool HasChargeRate;
        public bool HasDischargeRate;
        public TimeSpan? TimeRemaining;
        public TimeSpan? TimeToFull;

        public bool HasHealth
        {
            get { return DesignCapacityMWh > 0 && FullChargeCapacityMWh > 0; }
        }

        public double HealthPercent
        {
            get
            {
                if (!HasHealth) return 0;
                return Math.Max(0, Math.Min(150, 100.0 * FullChargeCapacityMWh / DesignCapacityMWh));
            }
        }

        public double ChargeRatio
        {
            get
            {
                if (FullChargeCapacityMWh <= 0 || CurrentCapacityMWh <= 0) return 0;
                return Math.Max(0, Math.Min(1.0, (double)CurrentCapacityMWh / FullChargeCapacityMWh));
            }
        }
    }

    // Battery details come from the documented Windows battery interfaces:
    // SystemInformation.PowerStatus (charge/power state), Win32_Battery (identity and
    // design data) and the root\wmi battery classes (full charge, cycles, live capacity).
    // Unsupported fields stay explicitly unavailable instead of being guessed.
    internal sealed class BatteryMonitor
    {
        private bool _staticLoaded;
        private bool _dynamicPrimed;
        private DateTime _lastDynamicUtc = DateTime.MinValue;

        private string _deviceName = "";
        private string _deviceId = "";
        private string _chemistry = "";
        private int _designMWh;
        private int _fullChargeMWh;
        private int _cycleCount = -1;
        private double _voltageVolts;

        private int _remainingMWh;
        private bool _hasRemaining;
        private double _liveVoltageVolts;
        private bool _hasLiveVoltage;
        private double _chargeRateWatts;
        private bool _hasChargeRate;
        private double _dischargeRateWatts;
        private bool _hasDischargeRate;
        private bool _wmiCharging;
        private bool _hasWmiCharging;
        private bool _wmiDischarging;
        private bool _hasWmiDischarging;

        public BatteryDetail Poll()
        {
            BatteryDetail detail = new BatteryDetail();
            bool hasBattery = false;
            bool plugged = false;
            int percent = -1;
            bool statusCharging = false;
            TimeSpan? reportedRemaining = null;

            try
            {
                PowerStatus ps = SystemInformation.PowerStatus;
                plugged = ps.PowerLineStatus == PowerLineStatus.Online;
                hasBattery = (ps.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) == 0 &&
                             ps.BatteryLifePercent >= 0f && ps.BatteryLifePercent <= 1.0f;
                if (hasBattery)
                {
                    percent = (int)Math.Round(Math.Max(0f, Math.Min(1f, ps.BatteryLifePercent)) * 100f);
                    statusCharging = (ps.BatteryChargeStatus & BatteryChargeStatus.Charging) != 0;
                    int seconds = ps.BatteryLifeRemaining;
                    if (!plugged && seconds > 0 && seconds < 7 * 24 * 3600)
                        reportedRemaining = TimeSpan.FromSeconds(seconds);
                }
            }
            catch
            {
            }

            if (!_staticLoaded) LoadStatic();

            if (!_dynamicPrimed || (DateTime.UtcNow - _lastDynamicUtc).TotalSeconds >= 2.0)
            {
                _lastDynamicUtc = DateTime.UtcNow;
                PollDynamic();
                _dynamicPrimed = true;
            }

            detail.HasBattery = hasBattery;
            detail.Percent = percent;
            detail.IsPluggedIn = plugged;
            detail.DeviceName = _deviceName;
            detail.DeviceId = _deviceId;
            detail.Chemistry = _chemistry;
            detail.DesignCapacityMWh = _designMWh;
            detail.FullChargeCapacityMWh = _fullChargeMWh;
            detail.CycleCount = _cycleCount;
            detail.VoltageVolts = _hasLiveVoltage ? _liveVoltageVolts : _voltageVolts;
            detail.HasChargeRate = _hasChargeRate;
            detail.HasDischargeRate = _hasDischargeRate;
            detail.ChargeRateWatts = _hasChargeRate ? _chargeRateWatts : 0;
            detail.DischargeRateWatts = _hasDischargeRate ? _dischargeRateWatts : 0;
            detail.CurrentCapacityMWh = _hasRemaining ? _remainingMWh : 0;

            if (!hasBattery)
            {
                detail.StatusText = "未检测到电池";
                return detail;
            }

            detail.IsCharging = _hasWmiCharging ? _wmiCharging : (plugged && statusCharging);
            detail.IsDischarging = _hasWmiDischarging ? _wmiDischarging : !plugged;
            if (!detail.IsDischarging && !detail.IsCharging && plugged && percent >= 99)
                detail.IsDischarging = false;

            if (plugged)
            {
                if (detail.IsCharging) detail.StatusText = "正在充电";
                else if (percent >= 99) detail.StatusText = "已接通电源 · 已充满";
                else detail.StatusText = "已接通电源";
            }
            else
            {
                detail.StatusText = "电池供电";
            }

            if (reportedRemaining.HasValue)
                detail.TimeRemaining = reportedRemaining;

            if (detail.IsCharging && detail.HasChargeRate && detail.ChargeRateWatts > 0.1 &&
                detail.FullChargeCapacityMWh > detail.CurrentCapacityMWh && detail.CurrentCapacityMWh > 0)
            {
                double hours = ((detail.FullChargeCapacityMWh - detail.CurrentCapacityMWh) / 1000.0) / detail.ChargeRateWatts;
                if (hours > 0 && hours < 48) detail.TimeToFull = TimeSpan.FromHours(hours);
            }

            return detail;
        }

        private void LoadStatic()
        {
            _staticLoaded = true;
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher(
                    "SELECT Name, Caption, DeviceID, Chemistry, DesignCapacity, DesignVoltage, FullChargeCapacity FROM Win32_Battery"))
                {
                    foreach (ManagementObject o in s.Get())
                    {
                        try
                        {
                            string name = Clean(o["Name"]);
                            if (string.IsNullOrEmpty(name)) name = Clean(o["Caption"]);
                            if (!string.IsNullOrEmpty(name)) _deviceName = name;
                            string id = Clean(o["DeviceID"]);
                            if (!string.IsNullOrEmpty(id)) _deviceId = id;
                            object chemistry = o["Chemistry"];
                            if (chemistry != null)
                            {
                                try
                                {
                                    _chemistry = ChemistryName(Convert.ToInt32(chemistry, CultureInfo.InvariantCulture));
                                }
                                catch
                                {
                                }
                            }
                            _designMWh = ReadInt(o["DesignCapacity"], _designMWh);
                            _fullChargeMWh = ReadInt(o["FullChargeCapacity"], _fullChargeMWh);
                            object voltage = o["DesignVoltage"];
                            if (voltage != null)
                            {
                                double mv = Convert.ToDouble(voltage, CultureInfo.InvariantCulture);
                                if (mv > 0 && mv < 100000) _voltageVolts = mv / 1000.0;
                            }
                        }
                        catch
                        {
                        }
                        finally
                        {
                            try { o.Dispose(); } catch { }
                        }
                        break;
                    }
                }
            }
            catch
            {
            }

            try
            {
                ManagementScope scope = new ManagementScope(@"root\wmi");
                using (ManagementObjectSearcher s = new ManagementObjectSearcher(scope,
                    new ObjectQuery("SELECT DesignedCapacity, DeviceName, ManufactureName, SerialNumber FROM BatteryStaticData")))
                {
                    foreach (ManagementObject o in s.Get())
                    {
                        try
                        {
                            int design = ReadInt(o["DesignedCapacity"], 0);
                            if (design > 0) _designMWh = design;
                            string name = Clean(o["DeviceName"]);
                            if (!string.IsNullOrEmpty(name)) _deviceName = name;
                        }
                        catch
                        {
                        }
                        finally
                        {
                            try { o.Dispose(); } catch { }
                        }
                        break;
                    }
                }
            }
            catch
            {
            }

            try
            {
                ManagementScope scope = new ManagementScope(@"root\wmi");
                using (ManagementObjectSearcher s = new ManagementObjectSearcher(scope,
                    new ObjectQuery("SELECT FullChargedCapacity FROM BatteryFullChargedCapacity")))
                {
                    foreach (ManagementObject o in s.Get())
                    {
                        try
                        {
                            int full = ReadInt(o["FullChargedCapacity"], 0);
                            if (full > 0) _fullChargeMWh = full;
                        }
                        catch
                        {
                        }
                        finally
                        {
                            try { o.Dispose(); } catch { }
                        }
                        break;
                    }
                }
            }
            catch
            {
            }

            try
            {
                ManagementScope scope = new ManagementScope(@"root\wmi");
                using (ManagementObjectSearcher s = new ManagementObjectSearcher(scope,
                    new ObjectQuery("SELECT CycleCount FROM BatteryCycleCount")))
                {
                    foreach (ManagementObject o in s.Get())
                    {
                        try
                        {
                            int cycles = ReadInt(o["CycleCount"], -1);
                            if (cycles >= 0) _cycleCount = cycles;
                        }
                        catch
                        {
                        }
                        finally
                        {
                            try { o.Dispose(); } catch { }
                        }
                        break;
                    }
                }
            }
            catch
            {
            }
        }

        private void PollDynamic()
        {
            try
            {
                ManagementScope scope = new ManagementScope(@"root\wmi");
                using (ManagementObjectSearcher s = new ManagementObjectSearcher(scope,
                    new ObjectQuery("SELECT RemainingCapacity, Voltage, ChargeRate, DischargeRate, Charging, Discharging FROM BatteryStatus")))
                {
                    foreach (ManagementObject o in s.Get())
                    {
                        try
                        {
                            int remaining = ReadInt(o["RemainingCapacity"], -1);
                            if (remaining >= 0) { _remainingMWh = remaining; _hasRemaining = true; }
                            object voltage = o["Voltage"];
                            if (voltage != null)
                            {
                                double mv = Convert.ToDouble(voltage, CultureInfo.InvariantCulture);
                                if (mv > 0 && mv < 100000) { _liveVoltageVolts = mv / 1000.0; _hasLiveVoltage = true; }
                            }
                            object charge = o["ChargeRate"];
                            if (charge != null)
                            {
                                double mw = Convert.ToDouble(charge, CultureInfo.InvariantCulture);
                                if (mw >= 0 && mw < 1000000) { _chargeRateWatts = mw / 1000.0; _hasChargeRate = true; }
                            }
                            object discharge = o["DischargeRate"];
                            if (discharge != null)
                            {
                                double mw = Convert.ToDouble(discharge, CultureInfo.InvariantCulture);
                                if (mw >= 0 && mw < 1000000) { _dischargeRateWatts = mw / 1000.0; _hasDischargeRate = true; }
                            }
                            object charging = o["Charging"];
                            if (charging != null) { _wmiCharging = Convert.ToBoolean(charging, CultureInfo.InvariantCulture); _hasWmiCharging = true; }
                            object discharging = o["Discharging"];
                            if (discharging != null) { _wmiDischarging = Convert.ToBoolean(discharging, CultureInfo.InvariantCulture); _hasWmiDischarging = true; }
                        }
                        catch
                        {
                        }
                        finally
                        {
                            try { o.Dispose(); } catch { }
                        }
                        break;
                    }
                }
            }
            catch
            {
            }
        }

        private static int ReadInt(object value, int fallback)
        {
            if (value == null) return fallback;
            try
            {
                double d = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                if (double.IsNaN(d) || double.IsInfinity(d) || d < 0 || d > int.MaxValue) return fallback;
                return (int)Math.Round(d);
            }
            catch
            {
                return fallback;
            }
        }

        private static string Clean(object value)
        {
            if (value == null) return "";
            return Convert.ToString(value, CultureInfo.InvariantCulture).Replace("\r", " ").Replace("\n", " ").Trim();
        }

        private static string ChemistryName(int code)
        {
            switch (code)
            {
                case 3: return "铅酸";
                case 4: return "镍镉";
                case 5: return "镍氢";
                case 6: return "锂离子";
                case 7: return "锌空气";
                case 8: return "锂聚合物";
                case 9: return "磷酸铁锂";
                default: return "";
            }
        }
    }
}
